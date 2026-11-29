---
title: NPCs, AI & Signals
description: API reference for npc, ValheimBaseNPC, ai, board, planning, and signals namespaces.
---

# NPCs, AI & Signals

For full tutorials and complete NPC examples, see [NPCs & AI](/npc/).

## `npc`

```ts
npc.available(): boolean
npc.debug(enabled: boolean): boolean
npc.register(ctor, { kind, body, tickMs?, faction?, items?, autoEngage?, autoOpenDoors?, perception? }): void
npc.spawn(kind, { position: { x, y, z }, name? }): ValheimBaseNPC | null
npc.despawn(entity): boolean
npc.handles(kind): ValheimBaseNPC[]
npc.perception(entity): NpcView | null
npc.sensed(entity, filter?): NpcSensed[]               // store query; remembered: true includes lost contacts
npc.findObject(entity, kind, query?): NpcSensed | null // nearest declarative match
npc.findObjects(entity, kind, query?): NpcSensed[]     // all declarative matches
npc.affordances(entity, target): NpcAffordances        // verbs/support for one target object
npc.interact(entity, target, options?): NpcInteractionResult
npc.attack(entity, target, secondary?): ActionResult
npc.jump(entity): ActionResult
npc.defineRecipe(id, { recipe?, conditions? }): void
npc.recipe(name): CraftRecipe | null
npc.recipesFor(outputPrefab): CraftRecipe[]
npc.registerCondition(name, handler): void
npc.canCraft(entity, recipe): CraftCheck
npc.craft(entity, recipe): CraftResult
npc.stats(entity): NpcStats | null
npc.inventory(entity): Inventory                       // owned NPC body inventory
npc.container(handle): Inventory                       // world container by durable ZDO id (`user:counter`)
npc.memory(entity): Record<string, unknown>            // durable plugin-owned memory
npc.setMemory(entity, value): boolean
npc.reserve(handle, owner, ttlMs?): boolean
npc.release(handle, owner): void
npcBase(): new (handle: string) => ValheimBaseNPC
```

`ValheimBaseNPC` is a native class registered in `JsTypeRegistry`:

```ts
readonly id: string; kind: string; name: string;
readonly x, y, z: number; readonly health, maxHealth: number; readonly isAlive: boolean;
moveTo(x, y, z, run: boolean): ActionResult;   // async; outcome in view.action
idle(): ActionResult;                          // wander near home
stop(): ActionResult;                          // stand still
wait(seconds: number): ActionResult;
lookAt(x, y, z): ActionResult;
face(entityId: string): ActionResult;
pick(entityId: string): ActionResult;
affordances(targetId: string): NpcAffordances;
interact(targetId: string, options?: NpcInteractOptions): NpcInteractionResult;
attack(targetId: string, secondary?: boolean): ActionResult; // live character in weapon range
jump(): ActionResult;
state(key): string | null;
setState(key, value): boolean;
removeState(key): boolean;
stateKeys(): string[];
```

- `npc.inventory(entity)`, `world().container(target)`, and `npc.container(handle)` (durable `user:counter` ZDO id only; use `world().container(target)` for managed session handles) share the `Inventory` facade.
- Humanoid NPCs also expose the native vanilla `InventoryGui` container UI to nearby players (not a plugin UI panel).
- Call `npcBase()` only while a plugin context is active (`setup()`), and register a unique `kind` matching `^[a-z0-9_-]{1,32}$` (cloned prefab `vjs_npc_<kind>`):

```ts
function makeWanderer() {
    const Base = npcBase();
    return class Wanderer extends Base {
        onSpawn(view: NpcView) {}
        onRehydrate(view: NpcView) {}
        onSensed(entry: NpcSensed) {}
        onAction(view: NpcView, action: NpcAction) {}
        onTick(view: NpcView) { this.moveTo(5, view.y, 0, false); }
        onDespawn() {}
    };
}

export default definePlugin({
    setup() {
        npc.register(makeWanderer(), {
            kind: "wanderer",
            body: "human",
            tickMs: 500,
            faction: "Players",
            perception: {
                radius: 24, max: 12, viewRange: 24, viewAngle: 90,
                lineOfSight: true, objectRadius: 12
            }
        });
    }
});
```

### Perception store

Every NPC updates its perception store on demand on its tick, retaining entries for 5 minutes after leaving range:

```ts
interface NpcSensed {
    id: string; name: string; kind: string; prefab: string | null; faction: string;
    pos: { x: number; y: number; z: number };
    rel: { x: number; y: number; z: number };
    distance: number; bearing: number;
    visible: boolean; inRange: boolean; ready: boolean; enemy: boolean;
    isPlayer: boolean; isNpc: boolean; isTamed: boolean; isDead: boolean;
    level: number; isObject: boolean;
    toolTier?: number;
    tags?: string[];              // wood, stone, food, container, loot, ...
    verbs?: string[];             // harvest, pick, pickup, store, take, cook, ...
    requires?: string[];          // chop, pickaxe, player
    inputs?: string[];            // prefab/item names consumed by this target
    gives?: string[];             // prefab/item names
    state?: string | null;        // empty, burning, full, ...
    usable?: boolean;             // NPC satisfies requires with current gear
    health: number; maxHealth: number;
    firstSeen: number; lastSeen: number;
    seenCount: number;
}

interface NpcView {
    id: string; kind: string; x: number; y: number; z: number;
    health: number; maxHealth: number; isAlive: boolean;
    faction: string; isTamed: boolean; level: number;
    home: { x: number; y: number; z: number };
    swimming: boolean;
    combat: { engaged: boolean; threatId: string | null };
    action: NpcAction | null;
    environment: { day: number; isDay: boolean; biome: string; weather: string | null } | null;
    nearby: NpcSensed[];
    remembered: NpcSensed[];
    objects: NpcSensed[];
}
```

Query with `npc.sensed` or declarative `npc.findObject` / `npc.findObjects`:

```ts
npc.sensed(this, { radius: 12, dir: { x: 0, z: 1 }, angle: 45, kinds: ["player", "creature"] });
npc.sensed(this, { enemy: true, visible: true });
npc.sensed(this, { remembered: true, max: 64 });

const tree = npc.findObject(this, "tree", {
    where: {
        tags: { anyOf: ["wood", "sapling"] },
        distance: { lte: 24 },
        usable: true
    }
});

const loot = npc.findObjects(this, "item", {
    where: { tags: { anyOf: ["wood", "sapling"] }, distance: { lte: 6 } },
    orderBy: "distance",
    take: 16
});
```

- `where` is an implicit **AND** over `NpcSensed` fields (`kind`, `prefab`, `name`, `tags`, `verbs`, `requires`, `ready`, `usable`, `visible`, `inRange`, `enemy`, `isPlayer`, `isNpc`, `isTamed`, `isDead`, `isObject`, `food`, `distance`).
- Set operators: `anyOf`, `allOf`; `distance` accepts `{ lte, gte, eq }`; logical groups: `{ and: [...] }`, `{ or: [...] }`, `{ not: {...} }`.
- `orderBy` accepts `distance`, `health`, `level`, or `seenCount`; `take`/`max` and `skip` bound results; `includeRemembered` includes lost contacts. Unknown fields/operators fail loudly.

### Durable memory

`npc.memory(entity)` stores a plugin-owned JSON object on the NPC ZDO (`vjs.memory`, **16 KiB** limit) across restarts:

```ts
const memory = npc.memory(this);
const player = npc.sensed(this, { players: true })[0];
if (player) {
    memory.lastPlayer = { id: player.id, name: player.name, at: Date.now() };
    npc.setMemory(this, memory);
}
```

### Actions and hooks

- `onAction` fires once per settled action (`arrived`, `failed`, `cancelled`); issuing a new intent cancels the active one (`cancelled` / `superseded`).
- `onSensed` fires once for each newly added character or object.
- **Rules:** Server-only writes/hooks; ZDO keys `vjs.sim`, `vjs.plugin`, `vjs.kind`, `vjs.name`, `vjs.home.*`, `vjs.action.*`, `vjs.memory`, and `vjs.s.<key>`; `tickMs` clamped to `100..5000`; max **32** live instances per kind per plugin; **5-minute** perception memory retention.

## `ai`

```ts
ai.debug(enabled: boolean): boolean
ai.compile(yaml, { source?, imports?, warn? }): string
ai.instantiate(tree, { this?, state?, exec?, action?, condition?, random?, senses?, maxJumpsPerTick? }): string
ai.tick(instance, deltaTime?): { status: "success" | "failure" | "running" | "cancelled"; output: unknown }
ai.state(instance): Record<string, unknown>
ai.set(instance, key, value): void
ai.status(instance): "success" | "failure" | "running" | "cancelled"
ai.cancel(instance): void
ai.reset(instance, resetState?): void
ai.release(instance): boolean
ai.unload(tree): boolean
```

YAML trees support `sequence`, `selector`, `random`, `action`, `condition`, `goto`, `use`, `forEach`, `execBefore`/`exec`/`execAfter`, `@[state]` references, and `out`. Compile once and instantiate per entity; tick explicitly from `onServerTick` or `onTick`.

- **Imports:** Pass `{ imports: { alias: yamlText } }` to `ai.compile` (never reads YAML from disk).
- **Callbacks:** `ctx.args` is a resolved copy; `ctx.state` syncs back after each `action`/`condition`/`exec` call; `ctx.this` holds the passed target. Actions return `"success"`, `"failure"`, `"running"`, or `{ status, output }` (`undefined`/`null` = `"success"`); conditions return `boolean`. `exec` passes snippet text (no embedded YAML script interpreter).
- **Scope & limits:** `goto` is scoped to the same YAML file (`maxJumpsPerTick` defaults to `64`). Max **32** trees, **64** instances, **32** imports per plugin; **512 KiB** YAML limit.
- **NPC senses injection:** When `this` has a string `id` (`ValheimBaseNPC`), `ctx.state.senses` is injected before every tick (`senses: false` opts out). `ai.debug(true)` logs tree execution traces to the plugin log.

## `board`

Each plugin owns a local `Blackboard`: `board.local(name)` scopes state/events per entity or behaviour, `board.shared(name)` addresses a world-shared channel across plugins, and `board.join(name)` creates a disposable membership that tracks and cleans up its subscriptions:

```ts
const local = board.local(`npc:${entity.id}`);
local.set("activity", "wander");
local.emit("activity:start", { activity: "wander" });

const village = board.join("village:oakwood");
village.onSignal("threat:seen", (_name, threat) => local.emit("heard:threat", threat));
village.emit("villager:online", { id: entity.id });

const watch = local.onChange("activity", (key, value, oldValue, channel) => { /* ... */ });
watch.dispose();

village.dispose(); // leaves channel and releases its subscriptions
local.release();   // drops local channel when entity is removed
```

`intercept(handler)` runs before commit (supporting `ctx.cancel()` and `ctx.replace(...)`), while `use(handler)` runs after commit. Both expose `kind`, `key`, `value`, `oldValue`, `channel`, `scope`, `isChange`, `isEvent`, `get`, `has`, `set`, `emit`, `cancel`, `replace`. Follow-up `ctx.set` / `ctx.emit` calls run after the current operation commits. Low-level `board.get/set/has/snapshot/emit/onChange/onSignal/off` accept `@local/<name>` and `@shared/<name>` scopes directly.

## `planning`

Plugins normally use the SDK facades over `host.api.planning`:

```ts
new Planner(actor, options?): Planner
new UtilityAI({ actor, goals, stats?, considerations?, feedback?, snapshot?, store?, random?, debug?, planner? }): UtilityAI
registerCapability(id, { defaults, describe, tick }): void
unregisterCapability(id): boolean
generatePlan({ name, steps }, initialResources, view): GeneratedPlan
planner.generatePlan({ name, steps }, initialResources, view): GeneratedPlan
planner.submitPlan(generatedPlan, { snapshot, ...options }): PlanHandle
utility.generatePlan({ name, steps }, initialResources, view): GeneratedPlan
utility.submitPlan(generatedPlan, { snapshot, ...options }): PlanHandle
ctx.runGenerated(generatedPlan, { snapshot, ...options }): PlanHandle
ctx.run(steps, { timeoutMs?, retry?, inventory?, craft?, log? }): PlanHandle
```

`PlanHandle` exposes `planStatus`, `reason`, `stepIndex`, `cancel(reason?)`, and `release()` (call `release()` once finished, or let plugin unload clean up). C# owns plan cursors, selection, cooldowns, utility math, behaviour instances, and native action settlement with zero JS polling loops. See [Planning & Utility AI](/npc/planning) for full semantics.

## `signals`

```ts
import { all, signals, stable } from "@valheimjs/sdk";

const s = signals({ intervalMs: 250 });

s.observe("night", () => game().timeOfDay() === "night");
s.observe("threat", () => ctx.state.nearest?.distance < 12);
s.observe("danger", stable(all(() => s.is("night"), () => s.is("threat")), 2, 4));

s.on("danger:Enter", () => ctx.state.guard = true);  // rising edge (false -> true)
s.on("danger",       () => ctx.state.ticks = 1);     // subsequent true samples
s.on("danger:Exit",  () => ctx.state.guard = false); // falling edge (true -> false)
s.once("danger:Enter", () => log("first alert"));

s.is("danger");        // last sampled value without re-evaluating
s.changed("danger");   // changed on last sample
s.snapshot();          // { night, threat, danger }
s.remove("danger"); s.reset("danger"); s.clear(); s.dispose();
```

Combinators in `predicates`: `all(...p)`, `any(...p)`, `not(p)`, `never(p)`, `stable(p, rise?, fall?)`, `delay(p, samples)`, `cooldown(p, samples)`, `once(p)`.

- **Sampled, not event-driven:** Pulses shorter than `intervalMs` are missed (use hooks for discrete events). No catch-up burst after stalls.
- **Error isolation:** Failing predicates keep their previous value and log once; failing handlers log without stopping other handlers or disabling the plugin.
- **Plugin-scoped:** Cleaned up on `dispose()` or plugin unload. Handler promises are not awaited.
