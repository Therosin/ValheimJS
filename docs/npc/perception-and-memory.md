---
title: Perception & Memory
description: How NPCs scan characters, hearing, and world objects, query the perception store, persist durable ZDO memory, and hook into signals.
---

# Perception & Memory

Each NPC owns a cached perception store refreshed on demand (100 ms cache) when a hook or query reads it, so NPCs without script readers pay no scan cost. Entries persist after entities leave range so NPCs can remember lost targets, homes, chests, or players they encountered earlier.

## Data shapes

### `NpcSensed`

```ts
interface NpcSensed {
    id: string; name: string; kind: string; prefab: string | null; faction: string;
    pos: { x: number; y: number; z: number };   // last known world position
    rel: { x: number; y: number; z: number };   // relative to the NPC
    distance: number; bearing: number;          // signed angle from NPC facing
    visible: boolean; inRange: boolean; ready: boolean; enemy: boolean;
    /** Native noise radius emitted by a character; 0 for objects. */
    noise: number;
    /** Native hearing rule: within NPC hear range and target's noise radius. */
    audible: boolean;
    isPlayer: boolean; isNpc: boolean; isTamed: boolean; isDead: boolean;
    level: number; isObject: boolean;
    health: number; maxHealth: number;
    firstSeen: number; lastSeen: number;        // seconds since first/last in-range contact
    seenCount: number;
    /** Object capabilities; populated for world objects. */
    toolTier?: number;
    tags?: string[]; verbs?: string[]; requires?: string[]; inputs?: string[];
    gives?: string[]; state?: string | null; usable?: boolean;
}
```

- **`ready`:** Harvestable flag for pickables (read directly from the ZDO even while culled), alive state for characters, and `true` for other objects.
- **`audible`:** Uses Valheim's native hearing rule (distance within the NPC's hear range — capped at 12 m indoors — and within the target's active noise radius emitted when attacking, jumping, or landing). Set `perception.hearing` (`0` reuses `radius`) and filter with `npc.sensed(this, { audible: true })` to detect sounds without sight.
- **`enemy`:** Mirrors `BaseAI.IsEnemy`, including tamed and faction group overrides.
- **World objects:** When `perception.objectRadius > 0`, objects enter `view.objects` and `npc.sensed` with `isObject: true` and `kind` set to `pickable`, `tree`, `rock`, `container`, `fireplace`, `door`, `bed`, `smelter`, `station`, `cooking`, `item`, or `portal`.
  - Items and pickables populate `item` (normalized type, quality, stack, durability, weight, armor, tool tier, damage channels, food values, equip slot).
  - Containers expose a cheap `container` summary (slots, free space, category counts/amounts, best food, scan age); read full items via `world().container(id).items`.
  - Characters expose `equipment` for currently equipped hand/armor slots (not backpack contents).

### `NpcView`, `NpcStats`, and `NpcAction`

```ts
interface NpcView {
    id: string; kind: string; x: number; y: number; z: number;
    health: number; maxHealth: number; isAlive: boolean;
    faction: string; isTamed: boolean; level: number;
    home: { x: number; y: number; z: number };
    swimming: boolean;
    combat: { engaged: boolean; threatId: string | null };
    self: NpcStats | null;       // live body stats; null while body is culled
    action: NpcAction | null;    // current native action
    environment: { day: number; isDay: boolean; biome: string; weather: string | null } | null;
    nearby: NpcSensed[];         // current characters
    remembered: NpcSensed[];     // lost contacts, last-known positions
    objects: NpcSensed[];        // in-range world objects
}

interface NpcStats {
    health: number; maxHealth: number; healthRatio: number;
    stamina: number; maxStamina: number; staminaRatio: number;
    eitr: number; maxEitr: number; eitrRatio: number;
    food: FoodSlot[];
    statusEffects: StatusEffect[];
    hungry: boolean;             // true when no active food slot
}

interface NpcAction {
    seq: number;                 // monotonic; increments on every issued intent
    kind: "idle" | "stop" | "moveTo" | "wait" | "lookAt" | "face" | "pick" | string;
    status: "idle" | "running" | "paused" | "arrived" | "failed" | "cancelled";
    reason: string | null;
    target: { x: number; y: number; z: number } | null;
    targetId: string | null;
    progress: number | null;     // 0..1 for running moveTo, 1 on arrival
}
```

### Tuning perception per kind

```ts
npc.register(makeWanderer(), {
    kind: "wanderer",
    body: "Dverger",
    tickMs: 500,
    perception: {
        radius: 24,          // character scan radius
        max: 12,             // entries in view.nearby
        viewRange: 24,       // sight range
        viewAngle: 90,       // half-angle (90 = front hemisphere)
        lineOfSight: true,   // raycast against terrain/pieces
        includePlayers: true,
        includeCreatures: true,
        includeTamed: true,
        includeNpcs: true,
        includeDead: false,
        objectRadius: 12,    // enables world-object scan
        objectMax: 8
    }
});
```

## Querying the store

Prefer native `npc.sensed`, `npc.findObject`, and `npc.findObjects` queries over manual JS array loops:

```ts
npc.sensed(this, { radius: 12, dir: { x: 0, z: 1 }, angle: 45, kinds: ["player"] });
npc.sensed(this, { enemy: true, visible: true });
npc.sensed(this, { kinds: ["container"] });      // world objects when objectRadius > 0
npc.sensed(this, { remembered: true, max: 64 }); // includes lost contacts
```

- `dir` defaults to NPC facing; `angle` is a half-angle.
- `kinds` accepts `"player"`, `"npc"`, `"creature"`, `"tamed"`, `"enemy"`, `"dead"`, or an exact kind/prefab/object class. Results are sorted by distance and capped by `max` (default `32`).
- Declarative `findObject` / `findObjects` filters run inside C# and fail loudly on unknown fields or operators — see [`npc` Perception store](/api/npc-and-ai#perception-store).

## Durable memory (`npc.memory`)

The perception store holds transient game-derived contacts (`firstSeen`, `lastSeen`, `seenCount`). Facts owned by your plugin — home assignments, player ownership, interaction history, quest flags — belong in `npc.memory(entity)`:

```ts
const memory = npc.memory(this);
const player = npc.sensed(this, { players: true })[0];
if (player) memory.owner = player.id; // ZDO id; resolve accounts separately
memory.interactions = {
    ...(memory.interactions as Record<string, number> ?? {}),
    [chestId]: Date.now()
};
npc.setMemory(this, memory);
```

- `npc.memory` persists on the NPC ZDO under `vjs.memory` (**16 KiB** JSON limit) and survives server restarts and scene culls.
- Use `this.state(key)` / `this.setState(key, value)` (`vjs.s.<key>`) for small string keys, and `npc.memory` for structured data.

### Orphan cleanup

Scripted NPC ZDOs carry `vjs.sim`, `vjs.plugin`, and `vjs.kind`. After plugins load (and periodically thereafter), the server removes VJS-marked ZDOs whose plugin/kind is no longer registered so uninstalled plugins do not leave missing-prefab spam in saves. Pre-marker `vjs_npc_wanderer` objects are cleaned up via a legacy hash fallback.

## Signals observe the same store

Because perception is cached on the NPC tick, `signals` predicates can inspect the store cheaply:

```ts
import { signals } from "@valheimjs/sdk";

const observer = signals({ intervalMs: 250 });
observer.observe("hunter-threat", () =>
    npc.handles("hunter").some(entity =>
        npc.sensed(entity, { enemy: true, visible: true, radius: 24 }).length > 0
    )
);
observer.on("hunter-threat:Enter", () => log("a hunter sees an enemy"));
```

For single-NPC edges, include the entity id in the condition name or track state in `ctx.state`.
