---
title: Hook Map
description: Harmony capture points mined from reference mods, active ValheimJS hooks, and candidate future hooks.
---

# Hook Map

Internal reference documenting the Harmony capture points evaluated from decompiled Valheim mods (`.local/mods`) to decide which hooks ValheimJS exposes. For plugin authoring, see the [Guide](/guide/) and [API Reference](/api/).

## Reference sources

| Mod | Harmony patch attributes | Focus area |
|---|---|---|
| EpicLoot | 457 | Items, loot, crafting, RPC |
| KG Marketplace / Server NPCs | 235 | Server NPCs, asset sync, terminal |
| Sakey's Equipment Slots | 73 | Equipment & inventory |
| Innangard | 68 | Building & placement |
| DvergerAutomation | 58 | Automated containers |
| ChestHelper | 9 | Container UI |
| FarLands | 0 | Data/asset mod (no patches) |

## Implemented capture points

| Hook / feature | Capture point | Rationale |
|---|---|---|
| `onChat` | `Chat.RPC_ChatMessage` **prefix** | Observes routed chat arriving on this process before async permission checks; private `!` commands use a separate channel |
| `onPlayerJoin` / `onPlayerLeave` | `ZNet.SendPlayerList` postfix + peer diff | Handshake (`RPC_PeerInfo`) returns early on bad password, full server, or version mismatch; diffing the published player list tracks peers that completed admission |
| `onServerTick` | `ZNet.Update` postfix (~1 Hz) | Shared patch on dedicated and client processes; waits for local player load on clients/player hosts; mutations still require live authority checks |
| `onPlayerSpawned` / `onPlayerDespawned` | Heartbeat poll over spawned character lookups | Character readiness is distinct from peer connection |
| `onPlayerReady` / `onPlayerUnready` | Heartbeat poll over `WorldManager.PeerReady` (server only) | Indicates the peer's world is playable, not merely connected |
| `onPlayerDied` / `onPlayerRespawned` | Heartbeat poll over the character ZDO `dead` flag (server visible) | Death is authority-observable; the owning client executes it |
| `onPlayerPickup` | `Humanoid.Pickup` postfix (local player's client) | Manual and auto-pickup share the funnel; the server never sees remote pickups |
| `onItemAdded` | `Inventory.AddItem` name-overload postfix (local player's client) | Crafted and granted stacks; pickup uses the ItemData overload and is reported by `onPlayerPickup` |
| `onContainerOpened` | `InventoryGui.Show(container)` postfix (local player's client) | The UI-open moment; plugin-driven NPC panels excluded |
| `onCharacterDied` | `Character.OnDeath` postfix on the mob's **ZDO owner** | For mobs a player is fighting that is the *engaging player's client*; the server sees deaths of unowned/environment mobs. Server plugins that need authoritative kill counts should have their client branch observe and relay via `net` |
| `onCharacterSpawned` | `Character.Awake` postfix (body activation) | "Body is here", not world-first-spawn; fires again after body unload/reload |
| `onDamage` | `Character.Damage` postfix | Read-only observation on the receiving process; does not veto damage |
| UI input | `Player.TakeInput` / `PlayerController.TakeInput` postfix | Blocks game input while a plugin modal is open or a panel text field has focus |
| UI cursor | `GameCamera.UpdateMouseCapture` postfix | Holding `Alt` while any plugin panel is open releases the cursor |
| NPC inventory adapter | `Container.Interact`, `GetHoverText`, `GetHoverName`, `IsOwner`, `SetInUse`, `Save`, `Load` prefixes for marked NPC containers | Opens vanilla `InventoryGui` container grid against a client mirror while server keeps NPC inventory authority |
| Cooking / fire adapters | `CookingStation` conversion & `Fireplace` interaction adapters | Native `cook`, `addFuel`, station board events, and fuel state |
| Native private commands | `Chat.InputText` prefix (client-only) | Consumes `!` input and submits through `CommandService`; ordinary chat and `/` commands proceed unchanged |
| `game.*` | `ProcessPolicy` (executable/override), `ZNet.IsServer()` | Process side selection at startup and live authority checks at runtime |

## High-value candidates

| Target | Seen in | Use case | Caveat |
|---|---|---|---|
| `Character.ApplyDamage` / `RPC_Damage` | 6 / 6 mods | Cancellable damage (`prefix false`), PvP rules | `Damage` already applies; a prefix here can veto |
| `CharacterDrop.GenerateDropList` | 6 | Loot tables, drop multipliers | Runs per kill; must stay cheap |
| `Humanoid.EquipItem` / `UnequipItem` | 12 / 6 | Equipment restrictions, slot limits | Also fires on clients for local prediction |
| `Projectile.OnHit` / `Setup` | 8 / 6 | Projectile rules, ranged balance | Fires per projectile hit |
| `Skills.RaiseSkill` | 6 | XP multipliers, skill caps | High frequency during gameplay |
| `ZDOMan.CreateNewZDO` | — | Object spawn limits, logging | Not patched in mined mods; verify on server build |
| `Player.OnSpawned` | 5 | Per-spawn buffs, teleport-on-join | Fires after character creation |
| `ZNet.OnNewConnection` / `RPC_ServerHandshake` | KG | Connection gating, allowlists | Handshake path is security-sensitive |
| `Terminal.InitTerminal` | 9 | Console commands on both sides | Client UI; not dedicated server console |

## Targets to avoid

- **`InventoryGui.*`, `Hud.*`, `TextInput.*`** — Client-only UI meaningless headless; mined mods patch them only for rendering. (The NPC inventory adapter intentionally calls `InventoryGui.Show` on client and patches only the marked `Container` adapter, not GUI internals.)
- **`*::Awake` / `*::Update` of gameplay classes** — Per-frame or scene-load hooks used by mods just to grab singletons; `Container` can retain captured references when wired to appropriate hooks.
- **Patching `UnityEngine.*` internals** — Not game code; fragile across Unity updates.

## Hook selection criteria

A hook earns a place in ValheimJS when it is:

1. **Authoritative** — executes on the process that decides the outcome (server), not purely local prediction.
2. **A funnel** — all relevant code paths pass through it (e.g. `Character.Damage` rather than every `Attack.*`).
3. **Cheap to observe** — a postfix reading a few fields with no LINQ and no per-hit allocations.
4. **Shaped for JS** — emits plain JSON payloads rather than raw live Unity/CLR object references.
