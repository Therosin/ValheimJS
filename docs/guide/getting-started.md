---
title: Getting Started
description: Create a standalone TypeScript plugin project with Bun, build an ES module bundle, and install it in ValheimJS.
---

# Getting Started

Create a separate Bun project for your plugin. You need ValheimJS (and the enabled ValheimModding JsonDotNET plugin, `com.ValheimModding.NewtonsoftJsonDetector`) installed under BepInEx on each process that will run it.

The SDK is a **build-time** dependency: Bun bundles your TypeScript into self-contained ES module files, and ValheimJS executes them in-process using Jint. Use a ValheimJS host that supports ES module plugin entries.

## 1. Create a project

```bash
mkdir greeter
cd greeter
bun init -y
bun add github:Therosin/ValheimJS#main
mkdir -p src/shared src/server src/client
```

::: tip Updating `@valheimjs/sdk` from GitHub
Keep the SDK aligned with the ValheimJS host you target. After host updates, refresh the dependency and rebuild your plugin — Bun's lockfile pins the installed commit, so `bun update @valheimjs/sdk` or re-running `bun add` alone may leave an older revision in place:

```bash
bun remove @valheimjs/sdk
bun add github:Therosin/ValheimJS#main
```

Check `bun.lock` against GitHub's current `main` commit if needed, as cached GitHub responses can temporarily resolve to a previous commit.
:::

::: info Toolchain note
`@valheimjs/sdk` is distributed as TypeScript source. Your bundler must be able to consume TypeScript directly from dependencies; Bun supports this out of the box.
:::

## 2. Add the plugin entry and manifest

Create `src/shared/main.ts`:

```ts
import { definePlugin, log } from "@valheimjs/sdk";

export default definePlugin({
    setup(ctx) {
        log(`greeter started; data: ${ctx.paths.data}`);
    },

    onServerTick(ctx, snapshot) {
        if (ctx.state.announced) return;
        ctx.state.announced = true;
        log(`world: ${snapshot.world ?? "(loading)"}`);
    }
});
```

Create `src/manifest.ini`:

```ini
name=greeter
version=1.0.0
apiVersion=1
enabled=true
```

## 3. Build and install

Bundle `src/shared/main.ts` as a self-contained ES module with linked source maps:

```bash
bun build ./src/shared/main.ts \
  --target=browser \
  --format=esm \
  --outdir=dist \
  --entry-naming=shared.js \
  --sourcemap=linked
```

::: warning Bundle requirements
- The output must be a self-contained ES module whose default export is the descriptor returned by `definePlugin(...)`.
- Bundle all imported npm packages into the entry. Jint does **not** provide Bun, Node's filesystem API, the browser DOM, or runtime npm package resolution.
- Other bundlers work as long as they emit the same ESM output contract.
:::

Include `src/manifest.ini` and any static assets (`assets/`, `behaviours/`) in `dist/`, preserving their relative paths. Then copy the contents of `dist/` to:

```text
<game root>/ValheimJS/plugins/greeter/
```

Restart the game process, then verify:

- The **BepInEx log** reports the updated loaded plugin count.
- **`ValheimJS/logs/greeter.log`** shows `greeter started; data: ...`.

::: tip Hot reloading during development
Enable `Dev/WatchForChanges = true` in `BepInEx/config/com.svaltek.valheimjs.cfg` to reload plugins automatically when files under `ValheimJS/plugins/` change. Reloading clears all in-memory `ctx.state`, timers, and native registrations.
:::

## Adding server and client branches

To run code only on dedicated servers or only on clients, bundle `src/server/main.ts` and `src/client/main.ts` to `server.js` and `client.js` alongside `manifest.ini`.

The host loads `shared.js` first and then the matching process entry. Note that a **player hosting a world** runs the `client` branch — check live authority with `game().isServer()` or `authorityHandler(...)` rather than assuming server code only runs on dedicated servers.

Continue to [Process Branches](/guide/process-branches) and [Plugin Anatomy](/guide/plugin-anatomy).
