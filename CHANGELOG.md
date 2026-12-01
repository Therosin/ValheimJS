# Changelog

## Unreleased

- Event relay: client-observed mob deaths (`Character.OnDeath` runs on the engaging player's
  client because vanilla transfers mob ownership) are forwarded to the authority, which
  re-emits `onCharacterDied` with at-most-once semantics — first report of a ZDOID within a
  30 s window wins, later duplicates (ownership races) are dropped. Payload gains a stable
  `zdoId` key. Design documented in `docs/runtime/contracts.md`; new relay harness probe.
- `onCharacterSpawned` event: vanilla creature bodies becoming active (`Character.Awake`
  postfix; re-fires after body unload). With `onCharacterDied` this completes vanilla-mob
  observation for spawn/kill quest logic.
- `inventory` namespace: server-authoritative player inventory operations over the owning
  client's responder (`valheimjs:player` channel) — `read(id, done)`, `grant(id, prefab, count,
  quality, done)` (a full inventory drops the stack at the player's feet) and `take(id, prefab,
  count, quality, done)`. Requests to players without a ValheimJS client time out; the trust
  model (client-applied, client-acknowledged) is documented in the new runtime Contracts page.
- `docs/runtime/contracts.md`: the authority/owner-relay, networking (incl. the honest
  peer-id trust model) and inventory contracts, with sequence diagrams.
- `console` namespace: `console.run(command)` executes vanilla terminal commands (kick, ban, save,
  ...) from live world authority — the escape hatch where no dedicated binding exists.
- `onCharacterDied` event: vanilla mob/boss deaths observed on the simulating process (world
  authority); player deaths continue to surface as `onPlayerDied`/`onPlayerRespawned`.
- Capability gaps: `docs/runtime/roadmap.md` now maps the popular Thunderstore mods against the
  current plugin surface and names the three primitives that unlock most gaps (player inventory
  read/mutate, vanilla world-event observation, custom content registration).
- Layout: source files re-homed to their feature threads (no namespace changes): `RpcBus` and
  `WebClient` → `Networking/`, `ReactiveBlackboard` → `Core/`, `ChatCommands` → `Commands/`,
  `PlayerIdentity`/`PlayerLookup` → `Entities/`, NPC domain types → `World/Npc/`,
  `PluginLogger` → `Scripting/`. `Core`/`Utils`/`Entities` are no longer grab-bags; the layering
  rule is documented in the runtime ownership page.
- Host inspection: `!inspect [plugin]` chat command (Valheim admin or `valheimjs.manage`) lists
  loaded plugins and reports one plugin's hooks, live timers, exports and `ctx.state` as clamped
  JSON. Backed by `JsRuntime.Inspect`, verified by a new harness probe.
- Events: `onPlayerDied` / `onPlayerRespawned` (authority-side heartbeat over the character ZDO
  `dead` flag), client-observer `onPlayerPickup` (`Humanoid.Pickup` postfix), `onItemAdded`
  (crafted/granted stacks via the name-based `Inventory.AddItem` overload) and `onContainerOpened`
  (`InventoryGui.Show` postfix; plugin-driven NPC panels excluded).
- Player mutations (vanilla authority model): `players.heal(id, amount)`, `players.teleport(id, x, y, z)`,
  `players.applyStatus(id, statusName)` and `players.dropItem(id, prefab, count, quality)` — authority-only
  relays of vanilla owner-executed RPCs (`RPC_Heal`, `RPC_TeleportPlayer`, `RPC_AddStatusEffect`) plus a
  server-side ItemDrop grant; works with vanilla clients, no ValheimJS receiver needed.
- Chat output: new `chat` namespace with `announce(text)` — server-authoritative announcements
  shown in every connected player's chat window (dedicated server and player host). The
  previously dormant `ChatService` now runs on every process and displays authority-sourced
  messages.
- Planning: C# owns plan cursors, retries, timeouts, native action settlement, goal selection,
  cooldowns, preemption and utility selection/feedback/prerequisites. JS keeps goal callbacks,
  `PlanHandle`, and plugin actions.
- Behaviour goals: goals can declare `behaviour: { tree, state, action, condition, exec }`; the
  shared C# behaviour service instantiates and releases the tree. Life-demo no longer owns a tree
  lifecycle.
- Breaking: `new Plan(...)` is replaced by `ctx.run(...)` returning `PlanHandle`. The old JS plan
  loop and native action wrappers are removed; native `follow` and implicit `interact`/`harvest`
  approach remain host-owned plan semantics.
- NPC inventory: humanoid NPCs now open the vanilla `InventoryGui` container panel. The server
  remains authoritative; the client edits a mirror synchronized with native item serialization,
  and the NPC's body is frozen while the UI is open.
- Behaviour goals expose `inputs` and `state` for native cooking/fuel affordances; the life demo
  prefers cooked food, refuels empty fire pits, and withdraws wood when needed.
- NPC lifecycle: goal `commitMs` and `urgent` preemption semantics.
- Resource intents: bridge-authoritative reservations with per-actor ownership and TTL.
- Collection: `target-missing` / `not-loaded` revalidation, loading hold and retry.
- Hunting: crouch intent, prey scan, attack, loot window, look-around and stop reasons.
- Cooking: server-safe `CookingStation` adapter with board completion events.
- Storage: mixed material deposits, raw-food supply for cooking and access fallback.
- Feedback: hunt reward vs injury, duration and damage-event evaluation.
- Native NPC combat now yields to scripted movement/look/stop intent.

## Notes

- Resource intents are intentions, not native item ownership.
- `not-loaded` is distinct from contention and requires load-aware retry.
- Client BepInEx deployment must happen while the Valheim client is closed.
