---
title: Troubleshooting
description: Diagnose plugin load errors, runtime disables, declaration drift, world spawn issues, sandboxing, and networking problems.
---

# Troubleshooting

Start with **`ValheimJS/logs/<your-plugin>.log`** for plugin `log()` output, and always check the **BepInEx log** — startup failures, hook exceptions, and binding diagnostics may appear only there.

## My plugin does not load

Verify in order:

1. The folder path is `ValheimJS/plugins/<name>/` and contains `manifest.ini` plus at least one of `shared.js`, `server.js`, or `client.js`.
2. `name=` in `manifest.ini` matches the folder name **exactly**. The loader rejects mismatches because `ctx.dir`, `ctx.paths.plugin`, `data/`, `config/`, and `assets` derive from that name.
3. `apiVersion=1` — any other value is rejected with `needs apiVersion X, host provides 1`.
4. The plugin includes a `shared.js` or an entry matching the current process (`server.js` or `client.js`). Opposite-side-only plugins are skipped.
5. Check the BepInEx log for `loaded N plugin(s)`; skipped plugins log their exact reason right above that line.

## `"did not export a descriptor"`

Each entry bundle must `export default definePlugin({...})` or `definePlugin(MyClass)`. Rebuild so the bundle emits a default ESM export returning the API v1 descriptor.

## The plugin loaded, then went silent

A synchronous hook threw an error, so the host disabled the plugin on purpose:

```text
[error] hook 'onServerTick' threw: TypeError: Cannot read properties of undefined (reading 'x')
    (/…/ValheimJS/plugins/greeter/server.js:14:7) — plugin disabled
    at onServerTick (...)
```

When linked `.js.map` source maps are deployed next to the bundle, stack locations map back to your TypeScript source. Fix the bug, rebuild, redeploy, and reload. One failing plugin never brings down the server or other plugins, but stays disabled until reloaded.

## `"binding catalog is invalid"`

C# `[JsBinder]` validation failed at startup, so **no** game API was installed. The BepInEx log names the offending class and member:

```text
[JsBinder:world] ValheimJS.Bindings.WorldBindings.Spawn: unused
[JsBinder:x] …: exported name 'x.spawn' is already declared by …
[JsBinder:input] …: scoped bindings need a first 'string plugin' parameter.
```

Fix the C# binding class and rebuild ValheimJS (plugin authors only see this when modifying the host runtime).

## Declarations are out of date

```text
Generated declarations drifted from .../generated.ts
```

Run `task declarations` after modifying a `[JsBinder]` / `[JsBinding]` attribute and commit the updated `generated.ts`.

## My values are null or zero

Before a world finishes loading, `game.worldName()`, `game.day()`, and related queries return `null` / `0` / `"unknown"`. Because `setup()` runs before world load, read live world values inside `onServerTick` or a timer (on clients and player hosts, `onServerTick` waits until the local player finishes loading).

## `world.spawn` returns `null`

- `spawn` requires live world authority and an existing prefab with a `ZNetView`.
- On a client without authority (or before a session starts), it logs `spawn refused: this process does not have live world authority` and returns `null`.
- Local-only prefabs are destroyed instead of leaking; check `game().isServer()`, `world.prefabs("", 0)`, and `world.exists(name)`, and inspect logs for `unknown prefab`, `has no ZNetView`, or `without ZDO ownership`.
- `destroy`, `setData`, `getData`, and `alive` only accept handles created by the calling plugin (`handle belongs to another plugin` warns and ignores foreign handles; pre-reload handles are unknown no-ops).

## `"escapes this plugin's data sandbox"`

`fs()` is strictly confined to `ValheimJS/data/<your-plugin>/`. Paths using `../` or absolute paths outside the sandbox throw. Always pass relative paths:

```ts
fs().write("state/players.json", json); // → data/<plugin>/state/players.json
```

## Slow server or rubber-banding

`onServerTick` (~1 Hz) and every hook/timer execute on Unity's main thread. Common causes:

- Heavy `JSON.stringify` or large object scans inside `onServerTick`
- Very short `setInterval` periods
- Writing `fs()` or `db` files every tick instead of only on change
- Broadcasting `Rpc.emit` every tick

Guard ticks cheaply (`if (ctx.state.day === snapshot.day) return;`), batch disk writes, and emit network events only when state changes.

## Networking: I listen, but nothing arrives

- Confirm both peers run ValheimJS and register identical case-sensitive channel and event names.
- Ensure `Rpc.available()` is `true` before sending; messages are not queued at startup.
- `request` requires a specific target peer and a synchronous responder; notifications (`emit`) are fire-and-forget.
- Joining peers may not have run `setup` yet — use a readiness handshake before pushing join-time state.
- `meta.sender` is a routed peer id, not an authorization token.

## Commands, help, or accounts are denied

- Native `!manage:*` commands require the caller's verified platform id in Valheim's admin list or the `valheimjs.manage` permission. See [Server Management](/guide/management).
- Valheim admin recovery access does not grant membership in arbitrary plugin `roles` (include `"admin"` explicitly in `roles` if needed).
- `roles` requires **any** listed role; `permissions` requires **every** listed permission; explicit account denials override grants. Aliases and `!help` share the same gate.
- `AccountService` and `PermissionService` require live server authority (including on player hosts) — connected clients cannot query another host's store locally.
- `!help command [query]` callbacks must return a string synchronously; promises or non-strings fail (check the shared log for callback details).

## Reload does not pick up my change

Confirm `Dev/WatchForChanges = true` in `com.svaltek.valheimjs.cfg` and that the modified file is inside `ValheimJS/plugins/**`. Otherwise restart the process. Reloads clear all `ctx.state` and timer registrations.

## Version mismatch between plugins

```text
'greeter' requires audit@^1.0.0, found 0.9.0
```

Bump the dependency's `manifest.ini` `version`, or widen the `depends` range (ranges compare numeric semver parts only).

## Building fails

- `cannot find module '.../sdk/index'`: repository-local examples use relative imports into `scripting/sdk/`; external plugins should import `@valheimjs/sdk`.
- `bun run typecheck` errors: fix type errors first (Bun otherwise bundles code that will fail at runtime).
- `setInterval` returns `Timeout` in your IDE: `bun-types` types Node/Bun globals, while the host returns a numeric timer id — store handles as `ReturnType<typeof setInterval>`.

## Nothing in `logs/`

ValheimJS creates `ValheimJS/logs/` at load time, while individual `<plugin>.log` files appear once the plugin emits its first log line. Check the BepInEx log for load failures and confirm `PluginRoot` in `com.svaltek.valheimjs.cfg`.
