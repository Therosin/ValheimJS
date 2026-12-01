---
title: Plugin Anatomy
description: Manifest fields, object vs class plugin forms, lifecycle hooks, plugin context, cross-plugin exports, config, and timers.
---

# Plugin Anatomy

A deployed ValheimJS plugin is a folder inside `ValheimJS/plugins/<name>/` containing a manifest and optional process entries:

```text
ValheimJS/plugins/<name>/
  manifest.ini    plugin metadata and dependencies
  shared.js       common component (optional)
  server.js       dedicated-server component (optional)
  client.js       client component (optional)
  assets/         read-only text/templates shipped with the plugin (optional)
  behaviours/     YAML behaviour trees shipped with the plugin (optional)
```

`assets/` and `behaviours/` are copied alongside the bundle (e.g. by `build.ts` in the monorepo) and read at runtime through the read-only `assets` binding (`importText`, `importYaml`, `importToml`). Because they stay outside the JS bundle, you can edit YAML trees without rebuilding scripts.

Each deployed JS entry is a self-contained ES module whose default export is the descriptor from `definePlugin(...)`. Bundle all dependencies into the entry; the host does not resolve npm packages at runtime. (Older API v1 script bundles remain supported, while module bundles require a host with module support.)

## `manifest.ini`

```ini
name=greeter
version=1.0.0
apiVersion=1
enabled=true
depends=core@^1.0.0
```

| Field | Required | Notes |
|---|---|---|
| `name` | Yes | Unique stable plugin name; **must match the folder name** |
| `version` | Yes | Semver string used for dependency checks and `ctx.host.info()` |
| `apiVersion` | Yes | Must be `1`; other values are refused at load |
| `enabled` | No | Defaults to `true` |
| `depends` | No | Comma-separated version ranges (`*`, `1.2.3`, `>=1.2.3`, `^1.2.3`) |

`depends` accepts `*`, exact versions (`1.2.3`), `>=1.2.3`, or `^1.2.3` (same major). Missing, incompatible, or circular dependencies fail only that plugin with a log line — other plugins are unaffected. Dependencies load first, so their `exports` are populated before your `setup` runs.

::: warning Manifest comments
Put comments on separate `#` lines. Inline comments on key/value lines are parsed as part of the value.
:::

## Two plugin forms, one lifecycle

Both forms register the same host hooks and run in the same lifecycle.

::: code-group
```ts [Object form]
import { definePlugin, log, type ServerTickPayload } from "@valheimjs/sdk";

export default definePlugin({
    version: "1.0.0",
    exports: { greet: (name: string) => `hello ${name}` },

    setup(ctx) {
        log(`ready in ${ctx.paths.data}`);
    },

    onServerTick(ctx, snapshot: ServerTickPayload) {
        // runs ~1 Hz
    },

    teardown(ctx) {
        // best effort; persist as you go
    }
});
```

```ts [Class form]
import { definePlugin, JsPlugin, log, type ServerTickPayload } from "@valheimjs/sdk";

class Greeter extends JsPlugin {
    version = "1.0.0";
    exports = { greet: (name: string) => `hello ${name}` };
    private seen = new Set<number>();

    setup(): void {
        log(`ready in ${this.ctx.paths.data}`);
    }

    onPlayerJoin(payload: { uid: number; name: string }): void {
        this.seen.add(payload.uid);
    }

    onServerTick(_snapshot: ServerTickPayload): void {
        this.ctx.state.online = this.seen.size;
    }
}

export default definePlugin(Greeter);
```
:::

- **Object form:** The host discovers every non-lifecycle function property and calls it as `(ctx, payload)`.
- **Class form:** Extend `JsPlugin`. The host constructs the class, attaches `this.ctx`, and calls `setup()`. Methods are discovered as hooks and invoked as `(payload)` with `this` bound to the instance.

Each component runs synchronous `setup`/`teardown` (or `onLoad`/`onUnload`) once. `shared` initializes first; the side component tears down first. Both components share the same `ctx`.

Host-dispatched hooks, binding callbacks, timers, and promise jobs restore their owning plugin context. Ordinary calls to another plugin's exported functions remain ordinary JS calls (see [Sharing code between plugins](#sharing-code-between-plugins)).

## Lifecycle

| Hook | Payload | When |
|---|---|---|
| `setup(ctx)` / `onLoad(ctx)` | — | Once, after dependencies load |
| `teardown(ctx)` / `onUnload(ctx)` | — | Best-effort before the plugin is dropped |
| `onServerTick(ctx, snapshot)` | `{ world, peers, day, dayFraction, timeOfDay }` | ~1 Hz on a process with `ZNet` |
| `onChat(ctx, payload)` | `{ channel, senderId, text }` | Routed chat reaches this process |
| `onPlayerJoin` / `onPlayerLeave` | `{ uid, name }` | A peer appears / disappears |
| `onPlayerSpawned` / `onPlayerDespawned` | `{ uid, name }` | A character enters / leaves the world |
| `onPlayerReady` / `onPlayerUnready` | `{ uid, name }` | Server only: peer's world became playable / stopped being playable |
| `onPlayerDied` / `onPlayerRespawned` | `{ uid, name }` | A character's ZDO `dead` flag set/cleared (authority-observable) |
| `onDamage(ctx, payload)` | `DamagePayload` | A hit was applied (read-only) |
| `onPlayerPickup(ctx, payload)` | `{ item, prefab, count }` | The local player picked up a stack (client only) |
| `onItemAdded(ctx, payload)` | `{ item, prefab, count, quality, crafterId, crafterName }` | Crafted/granted stack entered the local player's inventory (client only) |
| `onContainerOpened(ctx, payload)` | `{ name, prefab, x, y, z }` | The local player opened a world container (client only) |
| `onCharacterDied(ctx, payload)` | `{ zdoId, name, prefab, isPlayer, isBoss, x, y, z }` | A vanilla mob/boss died — relayed to the authority; at most once per ZDOID per 30 s window, best effort |
| `onCharacterSpawned(ctx, payload)` | `{ name, prefab, isBoss, x, y, z }` | A vanilla creature body became active (also on body reactivation) |

See the [Hook Map](/runtime/hook-map) for the capture point and observing process of every
hook, and [Contracts](/runtime/contracts) for the authority and relay model behind them.

### Execution and failure rules

::: warning Critical lifecycle rules
- **Main thread:** Everything runs in Unity's frame. Keep handlers short; push periodic work into `setInterval` only when it is cheap.
- **Synchronous hook failure disables the plugin:** An uncaught synchronous throw in a hook logs the hook name and disables the plugin until reload. The server and other plugins keep running.
- **Unload is best effort:** Persist important data as you go rather than waiting for `teardown`.
- **Distinct async contracts:**
  - `setup`, `teardown`, RPC responders, and command `help` callbacks **must return synchronously**.
  - `ChatCommand.validate` and `ChatCommand.execute` **are awaited** by the command registry.
  - Ordinary event-hook promise results are **ignored** — catch errors inside async work started from hooks, timers, or notifications.
  - A failing synchronous interval stops only that interval; an RPC responder error fails its request; a command error fails that invocation.
- **`onServerTick` is not an authority gate:** Despite its name, `onServerTick` also fires on connected clients. Always guard authoritative mutations with `authorityHandler` or `game().isServer()`. On clients and player hosts, `onServerTick` waits for `WorldManager.ClientReady()` (local player exists and is not teleporting), so it does not fire under the loading screen.
:::

## Plugin context (`ctx`)

| Field | Meaning |
|---|---|
| `ctx.name` | Plugin name from `manifest.ini` |
| `ctx.dir` | Absolute path of the plugin folder |
| `ctx.paths` | `{ root, plugins, plugin, data, config, logs, logFile }` |
| `ctx.state` | Scratch object shared across components while loaded (cleared on reload) |
| `ctx.exports` | Object exposed to dependent plugins via `ctx.dep(name)` |
| `ctx.dep(name)` | Returns another plugin's `exports`; throws if not loaded |
| `ctx.host.api` | Raw native bindings — see [API Reference](/api/) |
| `ctx.host.log(level, msg)` | Log at `"info"`, `"warn"`, or `"error"` |
| `ctx.host.config(key)` | Reads `config/<name>/config.ini`, falling back to `manifest.ini` |
| `ctx.host.storage.get/set` | Small string key/value store persisted as base64 JSON in `data/<plugin>/storage.json` |
| `ctx.host.now()` | Epoch milliseconds |
| `ctx.host.info()` | `{ name, version, api, dir }` |

`ctx.state` disappears on reload. Use `database()` or `fs()` for anything that must survive restarts.

## Server and client

`shared` always runs when present, followed by the selected process branch. A player hosting a world uses the `client` branch; live authority is checked separately at runtime:

```ts
game().side()          // immutable "server" or "client"
game().dedicated()     // server-process branch
game().isClient()      // client-process branch, including player hosts
game().sessionReady()  // ZNet exists; not a world/player-ready guarantee
game().isServer()      // confirmed live authority; false before a session
```

See [Process Branches](/guide/process-branches) for layout, startup configuration, lifecycle ordering, shared state, and gates.

## Sharing code between plugins

::: code-group
```ts [plugins/core/shared/main.ts]
import { definePlugin } from "@valheimjs/sdk";

export default definePlugin({
    version: "1.0.0",
    exports: {
        formatPlayer(name: string, uid: number) {
            return `${name} (#${uid})`;
        }
    }
});
```

```ts [plugins/greeter/shared/main.ts]
// manifest.ini: depends=core@^1.0.0
import { context, definePlugin, log, use } from "@valheimjs/sdk";

type CoreApi = { formatPlayer(name: string, uid: number): string };

export default definePlugin({
    version: "1.0.0",
    setup() {
        const core = context().dep<CoreApi>("core");
        log(core.formatPlayer("Astrid", 1));

        // Or with use(): passes consumer ctx as the second argument
        use<CoreApi>("core", (api, consumerCtx) => {
            log(`${consumerCtx.name}: ${api.formatPlayer("Bob", 2)}`);
        });
    }
});
```
:::

Exports are live objects inside one Jint engine; they can contain functions and objects. Each plugin bundle carries its own SDK copy bound to the plugin that evaluated it, so an exported function retains the **provider's** `context()`, `database()`, `fs()`, and scoped `host.api` when a consumer calls it.

`use(name, (exports, consumerCtx) => ...)` passes the **consumer's** context as its second argument — pass that identity explicitly when an operation needs to know which plugin called it. See [Publish something another plugin needs](/guide/accounts#publish-something-another-plugin-needs) for shared account links.

## Configuration

Create `ValheimJS/config/<name>/config.ini`:

```ini
# ValheimJS/config/greeter/config.ini
welcome=Welcome to the server!
```

Read keys dynamically:

```ts
const welcome = context().host.config("welcome") ?? "Welcome!";
```

`config.ini` is read from disk on each lookup, so edits apply on the next call (values cached in JS variables require an explicit refresh or plugin reload). Values in `config.ini` override keys in `manifest.ini`, which is read at load time. All values are plain strings.

## Timers

```ts
const id = setInterval(() => { /* every 30 s */ }, 30_000);
setTimeout(() => { /* once */ }, 5_000);
clearInterval(id);
```

Timers are host-driven, scoped to the plugin that created them, and cleared automatically on unload. They are pumped at `Runtime.TickMs` (200 ms by default) and may fire slightly later under load — treat them as scheduling helpers, not high-precision clocks.

## Versioning your plugin

The `version` field in `manifest.ini` drives dependency range resolution and `ctx.host.info()`. A descriptor's `version` field is not used for host dependency checks; keep both aligned when supplied.
