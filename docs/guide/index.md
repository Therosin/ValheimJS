---
title: Introduction
description: Overview of ValheimJS plugin development, runtime directory layout, and core rules.
---

# Introduction

ValheimJS lets you write server and client logic for Valheim in TypeScript. A plugin is a folder containing a `manifest.ini` and one or more bundled JavaScript entries; the C# host loads it, builds its isolated context, and dispatches game hooks and timers on the Unity main thread.

The SDK is published directly from the repository as `@valheimjs/sdk` (`JS API version: 1`).

## The 30-second version

### Runtime directory layout

At runtime, ValheimJS stores plugins and per-plugin state next to the game executable (configurable via `PluginRoot` in `BepInEx/config/com.svaltek.valheimjs.cfg`):

```text
ValheimJS/
  plugins/<name>/         installed plugin bundles (manifest.ini + entries)
  data/<name>/            sandboxed files + per-plugin document database
  config/<name>/          config.ini read at runtime
  services/accounts/      host-owned persistent player identities & shared links
  services/permissions/   host-owned roles, grants, denials & permission catalogue
  logs/<name>.log         per-plugin log output
```

### Minimal plugin

```ts
// src/shared/main.ts
import { definePlugin, log, world } from "@valheimjs/sdk";

export default definePlugin({
    version: "1.0.0",

    setup(ctx) {
        log(`ready; data at ${ctx.paths.data}`);
    },

    onServerTick(ctx, snapshot) {
        if (ctx.state.day === snapshot.day) return; // cheap guard
        ctx.state.day = snapshot.day;
        log(`day ${snapshot.day} begins (${world().zdoCount()} objects)`);
    }
});
```

::: tip Repository-local examples
Examples inside the ValheimJS monorepo under `scripting/plugins/` or `scripting/testing/` import from `../../../sdk/index` and build with `bun run build.ts <name>`. Independent plugin projects install `@valheimjs/sdk` from GitHub — see [Getting Started](/guide/getting-started).
:::

## Ground rules

- **Main-thread execution.** Everything runs on Unity's main thread. Keep hooks **fast** — avoid scanning thousands of objects or doing blocking work inside `onServerTick`.
- **Event-driven cadence.** `onServerTick` fires roughly once per second; chat, player, and damage hooks fire only when the event occurs.
- **Per-plugin isolation.** A synchronous hook failure disables only that plugin; command and web request failures follow their own lifecycle. See [Lifecycle](/guide/plugin-anatomy#lifecycle).
- **Strict data sandboxes.** A plugin can only read and write inside its own `data/<name>/` folder and its own document database.
- **API version gate.** The JS API version is `1`. A plugin declaring any other `apiVersion` is refused at load.
- **Authoritative C# types.** The game API is grouped into `game`, `world`, `players`, `npc`, `ai`, `board`, `planning`, `ui`, `draw`, `signals`, `net`, `sync`, `ChatCommands`, `AccountService`, `PermissionService`, `input`, `fs`, `assets`, `db`, `web`, and `llm`. TypeScript declarations are generated directly from the C# bindings so your editor matches the running host.

## Where to go next

| Goal | Read |
|---|---|
| Create, build, and install your first plugin | [Getting Started](/guide/getting-started) |
| Choose shared, server, or client entries and authority gates | [Process Branches](/guide/process-branches) |
| Understand manifest fields, class vs object form, and async contracts | [Plugin Anatomy](/guide/plugin-anatomy) |
| Register private `!` commands and contextual `!help` | [Chat Commands](/guide/chat-commands) |
| Resolve persistent player accounts and roles | [Accounts & Permissions](/guide/accounts) |
| Browse all JS namespaces and signatures | [API Reference](/api/) |
| Build autonomous NPCs with perception and behaviour trees | [NPCs & AI](/npc/) |
| Modify the C# runtime or inspect Harmony hooks | [Runtime Internals](/runtime/) and [Contracts](/runtime/contracts) |
