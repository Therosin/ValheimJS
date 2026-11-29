---
title: Overview & Spawning
description: Architecture of server-authoritative scripted NPCs, registration, spawning, auto-combat, door navigation, and limits.
---

# NPCs & AI

ValheimJS owns NPC movement, navigation, and ZDO persistence on the server. `ZNetScene` instantiates live Unity bodies only inside Valheim's active scene area around the server's reference position (a connected player), so an NPC outside active range retains its ZDO and active intent without a live body until a player approaches. The authority re-syncs the reference before every scene create/destroy pass and replays the stored intent when the body re-instantiates.

```mermaid
flowchart LR
    T["NPC tick (tickMs)"] --> P["Perception scan<br/>characters + world objects"]
    P --> S["Per-NPC store<br/>recognized + remembered"]
    S --> V["NpcView / npc.sensed"]
    V --> AI["AI tick<br/>ctx.state.senses"]
    AI --> A["action / condition"]
    A --> I["Intent<br/>moveTo / wait / lookAt / face / stop"]
    I --> T
    S --> SIG["signals predicates"]
    I --> H["onAction"]
    P --> H2["onSensed"]
```

## Capabilities, not behaviour

The host exposes facts and verbs — native hearing (`noise`, `audible`, `onHeard`), damage (`onDamaged`), affordances (`npc.affordances`, `interact`), and action primitives (`moveTo`, `wait`, `face`, `pick`, `stop`) — without prescribing behaviour. Guard, villager, animal, and worker behaviours are plugin policy built from those primitives.

## Register and spawn

`npcBase()` returns the native `ValheimBaseNPC` constructor. Call it only while a plugin context is active (inside `setup()`, never at module top level):

```ts
import { authorityHandler, definePlugin, log, npc, npcBase, players } from "@valheimjs/sdk";

function makeWanderer() {
    const Base = npcBase();
    return class Wanderer extends Base {
        onTick() {
            this.idle();
        }
    };
}

export default definePlugin({
    version: "1.0.0",

    setup() {
        npc.register(makeWanderer(), {
            kind: "wanderer",
            body: "human",
            tickMs: 500,
            faction: "Players"
        });
    },

    onServerTick: authorityHandler(ctx => {
        if (ctx.state.spawned || !npc.available()) return;
        const player = players().online()[0] ?? players().local();
        if (!player) return;

        const entity = npc.spawn("wanderer", {
            position: { x: player.x + 3, y: player.y, z: player.z },
            name: "Wanderer"
        });

        if (entity) {
            ctx.state.spawned = true;
            log(`spawned ${entity.id}`);
        }
    })
});
```

### Registration options

- **`kind`:** Plugin-facing kind matching `^[a-z0-9_-]{1,32}$`. Kinds are **global**: a second plugin registering the same `kind` fails loudly instead of silently overwriting the first. The vanilla `body` prefab is cloned once as `vjs_npc_<kind>`.
- **`faction`:** Sets the clone's `Character.Faction` (`"Players"` makes a companion fight the same enemies players do).
- **`tickMs`:** Clamped to `100..5000` ms (default `500` ms).
- **`items`:** Optional array of native item prefab names placed into the body inventory once on first spawn (e.g. `["Club", "Raspberry"]`); the first weapon found is equipped automatically.
- **`autoEngage`:** Opt-in auto-combat (`false` by default). When `true`, an NPC damaged by a non-player (or by a player while tamed) fights back until the threat clears. While fighting, `view.action` reports `status: "paused"`, `reason: "combat"`, and `view.combat` carries `{ engaged, threatId }`. Issuing any intent (including `idle`/`stop`) cancels auto-combat.
- **`autoOpenDoors`:** On by default (`true`). While moving, the body opens a closed door within 3 m ahead, including keyed doors if it carries the key. Disable per kind to control doors explicitly via `affordances`/`interact`.
- **`perception`:** Configures character/object scan radii, FOV, hearing, and filters — see [Perception & Memory](/npc/perception-and-memory).

## Authority, cadence, and limits

::: warning Server-authoritative simulation
- **Server only:** Spawning, actions, perception scans, and memory writes run on the server authority (`onTick`, `onSensed`, `onAction`, `onHeard`, `onDamaged` never run on non-authoritative clients). Clients receive replicated poses and can read `npc.perception` / `npc.handles` for presentation.
- **Cadence:** `tickMs` is clamped to `100..5000`; the host pump sets the floor. Keep `ai.tick(brain, deltaSeconds)` aligned with `tickMs / 1000`.
- **Store retention:** Recognized entries remain in memory for **5 minutes** after leaving range, then prune automatically. `npc.memory` persists on the ZDO until modified or cleared.
- **Instance & size caps:** Up to **32** live NPCs per kind per plugin; **16 KiB** JSON limit for `npc.memory`; perception query `max` defaults to **32**.
- **Combat & interaction scope:** Opt-in auto-combat (`autoEngage`) and explicit `attack`/`jump`/`interact`/`pick` exist; never fake combat by mutating health or teleporting. Building, taming, and dialogue remain out of scope until native actions are added.
:::

## Section guide

1. [Perception & Memory](/npc/perception-and-memory) — `NpcSensed`, `NpcView`, declarative `findObject`/`findObjects` queries, durable `npc.memory`, orphan cleanup, and `signals`.
2. [Actions & Crafting](/npc/actions-and-crafting) — `moveTo`/`wait`/`face`/`pick`/`attack`, body & container inventories, interactable affordances, standard recipe crafting, and core blackboards.
3. [Behaviour Trees](/npc/behaviour-trees) — Compiling YAML trees, `ctx.state.senses` injection, native `findObjects`/`forEach`/`moveTo` nodes.
4. [Planning & Utility AI](/npc/planning) — `registerCapability`, `generatePlan`/`submitPlan`, `Planner`, `UtilityAI`, `commitMs`, `npc.reserve`, cooking stations, and fireplaces.
5. [Examples & Debugging](/npc/examples) — Full companion hunter plugin, two-villager `life-demo` architecture, and `npc.debug`/`ai.debug` tracing.
