---
title: Overview & Helpers
description: ValheimJS JS API v1 namespace directory, process availability, host helpers, SDK helpers, identity, and unsupported areas.
---

# API Reference

`ctx.host.api` is constructed by the C# `[JsBinder]` classes. Exact TypeScript declarations are **generated** from those classes ([`scripting/sdk/api/generated.ts`](https://github.com/Therosin/ValheimJS/blob/main/scripting/sdk/api/generated.ts)), so your editor's autocomplete stays synchronized with the runtime host (`JS API version: 1`).

## Namespace directory

| Namespace | Purpose | Reference |
|---|---|---|
| `game` | Process side, world identity, live snapshot | [Game, World & Players](/api/world-and-players#game) |
| `world` | Object counts, spawning, per-object data, proximity scans, containers | [Game, World & Players](/api/world-and-players#world) |
| `players` | Local player, lookups, authority-owned online roster, authority mutations (heal/teleport/status/drop) | [Game, World & Players](/api/world-and-players#players) |
| `inventory` | Server-side read/grant/take of a player's inventory via their ValheimJS client | [Networking, Commands & Accounts](/api/networking-and-commands#inventory) |
| `draw` | World-space debug/gameplay primitives | [Game, World & Players](/api/world-and-players#draw) |
| `npc` | Scripted NPCs, perception store, intents, memory, crafting, inventory | [NPCs, AI & Signals](/api/npc-and-ai#npc) |
| `ai` | YAML behaviour trees for scripted AI | [NPCs, AI & Signals](/api/npc-and-ai#ai) |
| `board` | Scoped reactive blackboards, channels, signals, middleware | [NPCs, AI & Signals](/api/npc-and-ai#board) |
| `planning` | Native plans, `Planner`, `UtilityAI`, capabilities | [NPCs, AI & Signals](/api/npc-and-ai#planning) |
| `signals` | Host-sampled observed conditions and edge events | [NPCs, AI & Signals](/api/npc-and-ai#signals) |
| `net` / `Rpc` | Routed RPC channels and request/reply | [Networking, Commands & Accounts](/api/networking-and-commands#net) |
| `chat` | Server-authoritative announcements into every player's chat window | [Networking, Commands & Accounts](/api/networking-and-commands#chat) |
| `console` | Vanilla terminal command execution (kick/ban/save/...) from live authority | [Networking, Commands & Accounts](/api/networking-and-commands#console) |
| `sync` / `Sync` | Explicit transient binary frames | [Networking, Commands & Accounts](/api/networking-and-commands#sync) |
| `ChatCommands` | Private `!` command registry and contextual help | [Networking, Commands & Accounts](/api/networking-and-commands#chatcommands) |
| `AccountService` | Account queries and publisher-owned shared metadata | [Networking, Commands & Accounts](/api/networking-and-commands#accountservice-and-permissionservice) |
| `PermissionService` | Live role and permission queries | [Networking, Commands & Accounts](/api/networking-and-commands#accountservice-and-permissionservice) |
| `ui` | Client-side YAML panels with bindings and events | [Client UI, Input & Storage](/api/client-and-storage#ui) |
| `input` | Client keyboard bindings and phase callbacks | [Client UI, Input & Storage](/api/client-and-storage#input) |
| `fs` | Sandboxed data files under `ValheimJS/data/<plugin>/` | [Client UI, Input & Storage](/api/client-and-storage#fs) |
| `assets` | Read-only files shipped inside the plugin folder | [Client UI, Input & Storage](/api/client-and-storage#assets) |
| `db` / `database()` | Per-plugin atomic document collections | [Client UI, Input & Storage](/api/client-and-storage#db) |
| `web` | Allowlisted HTTP/HTTPS requests and streaming | [Web Requests](/guide/web) |
| `llm` | OpenAI-compatible language model requests | [Language Models](/guide/llm) |

## Availability rules

Availability is declared per binding: `input` and `ui` are **client-only**, while all other namespaces install on both sides unless a specific method notes otherwise (for example, `players().online()` is server-only). Availability is decided once at process startup — always check `game().isServer()` for live world authority.

## Host helpers

```ts
ctx.host.log(level, message)     // "info" | "warn" | "error"
ctx.host.config(key)             // string | null
ctx.host.storage.get(key)        // string | null
ctx.host.storage.set(key, value)
ctx.host.now()                   // epoch ms
ctx.host.info()                  // { name, version, api, dir }
```

`log` writes to both the shared BepInEx log and `ValheimJS/logs/<name>.log`.

## SDK helpers

```ts
context(): PluginContext                                                   // active entry/setup/hook/callback context
log(message) / warn(message) / error(message)
use<T>(name, (exports: T, ctx: PluginContext) => unknown)
serverOnly(callback) / clientOnly(callback) / authorityOnly(callback)      // immediate gates
serverHandler(handler) / clientHandler(handler) / authorityHandler(handler) // event hook wrappers
```

Immediate gates return the callback's return value or `undefined`; they never defer work. See [Process Branches](/guide/process-branches) for player-host semantics.

## Identity

Use [Accounts & Permissions](/guide/accounts) to map verified platform identities to persistent account ids (`AccountService.fromPeer(String(uid))`). Session peer `uid` values are not stable across reconnects. C# adapters use `ValheimJS.Core.PlayerIdentity`.

## Not available yet

Do not attempt to work around these missing areas:

- Player stamina/skills writes and direct stat mutation (health/status/teleport/drops exist via the authority relays; stamina has no vanilla authority path)
- JS profile/policy editing (use native `!manage:*` commands)
- Intercepting or cancelling damage (or any vanilla-behavior veto)
- Creating new prefabs, items, or Unity assets from script
- Moving stacks between arbitrary world containers and enforcing slot limits from JS (authority-owned container `add`/`remove` already work)

See the [API Roadmap](/runtime/roadmap) for how new bindings are designed and verified, and
[Contracts](/runtime/contracts) for the authority, networking and inventory agreements behind
the mutations that do exist.
