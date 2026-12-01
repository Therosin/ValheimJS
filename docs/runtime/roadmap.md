---
title: API Roadmap
description: Currently implemented ValheimJS capabilities separated from researched and proposed future APIs.
---

# API Roadmap

This is a planning document. The [API Reference](/api/), generated SDK declarations, and [Ownership & Limits](/runtime/) document what exists today. Names listed as outstanding or proposed below are design targets, not callable APIs.

## Available now

| Area | Current support |
|---|---|
| Startup | Optional `shared`/`server`/`client` entries, one context per plugin, fixed process side, separate live authority |
| Storage | Plugin filesystem, read-only shipped assets, document collections, small string storage; persistent account identity & publisher-owned shared metadata |
| Policy | Native roles, grants, and denials; JS access queries; default `admin`/`staff`/`player` roles |
| Commands | Native registry, C#/JS command classes, aliases, leading options, async validation/execution, role/permission gates, static & contextual `!help` |
| Administration | Private `!manage:roles`, `!manage:permission`, and `!manage:user` commands; Valheim admin recovery & delegated `valheimjs.manage` |
| Networking | Native channel/event scopes over `RpcBus`, notifications & synchronous request responders; explicit transient binary sync |
| World | Existing networked prefab spawning, session handles, ZDO data, object & prefab queries, managed containers |
| NPC / AI | Server-simulated NPCs with perception store, memory, inventories/stats, native plans, planner/utility hosts, and YAML behaviour goals |
| UI | Client-only declarative YAML panels; humanoid NPCs open the vanilla `InventoryGui` container grid |
| Input | Client keyboard bindings and callbacks (no mouse API yet) |
| Events | Coarse heartbeat, routed chat, peer/character changes, read-only damage observation, local player pickups/grants, container opens, vanilla mob/boss deaths (`onCharacterDied`) |
| Chat output | `chat.announce` — server-authoritative announcements into every peer's chat window |
| Console | `console.run` — vanilla terminal commands (kick, ban, save, ...) from live authority |

These do not yet expose player-owned inventory or stats writes, or custom Unity asset registration.
Player mutations ride vanilla's own authority model: `players.heal/teleport/applyStatus/dropItem`
relay owner-executed RPCs. A live client-side inventory grant (server → owning client's
`Inventory.AddItem`) still needs a ValheimJS client receiver. NPC inventory access and the vanilla
NPC container UI are separate from player inventory.

## Binding gaps for NPCs & containers

The world surface is intentionally read-mostly; tracked gaps prevent plugins from routing around missing primitives:

### Completed

- [x] `world.idOf(handle)` — stable ZDO id for a spawn handle
- [x] `world.charactersNear(x, y, z, radius, limit)` — read-only character scan
- [x] `world.containersNear(x, y, z, radius, limit)` — container presence, slots, and item count
- [x] `game.peerList()` — routed ids, names, player ids, server/ready flags
- [x] Container contents via `npc.container(id).items`, `world().container(target)`, and NPC inventory accessor
- [x] Interactable discovery via NPC perception store (`view.objects`)
- [x] NPC cooking/fire adapters with conversion inputs and fuel state
- [x] NPC base: server-authoritative `WorldManager` / `NpcBehavior`, prefab registration, perception, intents, durable state, rehydration, relevance subscriptions
- [x] Perception store with characters and world objects, relative/directional queries, and short-term recognition memory
- [x] Per-NPC durable memory (`npc.memory`) and YAML behaviour-tree binding (`ai`) with automatic `ctx.state.senses` injection
- [x] World-space `draw` API for lines/meshes with server-to-client replication
- [x] NPC combat/interaction surfaces and native action settlement
- [x] Hearing/noise, equipment, and per-NPC damage events as perception sources

### Outstanding

- [ ] `world.object(id)` — resolve a ZDO id to position, prefab, and owner (inverse of `idOf`)
- [ ] Authority-gated `world.setData(id, key, value)` / `world.removeData(id, key)` for non-spawned ZDOs
- [ ] Container mutation: ownership claim, add/remove/move, slot limits for arbitrary world containers
- [ ] Character stats/mutations: owned health/stamina/eitr writes through the owner-op primitive
- [ ] Inventory handles: player inventory query/grant/remove behind the same async contract
- [ ] Character ZDO ownership and authority helpers for plugin-driven entities
- [ ] NPC dormancy records
- [ ] Entity state: declared fields mapped to ZDO keys vs coalesced sync, with join snapshots

## Next gameplay APIs

| Candidate | Why it matters | Source / integration question |
|---|---|---|
| Player inventory handles | Shops, quests, real grants | Player inventory is client-owned; server-visible drops exist (`players.dropItem`). A live grant needs a ValheimJS client receiver over the shared channel — design the request/ack contract and its trust model first |
| Player stamina/skill writes | World rules, progression | Stamina is client-local (`Player.UpdateStamina` writes the owner ZDO); no authority relay exists in vanilla |
| Build / interaction / crafting hooks | Regions, automation, quests | Choose funnels on the deciding process rather than non-authoritative client UI hooks |
| Opt-in damage cancellation | PvP rules and safe areas | Current `onDamage` observes post-call; vetoing requires a different interception contract |

See [NPCs & AI](/npc/) for the end-to-end NPC implementation.

Installed mod research guides where to inspect Valheim internals (EpicLoot for item/loot/crafting, KG Marketplace for client NPCs/dialogs/quests, Innangard for building, DvergerAutomation for containers) — reference material lives in gitignored workspace folders and is never an inventory of shipped ValheimJS features.

## Build on accounts without growing the shared record

Persistent identity is already implemented. Store detailed plugin data in your own collections keyed by the ValheimJS account id, and publish only small discovery links when other plugins need to call your exports (see [Accounts & Permissions](/guide/accounts)).

A future JS user-management API would need its own capability model; today, profile and policy editing stay exclusively in native `!manage:*` commands.

## Content & presentation work

- Richer NPC dialogs and presentation (renderer, relevance subscriptions, and server simulation are already in place).
- Asset/content registration (deciding whether to integrate an established mod library or own the pipeline).
- Additional client UI beyond declarative YAML panels and the vanilla NPC container UI, with server-authorized actions over networking.
- Optional scheduling and localization helpers driven by real plugin needs.

A dedicated server cannot render client UI. Existing networked prefabs replicate through ZDOs; new models and textures require an asset pipeline. Binary sync is an explicit codec/transport path — not automatic replication, an automatic player-inventory mirror, or an unreliable priority channel.

## Capability gaps against popular mods

Could a plugin author rebuild the popular logic-heavy Thunderstore mods with ValheimJS's current
JS/TS surface? Verdicts against the most-downloaded list, from the plugin side:

| Mod class | Verdict | Why |
|---|---|---|
| Server admin command packs (Server devcommands) | ✅ buildable | Native command registry, roles/permissions, `!manage:*`; `console.run` covers vanilla commands |
| Server utilities (MOTD, welcome, playtime, Discord hooks) | ✅ buildable | Join/leave/spawned events, `chat.announce`, `web`, `db`, accounts |
| Quick Stack Store Sort (container/player inventory logic) | ❌ | Player inventory is client-owned and invisible to the server; container mutation is an outstanding gap |
| Marketplace-style economy | ⚠️ half | Ledger (`db`), shop UI (YAML panels), grants (`players.dropItem`) work; selling is blocked because a player's inventory cannot be read or debited server-side |
| Quest mods (talk/kill/collect) | ⚠️ half | NPC talk-quests are strong (NPC system + YAML UI); kill-quests for vanilla mobs work via `onCharacterDied`; item-collection quests need inventory reads |
| CLLC-style creature scaling | ❌ | No vanilla-spawn interception, no creature-stat or drop-rate writes from JS |
| EpicLoot | ❌ | Premise is custom content registration (prefabs/ItemData/loot tables), which does not exist |
| PlantEverything | ⚠️ crude | Vanilla-prefab spawning approximates planting; cultivator integration and new flora need prefab/piece registration |
| Monstrum-style bosses | ⚠️ VJS-native yes | New models ❌, but multi-phase NPC bosses over vanilla bodies (YAML trees, utility planning, damage events, `draw`) are this framework's strength |
| Valheim Plus-style rebalance | ❌ | No vanilla-behavior mutation, no veto, no stat/drop/cost writes |

Three primitives decide most of the ❌/⚠️ rows, in leverage order:

1. **Player inventory read/mutate** — a ValheimJS client receiver applying server-authorized
   changes to the owning client's `Inventory` (vanilla keeps it client-owned), plus server-side
   handles. Flips inventory logic, economy selling, and item quests.
2. **Vanilla world-event observation** — mob spawn events and loot-drop rolls (death is done via
   `onCharacterDied`). Observation only; veto stays a separate contract.
3. **Custom content registration** — items/recipes/prefabs/pieces. Deferred until the platform
   primitives above are proven.

Also missing and cheap: moderation primitives (kick/ban are available only through `console.run`
text commands) and mouse input for client UI.

## Verification required for new APIs

1. Inspect relevant reference mods and decompiled game assemblies (`assembly_valheim.dll`).
2. Verify behavior in both the running client and dedicated server.
3. Establish peer identity, authority, and ownership rules before permitting mutations.
4. Implement the native C# service first, then a thin `[JsBinder]` adapter, regenerated declarations (`task declarations`), focused `harness/` probes, and user documentation. Keep unimplemented ideas out of the current [API Reference](/api/).
