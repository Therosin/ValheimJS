---
title: Ownership & Limits
description: How native C# services, the Jint scripting host, storage sandboxes, and adapters fit together.
---

# Ownership & Limits

ValheimJS ships one BepInEx DLL (`ValheimJS.dll`). It classifies the executable once at startup, initializes shared and selected side modules, registers matching Harmony patches, and then loads JS plugins. A player host runs the `client` branch; session authority is checked live. See [Process Branches](/guide/process-branches).

```mermaid
flowchart LR
    TS["TypeScript Plugin<br/>@valheimjs/sdk"] -->|"bun build (ESM)"| JS["shared.js / server.js / client.js"]
    JS --> Jint["Jint Engine<br/>(per-plugin context)"]
    Jint --> Bind["[JsBinder] Adapters<br/>src/Bindings/"]
    Bind --> Services["Native Services<br/>src/Core/ · Services/ · World/ · AI/"]
    Services <--> Hooks["Harmony Capture Points<br/>src/Hooks/"]
    Hooks <--> Game["Valheim Game & Unity"]
```

## Native services own the behavior

### Where new code goes

One feature thread gets one home, and folders mean layers — not grab-bags:

- `src/Bindings/` — the JS surface only: `[JsBinder]` classes adapting calls; no game policy.
- `src/Core/` — process-owned native services that are not game-domain (networking, sync, environment, bridges).
- `src/Services/`, `src/World/`, `src/World/Npc/`, `src/AI/`, `src/Planning/`, `src/UI/`, `src/LLM/`, `src/Commands/` — the native service cores, one folder per thread. NPC domain types live in `World/Npc/` even when their C# namespace says `ValheimJS.Entities` (historic; namespaces are stable on purpose).
- `src/Entities/` — the player domain (`Player`, `PlayerDirectory`, `PlayerIdentity`).
- `src/Networking/` — wire transport and protocol adapters (`RpcBus`, `RoutedRpcTransport`, `ChatService`, `WebClient`).
- `src/Hooks/` — Harmony capture points; they emit events and register singletons, never policy.
- `src/Utils/` — true leaf helpers (parsers, logging, JSON) that everything may use but nothing depends on architecturally.

Moving a file keeps its namespace; `harness/Harness.csproj` compiles an explicit subset (the Unity-free core), so moves must update its include list.

| Responsibility | Owner | JS surface |
|---|---|---|
| Channel/event scopes, request completion & consumer cleanup | `Core/Networking.cs` | `net` binding & `Rpc` facade |
| Binary frame validation, codec, deltas & stream scopes | `Core/NetworkSync.cs` | `sync` binding & `Sync` facade |
| Routed RPC registration & wire-level request correlation | `Networking/RpcBus.cs`, `Networking/RoutedRpcTransport.cs` | Reached through native networking services |
| Identity/profile records & small publisher-owned metadata | `Services/AccountService.cs` | `AccountService` queries & metadata operations |
| Verified connections mapped to persistent accounts | `Services/AccountSessions.cs`, `Entities/PlayerIdentity.cs` | `AccountService.fromPeer(...)` |
| Default roles, role grants, direct grants/denials & catalogue | `Services/PermissionService.cs` | `PermissionService` queries (no JS editing methods) |
| Command routes, aliases, access checks, async stages & lifetime | `Commands/ChatCommands.cs`, `Commands/` | `ChatCommand` & `ChatCommands` |
| Condition sampling, edges, per-handler isolation & cadence | `Utils/ConditionObserver.cs`, `Bindings/SignalBindings.cs` | `signals` binding & SDK `signals` / `predicates` |
| Player identity/state resolution (`uid ↔ peer ↔ ZDO`) | `Entities/PlayerDirectory.cs`, `Entities/Player.cs` | `players` binding & `ValheimPlayer` |
| World simulation registry, lifecycle, ZDO writes & ownership | `World/WorldManager.cs`, `World/WorldOwnership.cs` | `npc` binding; future world kinds |
| Relevance subscriptions & control messages | `World/WorldRelevancy.cs`, `World/WorldMessages.cs`, `World/WorldManager.cs` | Clients receive relevance diffs on `valheimjs:world` |
| Native NPC body, `BaseAI` movement & state adapter | `World/Npc/NpcPrefabs.cs`, `World/Npc/VjsNpcAI.cs`, `World/Npc/NpcBehavior.cs` | `npc` binding & `ValheimBaseNPC` |
| Vanilla NPC inventory UI & server-authoritative mirror | `World/Npc/NpcInventoryUi.cs`, `World/Npc/NpcInventoryContainerPatches.cs`, `World/VjsInventory.cs` | Native `InventoryGui` interaction (no JS panel) |
| Native cooking/fire interaction adapters | `AI/Extensions/CookingStation.cs`, `AI/Extensions/Fireplace.cs`, `AI/Extensions/NativeInteractions.cs` | `cook` / `addFuel` verbs, `inputs` / `state`, board events |
| Native plan execution, planner selection & utility policy | `Planning/PlanHost.cs`, `Planning/PlannerHost.cs`, `Planning/UtilityHost.cs`, `Planning/UtilityMath.cs` | `ctx.run` / `PlanHandle`, `Planner`, `UtilityAI`; `planning` binding |
| Declarative YAML panels & flat host UI | `Core/Ui/UiCompiler.cs`, `Bindings/UiBindings.cs`, `UI/`, `Core/ValheimJsHost.cs` | `ui` binding & SDK `ui` facade |
| Perception store, durable memory & YAML AI bridge | `World/Npc/NpcModels.cs`, `World/Npc/NpcBehavior.cs`, `Core/AiSenses.cs`, `Bindings/AiBindings.cs` | `npc.sensed` / `npc.memory`; `ai` with `ctx.state.senses` |
| World-space line/mesh drawing & server replication | `Debugging/WorldDraw.cs`, `Bindings/DrawBindings.cs` | `draw` binding & SDK `draw` |
| Private command submission/replies over `valheimjs:commands` | `Networking/CommandService.cs`, `Hooks/CommandInputHook.cs` | `!` input & private `Commands` lines |
| Script engine, branch components, dependency order, contexts & timers | `Scripting/` | Plugin descriptors & host API |
| YAML behaviour engine & perception bridge | `AI/BehaviourTree.cs`, `AI/AiSenses.cs` | `ai` binding & SDK `ai` facade |
| Reactive blackboard, channels, signals & middleware | `Core/ReactiveBlackboard.cs`, `Bindings/BoardBindings.cs` | `board` binding & SDK `board` facade |
| Native values, cadence, scoped registries & JS classes | `Scripting/Binding/` (`JsPayload`, `Ticker`, `ScopedBindings`, `JsCallback`), `Scripting/Types/` (`JsTypeRegistry`) | `ReturnKind.Native`, `[JsType]` classes, all bindings |
| Atomic per-document persistence | `Storage/DocumentDatabase.cs` | Plugin document store & host service stores |
| Read-only shipped plugin files & templates | `Bindings/AssetBindings.cs` | `assets` binding & `importText` / `importYaml` / `importToml` |
| Allowlisted outbound HTTP, limits & plugin request cleanup | `Networking/WebClient.cs`, `Bindings/WebBindings.cs` | `web` SDK facade |

Bindings adapt values and callbacks; the SDK shapes calls and types without owning subsystem registries. Native services never depend on JS binding classes. Game-specific hooks, transport, and connection adapters surround engine-independent cores tested by the headless `harness/`.

::: info Dormant `ChatService`
`Networking/ChatService.cs` is retained but deliberately dormant and never constructed at startup. Its existing code only receives server announcements on `valheimjs:chat/message` and displays a `Server` shout-style line; it does not implement commands or the active command transport.
:::

## Execution and failure boundaries

- **Main-thread pumping:** The Unity main-thread update pumps native network completions every frame. JS timers and promise jobs pump at `Runtime.TickMs` (`200 ms` by default).
- **Heartbeat vs authority:** `onServerTick` comes from a ~1 Hz `ZNet.Update` patch and also fires on connected clients. Neither its name nor process side proves authority — account and policy services require `ZNet.IsServer()` in a live session.
- **Async contracts:**
  - `setup`, `teardown`, RPC responders, and command `help` callbacks are synchronous.
  - Commands await `validate` and `execute`, rechecking role/permission policy before both stages.
  - Ordinary event-hook promise results are ignored.
- **Failure isolation:**
  - Synchronous hook failure unloads only that plugin.
  - Failing interval stops only that interval.
  - Command failure ends that invocation; request responder failure fails that request.
  - Observed `signals` conditions are sampled at most once per tick: a failing predicate keeps its previous value, and a failing handler is logged without stopping other subscriptions or the plugin.
- **Context restoration:** Callbacks and promise jobs restore their owning plugin context. Cross-plugin exports are ordinary JS calls: capture provider-owned collections or scoped APIs when exporting operations. `use(...)` does not switch the executing provider automatically or perform an RPC.
- **Shutdown & reload:** Shutdown unloads scripts while services remain usable, releases native command scopes, then stops network scopes and `RpcBus`. Script reload reconstructs all branch components and clears in-memory registrations, timers, and requests while preserving host account/policy services and durable files.

## Storage boundaries and known limits

| Store | Location | Intended use |
|---|---|---|
| Plugin documents & files | `data/<plugin>/` | Detailed private plugin state |
| Host string storage | `data/<plugin>/storage.json` | Small string key/value convenience store |
| Account store | `services/accounts/` | Verified identities, host profile fields, small shared publisher records |
| Policy store | `services/permissions/` | Role definitions, account policy, permission descriptions |

- **Account metadata:** JSON objects capped at **16 KiB** per publisher/account. Other plugins on the authority may read them; only the publisher writes its namespace. Use shared links (like a bank-account id) for discovery while keeping actual authorization in provider exports.
- **Document backend:** Caches collections in memory. Not a multi-process database, has no cross-document transactions, and does not observe external disk edits. Writes fail explicitly and update the cache only after successful atomic file replacement.
- **String storage:** `data/<plugin>/storage.json` is an atomically replaced JSON object of base64-encoded keys and values; safe for arbitrary text, not a transactional store.
- **Filename key rules:** Legacy document filename encoding can collide (e.g. `a/b` and `a_002fb`). Plugin database operations now reject collection names and document ids outside `1–80` lowercase ASCII letters, digits, and hyphens (plus Windows device names). Existing legacy files remain untouched and require deliberate migration; case-conflicting legacy filenames/folders are rejected rather than overwritten. Host account/publisher stores keep their existing internal keys.
- **Plugin isolation:** Host-enforced, not SDK-enforced. Scoped bindings receive the calling plugin name through a per-plugin closure and owner-check removals (`net.off`, `sync.off`, command unregister/reply). World spawn handles are owner-tagged in `Core/SpawnHandleTable` (`destroy`/`alive`/`getData`/`setData` reject foreign handles; `spawn`/`setData`/`destroy` require live authority plus ZDO ownership). The deliberate naming caveat: RPC channel/event and sync stream names are process-wide, and `meta.sender` carries no plugin attribution.
- **Current scope boundaries:** General player-owned stats/inventory APIs, general chat broadcasting, new content registration, and automatic sync replication are not implemented. NPC body/container inventory is implemented and opens through the native vanilla container UI; player inventory remains client-owned. See the [API Roadmap](/runtime/roadmap).
- **Heartbeat shape:** `onServerTick` delivers the same shape as `game().snapshot()`: `{ world, peers, day, dayFraction, timeOfDay }` (`ServerTickPayload`).

## Verification coverage

`task check` executes: typechecking, SDK unit tests, native C# build, generated-declaration drift check (`task declarations:check`), plugin bundling, headless harness probes (binding, process, networking, commands, accounts, management, world handles, world manager relevance/messages, signals, types, behaviour, planning, capabilities, capability integration, AI, UI, life-demo, blackboard, NPC, assets, web, LLM, JSON), and example reloads.

Live checks against deployed client and dedicated server processes verify startup, private commands, Valheim admin recognition, management CRUD, default-role persistence, account lookup/shared-data boundaries, network requests/binary frames, contextual help, heartbeat payload, client-only `ui`/`input` exclusion, session-scoped spawn handles, NPC inventory persistence across save/restart, and native fireplace/cooking affordances. (Player-host authority-transition checks remain manual live verification beyond headless transition tests.)
