---
title: Process Branches
description: Choose which code starts on each Valheim process, share state across entries, and gate calls safely.
---

# Process Branches

Put code that should run on every process in `shared/main.ts`. Put dedicated-server logic in `server/main.ts` and client-only UI/input logic in `client/main.ts`. The host selects entries **before evaluating them**, so opposite-branch code cannot initialize accidentally.

```text
Source layout:                     Deployed bundle:
  session/                           ValheimJS/plugins/session/
    manifest.ini                       manifest.ini
    shared/main.ts                     shared.js
    server/main.ts                     server.js
    client/main.ts                     client.js
```

Every entry is optional, though a plugin needs at least one. A plugin that ships only the opposite branch is skipped on that process. Set `apiVersion=1` in `manifest.ini`; there is no `entry` field in the manifest.

## Pick the branch before loading code

ValheimJS detects the process side once during BepInEx `Awake()` from the executable name:
- `valheim_server` → **server**
- `valheim` → **client**

Unknown executable names halt initialization and ask for an explicit override. For renamed launchers, configure `BepInEx/config/com.svaltek.valheimjs.cfg`:

```ini
[General]
ProcessSide = server
```

The default is `auto`; explicit options are `server` and `client` (restart the process after changing). Batch mode and graphics availability do not select a branch.

::: warning Player hosts use the client branch
A player hosting a world locally still runs the **`client`** process branch:
- **Process side** (`game().side()`, `serverOnly`, `clientOnly`) answers *which executable started*.
- **World authority** (`game().isServer()`, `authorityOnly`, `authorityHandler`) answers *whether this process currently owns the world*.

Before a session exists, `game().isServer()` is `false`. `game().sessionReady()` reports whether `ZNet` exists, not whether connection, world loading, or player spawning has completed.
:::

## Shared and side code form one plugin

Every entry exports its own `definePlugin(...)` descriptor (object or class). The host evaluates `shared.js` and runs its synchronous `setup`/`onLoad` first, then evaluates and initializes the selected side entry (`server.js` or `client.js`).

::: code-group
```ts [shared/main.ts]
import { definePlugin } from "@valheimjs/sdk";

export default definePlugin({
    exports: { greeting: "hello" },
    setup(ctx) {
        ctx.state.started = true;
    }
});
```

```ts [client/main.ts]
import { definePlugin, log } from "@valheimjs/sdk";

export default definePlugin({
    setup(ctx) {
        log(`${ctx.exports.greeting}; shared ready: ${ctx.state.started}`);
    }
});
```
:::

- Both components share the same `ctx`, `ctx.state`, `ctx.exports`, configuration, API, storage, and dependencies.
- Exports declared on each descriptor are merged into `ctx.exports`; duplicate export names fail the plugin. Dependencies see the combined exports once all selected entries have initialized.
- Matching event handlers run `shared` first, then the active side component. Class handlers preserve their own `this`; object handlers receive `(ctx, payload)`.
- At most one component may return a non-null, non-undefined synchronous result for an event; conflicting results disable the plugin.
- Unload runs side `teardown` before `shared` `teardown`, attempting both even if one throws.
- A failed load rolls back all plugin-owned registrations and timers. A failing hook disables and unloads the whole plugin without affecting other plugins. Reloading creates fresh components and fresh `ctx.state`.

::: tip Sharing helper modules between entries
Import shared TypeScript utilities from ordinary helper files (e.g. `../lib/util.ts`), **never** from another entry's `main.ts` (which would execute entry descriptor code twice). Note that modules imported into both `shared` and `server`/`client` bundles produce separate bundle instances; use `ctx.state` or `ctx.exports` to share runtime state between entries.
:::

## Gate individual calls in shared code

Immediate gates execute synchronously during bundle evaluation, `setup`, or callbacks:

```ts
import { authorityOnly, clientOnly, serverOnly } from "@valheimjs/sdk";

serverOnly(ctx => { ctx.state.role = "dedicated"; });
clientOnly(ctx => { ctx.state.role = "client"; });
authorityOnly(ctx => { ctx.state.hasAuthority = true; });
```

They return the callback result or `undefined` when skipped — they **never** defer work to a future session. Recheck authority inside a world event or timer when needed after startup. A player host passes `clientOnly` and, once hosting, also passes `authorityOnly`.

For object-form event hooks, wrap handlers with `serverHandler`, `clientHandler`, or `authorityHandler`:

```ts
import { authorityHandler, definePlugin } from "@valheimjs/sdk";

export default definePlugin({
    onPlayerJoin: authorityHandler((ctx, player) => {
        ctx.state.lastJoined = player.name;
    })
});
```

## C# uses the same process rules

ValheimJS ships a single BepInEx DLL. C# startup modules and Harmony patch classes must carry exactly one of `[Shared]`, `[ServerOnly]`, or `[ClientOnly]` from `ValheimJS.Scripting`. The loader validates all annotations before constructing modules or patching methods.

Bindings use `[JsBinder(..., Availability = JsAvailability.Client)]` or `Server` (`Dedicated` has the same server-process meaning); inactive binders are filtered out before construction. Use `GameEnvironment.ServerOnly(Action)`, `ClientOnly(Action)`, and `AuthorityOnly(Action)` for inline gates in shared C# code.
