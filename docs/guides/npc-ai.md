---
title: NPCs and AI
description: Scripted NPCs, the perception store, intents, durable memory and YAML behaviour trees.
---

# NPCs and AI

The host owns movement, navigation and ZDO writes. Native bodies are instantiated by
`ZNetScene` only inside Valheim's active scene area around the server's reference position
(a connected player), so an NPC outside that area keeps its ZDO and intent but has no body until
a player comes near. The authority re-syncs the reference before every scene create/destroy pass
and replays the stored intent when the body is re-instantiated.

The pieces fit together in one loop:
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

The host exposes facts and verbs: native hearing (`noise`, `audible`, `onHeard`), damage
(`onDamaged`), affordances (`npc.affordances`, `interact`) and the action primitives
(`moveTo`/`wait`/`face`/`pick`/`stop`). It never decides what those mean. Guard, villager,
animal and worker behaviours are plugin policy built from the same primitives.

## 1. Register and spawn

`npcBase()` returns the native base class. Call it while a plugin context is active, which means
inside `setup`, not at module scope:

```ts
import { authorityHandler, definePlugin, log, npc, npcBase, players } from "../../../sdk/index";

function makeWanderer() {
    const Base = npcBase();
    return class Wanderer extends Base {
        onTick() { this.idle(); }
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
    onServerTick: authorityHandler((ctx) => {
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

`kind` is the plugin-facing name (`^[a-z0-9_-]{1,32}$`). Kind names are global: a second plugin
registering the same kind fails loudly instead of silently replacing the first. The prefab is
cloned once as `vjs_npc_<kind>`; `faction` sets the clone's `Character.Faction` (`"Players"` makes
a companion fight the same enemies players do). `tickMs` is clamped to 100..5000 and defaults to
500. `items` is a list of native item prefab names placed in the body inventory once, on first
spawn (for example `items: ["Club", "Raspberry"]`); the first weapon found is equipped.

Auto-combat is opt-in (`autoEngage: true`): when damaged by a non-player (or by a player while
tamed) the body fights back until the threat is gone. Without it the script always owns the
intent, and a damaged NPC keeps doing what the script asked. While an engaged body is fighting,
its intent reports `status: "paused"`, `reason: "combat"`; `view.combat` carries
`{ engaged, threatId }`. Issuing any intent (including `idle`/`stop`) cancels auto-combat.

Door navigation is on by default (`autoOpenDoors: true`): while moving, the body opens a closed
door directly ahead within 3 m, including keyed doors it carries the key for. Plugins can disable
it per kind and open doors explicitly through `affordances`/`interact`.

## 2. What an NPC perceives

Each NPC owns a store, refreshed on demand (100 ms cache) when a hook or query reads it, so an
NPC with no script readers pays no scan cost. Entries are not just a snapshot: they stay after
the entity leaves range so the NPC can remember a lost target, a home, a chest or a player it
met before.

```ts
interface NpcSensed {
    id: string; name: string; kind: string; prefab: string | null; faction: string;
    pos: { x: number; y: number; z: number };   // last known world position
    rel: { x: number; y: number; z: number };   // relative to the NPC
    distance: number; bearing: number;          // bearing is signed from the NPC facing
    visible: boolean; inRange: boolean; ready: boolean; enemy: boolean;
    /** Native noise radius emitted by a character; 0 for objects. */
    noise: number;
    /** Native hearing rule: within the NPC hear range and within the target's noise radius. */
    audible: boolean;
    isPlayer: boolean; isNpc: boolean; isTamed: boolean; isDead: boolean;
    level: number; isObject: boolean;
    health: number; maxHealth: number;
    firstSeen: number; lastSeen: number;        // seconds since first/last contact (in range)
    seenCount: number;
    /** Object capabilities; populated for world objects. */
    tags?: string[]; verbs?: string[]; requires?: string[]; inputs?: string[];
    gives?: string[]; state?: string | null; usable?: boolean;
}
```

`ready` means harvestable for pickables, alive for characters and `true` for other objects.
`audible` uses Valheim's own hearing rule: distance within the NPC's hear range (interior capped
at 12 m) and closer than the target's current noise radius. Characters make noise natively when
they attack, jump or land; `noise` is that radius. `perception.hearing` sets the hear range
(`0` uses `radius`). `npc.sensed(this, { audible: true })` filters to what the NPC can hear
without seeing.

`NpcView` is the self + store view your hooks receive:

```ts
interface NpcView {
    id: string; kind: string; x: number; y: number; z: number;
    health: number; maxHealth: number; isAlive: boolean;
    faction: string; isTamed: boolean; level: number;
    home: { x: number; y: number; z: number };
    swimming: boolean;
    combat: { engaged: boolean; threatId: string | null };
    self: NpcStats | null;       // live body stats; null while the body is culled
    action: NpcAction | null;    // current native action
    environment: { day: number; isDay: boolean; biome: string; weather: string | null } | null;
    nearby: NpcSensed[];      // current characters
    remembered: NpcSensed[];  // lost contacts, last-known positions
    objects: NpcSensed[];     // pickables, containers, doors, beds, stations, items...
}
```

`NpcStats` and `NpcAction` mirror the native body:

```ts
interface NpcStats {
    health: number; maxHealth: number; healthRatio: number;
    stamina: number; maxStamina: number; staminaRatio: number;
    eitr: number; maxEitr: number; eitrRatio: number;
    food: FoodSlot[];
    statusEffects: StatusEffect[];
    hungry: boolean;             // no active food slot
}

interface NpcAction {
    seq: number;                 // monotonic; increments on every issued intent
    kind: "idle" | "stop" | "moveTo" | "wait" | "lookAt" | "face" | "pick" | string;
    status: "idle" | "running" | "paused" | "arrived" | "failed" | "cancelled";
    reason: string | null;
    target: { x: number; y: number; z: number } | null;
    targetId: string | null;
    progress: number | null;     // 0..1 for a running moveTo, 1 on arrival
}
```

Tune the scan per kind:

```ts
npc.register(makeWanderer(), {
    kind: "wanderer",
    body: "Dverger",
    tickMs: 500,
    perception: {
        radius: 24,          // character scan radius
        max: 12,             // entries in view.nearby
        viewRange: 24,       // sight range
        viewAngle: 90,       // half-angle; 90 = front hemisphere
        lineOfSight: true,   // raycast against terrain/pieces
        includePlayers: true,
        includeCreatures: true,
        includeTamed: true,
        includeNpcs: true,
        includeDead: false,
        objectRadius: 12,    // enables the world-object scan
        objectMax: 8
    }
});
```

`enemy` uses the game's faction matrix (`BaseAI.IsEnemy`), including tamed and group overrides.
World objects are the same record shape with `isObject: true` and `kind` set to `pickable`,
`tree`, `rock`, `container`, `fireplace`, `door`, `bed`, `smelter`, `station`, `cooking`, `item`
or `portal`.
Item and pickable entries carry `item`: normalized type, quality, stack, durability, weight,
armor, tool tier, damage channels, food values and equip slot. Containers carry a cheap
`container` summary (slots, free space, category counts/amounts, best food, scan age), while full
contents remain an explicit `world().container(id).items` query. Characters carry `equipment` for
their currently equipped hand/armor slots, not their backpack contents.
`ready` is the harvestable flag for pickables (read from the ZDO even while culled), alive for
characters, and `true` for other objects.

## 3. Query the store

Do not scan `view.nearby` manually when a filter is enough:

```ts
npc.sensed(this, { radius: 12, dir: { x: 0, z: 1 }, angle: 45, kinds: ["player"] });
npc.sensed(this, { enemy: true, visible: true });
npc.sensed(this, { kinds: ["container"] });                  // world objects when objectRadius > 0
npc.sensed(this, { remembered: true, max: 64 });             // includes lost contacts
```

`dir` defaults to the NPC facing and `angle` is a half-angle. `kinds` accepts `player`, `npc`,
`creature`, `tamed`, `enemy`, `dead`, or an exact kind/prefab/object class. Results are sorted by
distance and capped by `max` (default 32).

Recognition data lives in the entry (`firstSeen`, `lastSeen`, `seenCount`). Facts that are not
derived from the game, such as ownership or interaction history, belong in memory (next section),
not in the transient store.

## 4. Drive the NPC

Native actions are asynchronous. `moveTo`, `wait`, `lookAt`, `face` and `pick` return an
`ActionResult` (`{ ok, reason, count? }`) and report progress through `view.action`.
`attack(targetId, secondary?)` and `jump()` are immediate server actions: they return
`ActionResult` and do not replace the current action. Attack requires a live character in weapon
range (`out-of-range` otherwise).

```ts
interface ActionResult {
    ok: boolean;                 // true only when the whole request was applied
    reason: string | null;       // "partial" when count is smaller than requested
    count?: number;              // items added/removed
}
```

```ts
onSpawn() {
    const result = this.moveTo(120, 8, -40, false);
    if (!result.ok) log(`move refused: ${result.reason}`);
}
onTick(view: NpcView) {
    if (view.action?.status === "arrived") this.idle();
}
onAction(view: NpcView, action: NpcAction) {
    if (action.status === "failed" || action.status === "cancelled") {
        log(`#${action.seq} ${action.kind} ${action.status}: ${action.reason}`);
    }
}
```

`onAction` fires exactly once per settled action and is edge-driven, so two actions that both
arrive are both reported. Issuing a new intent cancels the in-flight one first: its
`onAction` reports `cancelled` with reason `superseded`. A body cull pauses the action
(`reason: "body-pending"` before the first body, `"body-lost"` after one was attached) and it
resumes when the body returns. `moveTo` fails with `nav-unreachable` when the navmesh has no
path and the target is far, `nav-incomplete` when the path ends short, `nav-timeout` after the
60-second intent deadline, and `nav-stuck` when the body cannot make progress.

`onHeard(entry)` fires once when a character becomes audible (native noise rule) and
`onDamaged(event)` fires from the native damage callback:

```ts
onDamaged(hit: NpcDamageEvent) {
    log(`hit by ${hit.attackerName} for ${hit.damage} (${hit.health}/${hit.maxHealth})`);
}
onHeard(entry: NpcSensed) {
    if (entry.isPlayer) this.face(entry.id);
}
```

`onSpawn` fires for instances created by this host (the authority's `npc.spawn`). Entities a
client discovers already existed, so the first hook there is `onRehydrate`.

### Body, inventory and world interaction

The same accessor backs NPC inventories and world containers; the provider decides which verbs
are legal. Bodies support item and equipment verbs; world containers support `add`/`remove` on the
server authority and report `not-supported` for equipment verbs and `null` for `equipment`.

```ts
const inventory = npc.inventory(this);       // owned body inventory
const chest = world().container(chestId);    // world container

inventory.has("CookedMeat");                 // query
inventory.count("Wood");
inventory.items;                             // snapshots with slot/prefab/type/food/...
inventory.equipmentSupported;                // false for containers
inventory.canConsume(item);                  // mirrors vanilla CanEat

inventory.use(item);                         // food/mead → consume; gear → equip
inventory.equip(item);
inventory.unequip(item);
inventory.drop(item, 1);

npc.stats(this);                             // live NpcStats
npc.pick(this, berryId);                     // native pick + auto-pickup
```

`add`/`remove` add or remove as much as fits and report `{ ok: false, reason: "partial",
count }` when the request could not be fully applied; `ok` means the whole request succeeded.
Equipment is restored by item identity, so a saved body re-equips after a cull even if its slot
changed. Stats simulate on the world authority; clients read the last persisted ZDO snapshot.

The same accessor reports `available`, `kind`, `writable`, `weight`, `capacity`, `freeSlots`,
`items`, `equipment`, and `has/count/add/remove/use/consume/equip/unequip/drop`. Container
writes are reserved until ownership/access is defined; the capability flags tell a script what
the provider supports.

### Interactions and affordances

Perceive first, then ask what the target supports:

```ts
const chest = npc.sensed(this, { kinds: ["container"] })[0];
npc.affordances(this, chest.id);
// { kind: "container", verbs: ["store","take"], supported: true, inRange: true, ... }
this.interact(chest.id, { verb: "store", prefab: "Wood", count: 10 });
this.interact(chest.id, { verb: "take", name: "$item_cookedmeat", count: 1 });
```

Supported verbs: `pick` (pickables), `store`/`take` (containers, direct item transfer),
`addOre`/`addFuel` (smelters) and `addFuel` (fireplaces), `cook` (cooking stations via the native
adapter), and `use`/`open`/`close`/`toggle` for native interactables such as doors, beehives, item
stands, armor stands, chairs and vagons. `hoverName`/`hoverText` are included for UI parity.

Player/UI-only components are refused with `player-only` rather than opening a GUI: beds,
crafting stations, portals and traders. `Bed.Interact`, `CraftingStation.Interact`,
`Container.Interact` and `TeleportWorld.Interact` assume `Player.m_localPlayer`, `InventoryGui` or
`TextInput`, so a plain NPC body must not call them. Cooking stations and fireplaces have native
adapters and do not use the player UI path.
Interactions run server-side, require 3.5 m range and claim ZDO ownership first. Failures carry a
reason: `out-of-range`, `not-loaded`, `no-access`, `rejected`, `no-item`, `no-room`,
`verb-required`.

### Crafting (standard recipes)

Standard `Recipe` crafting only: weapons, tools, armor and station food. CookingStation
conversions, smelting and building are separate systems with their own station logistics.

Native checks: recipe exists and is enabled, station type and level, ingredients. Output goes
into the NPC inventory; if it does not fit it is dropped at the NPC's feet, exactly like vanilla.
The call reports success only when the full output count was added or spawned.

```ts
npc.defineRecipe("club", {
    recipe: "Club",
    conditions: [
        { condition: "notSwimming" },
        { condition: "atHome", radius: 8 },
        { condition: "missingItem", item: "Club" }
    ]
});

const check = npc.canCraft(this, "club");
// {
//   ok: false,
//   missing: {
//     ingredients: [{ item: "$item_wood", amount: 4 }],
//     station: { prefab: "forge", requiredLevel: 2 }
//   },
//   blockedBy: [
//     { code: "missing-ingredient", item: "$item_wood", need: 6, have: 2 },
//     { code: "station-level", prefab: "forge", requiredLevel: 2, haveLevel: 1 },
//     { code: "swimming" }
//   ]
// }
const result = npc.craft(this, "club");   // { ok: true, count: 1 }
```

`npc.recipe(name)` describes a native recipe, and `npc.recipesFor(outputPrefab)` finds recipes
that produce a given prefab. Each `CraftRecipe` contains the native recipe `name`, output prefab and
amount, ingredient prefabs and amounts, optional station prefab and level, `supported`, and static
`blockedBy` reasons. This is recipe metadata rather than a test of one NPC's present situation;
use `npc.canCraft` for the actor's current inventory, station and plugin conditions.
The NPC crafter rejects malformed recipes with a missing requirement array, a null requirement,
a nonpositive output amount, or a nonpositive amount for an ingredient with an item assigned.
Missing item data or shared item data also makes the recipe invalid.
These are reported as `invalid-recipe` by both metadata and the craft check; empty requirement
arrays remain valid. Upgrade-only and single-ingredient recipes are not supported by this crafter.
Recipe ingredient metadata uses prefab names, whereas the craft check reports missing ingredients
by their shared item names (such as `$item_wood`). Inventory snapshots used by the life-demo
planner are keyed by prefab and do not model shared-name aliases or world-level restrictions;
use the craft check to confirm that projected resources can actually be consumed.

The station check requires a matching station name in use distance with access, the required
level, roof and shelter coverage, and fire when the station requires them. A station in range
that lacks access, shelter or fire produces `station-unusable`. The search uses a bounded nearby
physics query, so a missing result is not a global search for stations.

`missing` is the planner's shopping list: ingredient shortfalls and the station requirement.
`blockedBy` is the diagnosis. Conditions can contribute to both. The planner sources, walks to a
station, leaves the water or abandons; the crafting system never chooses for it.

Native blockers: `recipe-missing`, `recipe-disabled`, `invalid-recipe`, `unsupported`, `upgrade-only`,
`station-missing`, `station-unusable`, `station-level`, `missing-ingredient`, `body-lost`, `no-inventory`.
Conditions add their own `blockedBy` entries (and optionally `missing` shortfalls).
Built-ins: `notSwimming`, `atHome`, `hasItem`, `missingItem`; custom conditions are registered
with `npc.registerCondition(name, handler)` and must be pure.

`atHome` is a plugin-provided condition, not a Valheim recipe rule. Native station/ingredient
constraints stay authoritative. A plan step uses the same check:

```ts
ctx.run([{ craft: "club" }], { craft: recipe => npc.craft(this, recipe) });
```

### Core blackboard

`npc.boardGet`, `npc.boardSnapshot`, `npc.boardOnChange` and `npc.boardOff` expose the
core-owned per-NPC board (one reactive Blackboard channel per NPC). Core publishes `ready`,
`action`, `combat`, `self` and `hungry` when they change; plugin boards
(`board.local(...)`) remain separate. Subscribe from a plugin to mirror core state or
react without polling:

```ts
const off = npc.boardOnChange(this, "", (key, value) => {
    if (key === "action") log(`action changed: ${JSON.stringify(value)}`);
});
```

## 5. Memory: what the NPC owns and remembers

The store is host-side recognition data. Persistent plugin data goes in one JSON object per NPC:

```ts
const memory = npc.memory(this);
const player = npc.sensed(this, { players: true })[0];
if (player) memory.owner = player.id;             // ZDO id; resolve accounts separately
memory.interactions = {
    ...(memory.interactions as Record<string, number> ?? {}),
    [chestId]: Date.now()
};
npc.setMemory(this, memory);
```

`npc.memory` is stored in the NPC ZDO (`vjs.memory`, 16 KiB JSON limit), so it survives restarts and
relevance changes. Use it for ownership, interaction history, quest state and arbitrary facts.
Use `state(key)`/`setState(key, value)` for small string keys; use `npc.memory` for structured data.

### Orphan cleanup

Scripted NPC ZDOs carry `vjs.sim`, `vjs.plugin` and `vjs.kind`. After plugins load, and periodically
thereafter, the server removes VJS-marked ZDOs whose plugin/kind is no longer registered. That
prevents old demo or removed-plugin NPCs from producing client “missing prefab” spam and staying
in the save forever. Pre-marker `vjs_npc_wanderer` objects are handled by a legacy hash fallback;
a prefab hash alone cannot be decoded into a `vjs_*` name.

## 6. Signals observe the same store

Signals sample on the host pump. Because perception is cached on the NPC tick, predicates can
query it cheaply:

```ts
import { signals } from "../../../sdk/index";

const observer = signals({ intervalMs: 250 });
observer.observe("hunter-threat", () =>
    npc.handles("hunter").some((entity) =>
        npc.sensed(entity, { enemy: true, visible: true, radius: 24 }).length > 0));
observer.on("hunter-threat:Enter", () => log("a hunter sees an enemy"));
```

For one NPC, keep the entity in plugin state and use `npc.sensed(entity, ...)`. Signals are
plugin-wide; if you need per-entity edges, include the entity id in the condition name or maintain
a dictionary in `ctx.state`.

## 7. Behaviour trees bridge into the NPC

`ai` compiles YAML once and runs one instance per entity. When `instantiate` receives a `this`
with a string `id` (a `ValheimBaseNPC`), the NPC's perception is injected as
`ctx.state.senses` before every tick. YAML can reference it (`@[senses.nearby.0.id]`); JS
callbacks can read it directly.

A tree:

```yaml
id: hunter
state:
  chasing: false
root:
  type: selector
  children:
    - condition: threat
      true:
        action: chase
    - action: wander
```

The matching JS actions live in the plugin. `chase` is responsible for its own long-running
intent: issue `moveTo`, return `running` while it is active, and return success only once the
NPC has arrived.

### Queries and iteration

`findObject` and `findObjects` are native actions when the instance has an NPC handle. They query
the same perception store as `npc.sensed`, so no JS filter loop is needed:

```yaml
id: collect-wood
state:
  loot: []
root:
  type: sequence
  children:
    - action: findObjects
      args:
        kind: item
        query:
          where:
            tags: { anyOf: [wood, sapling] }
            distance: { lte: 6 }
          orderBy: distance
          take: 16
      out: "@[loot]"
    - type: forEach
      args:
        items: "@[loot]"
        item: entry
        index: position
      children:
        - action: take
          args: { target: "@[entry.id]" }
```

`forEach` binds `args.item` (default `item`) and `args.index` (default `index`) in instance state
for the child, restores the previous values when it finishes, and propagates failure. The child
can be any node, including a sequence. `findObject(kind, query)` is the same query with `take: 1`
and returns one record.

Queries use the fields exposed on `NpcSensed`: `kind`, `prefab`, `name`, `tags`, `verbs`,
`requires`, `ready`, `usable`, `visible`, `inRange`, `enemy`, `isPlayer`, `isNpc`, `isTamed`,
`isDead`, `isObject`, `food`, `distance`. `tags`/`verbs`/`requires` accept an array (any) or
`{ anyOf }`/`{ allOf }`. `usable` means the NPC’s current equipment satisfies `requires`.
Nested groups are `{ and: [...] }`, `{ or: [...] }` and `{ not: {...} }`; fields next to a
group are ANDed with it.

When the instance has an NPC handle, `moveTo`, `wait`, `lookAt` and `face` are also native
actions. The host issues the intent once and returns `running` until `NpcActionState` settles it,
so YAML does not need `moveIssued`/`waitIssued` state.

## 8. Planning is plugin policy

### Generate a plan from capabilities

Register capabilities once during plugin setup. A capability pairs a description of what one
execution needs and produces with the action handler that carries it out. A planner can insert
registered capabilities before the steps a caller requests. Both scripted plugins and a model
can submit the same JSON-safe request; the model does not execute arbitrary code.

```ts
import {
    Planner, registerCapability, type ActionContext, type ActionOutcome, type NpcView
} from "@valheimjs/sdk";

// Supplied by your plugin: these handlers must perform their work and report an outcome.
declare function collectWood(ctx: ActionContext): ActionOutcome;
declare function makeProduct(ctx: ActionContext): ActionOutcome;
// Return fresh counts for this actor from its actual inventory and known conditions.
declare function resources(view: NpcView): Record<string, number>;

registerCapability("collect-wood", {
    defaults: {},
    describe: () => ({ provides: { Wood: 1 }, cost: 1 }),
    tick: ctx => collectWood(ctx)
});
registerCapability("make-product", {
    defaults: {},
    describe: () => ({ requires: { Tool: 1 }, consumes: { Wood: 2 }, provides: { Product: 1 } }),
    tick: ctx => makeProduct(ctx)
});

// Inside an NPC, with its current view and actual inventory snapshot:
const planner = new Planner(this);
const generated = planner.generatePlan({
    name: "Make a product",
    steps: [{ name: "Make the product", action: "make-product" }]
}, resources(view), view);

if (generated.status === "ready") {
    const execution = planner.submitPlan(generated, { snapshot: resources });
    // Continue to call planner.tick(view) from onTick. Inspect execution.planStatus,
    // execution.reason and execution.stepIndex, and release it when no longer needed.
} else {
    // generated.reason describes the blocker or search limit.
}
```

This is an illustrative capability pair: your handlers must actually obtain the declared output
and make the product. `requires` describes what must still be available after the action;
`consumes` describes what the action uses up; `provides` describes the output. Use nonnegative
quantities and stable keys consistently. If an item appears in both `requires` and `consumes`, the
amounts are added: the required amount must remain after consumption. A description's optional
`cost` lets the planner compare providers; `available: false` excludes a capability for the current
view. Use `maxUses` to limit how many times a finite provider can appear in one generated plan;
without it, a provider may be repeated. `defaults` are JSON-safe parameters for an inferred
provider; requested steps may supply their own `params` to the description and executor. An
inferred provider uses its registered defaults, so describe and execute those defaults consistently.

The caller supplies the initial resource snapshot and the current NPC view. Generation does not
mutate the world. `steps` preserves the requested steps and marks inserted ones with `inferred`;
each step also has a `requestIndex`. `projected` and `cost` describe the result implied by the
declarations, not guaranteed inventory changes. Search is bounded and can return `blocked` or
`limit`; `searchLimited` indicates that a search hit its bound, including when a usable plan was
found but may not be the least expensive. World state can change during execution, so capability
handlers must check actual availability and report failure when they cannot deliver their declared
effects. The required `snapshot(view)` option on `submitPlan` returns current resource counts. The
host uses it to recheck availability and requirements before each step. When the state has changed
or an inferred provider fails, it can regenerate the unfinished portion of the request, excluding
failed inferred providers; recovery is bounded to three replanning attempts. A plan that cannot be
recovered ends in failure, and `PlanHandle.reason` reports the execution failure.

`UtilityAI` exposes the same `generatePlan` and `submitPlan` methods. A submitted plan runs in its
owning scheduler; ordinary activity selection and urgent interruption remain scheduler decisions.
Capabilities are scoped to the plugin; `unregisterCapability(id)` removes a registration. Utility
goals don't automatically generate plans: a plugin must generate one explicitly. Inside a goal's
`enter(ctx)` callback, `ctx.runGenerated(generated, { snapshot: resources })` attaches a ready
generated plan to that goal. A blocked or limited result must be handled before calling it. When
the goal has no `tick` callback or behaviour tree, it settles when the generated plan finishes;
goals with their own tick or tree retain control of their lifecycle.

Utility feedback is emitted once for each submitted plan that becomes active, on success,
failure, cancellation, preemption, reset or disposal. An active cancellation has outcome status
`preempted`, `planStatus` of `cancelled`, and the handle's cancellation reason in `planReason`.
Feedback runs during reset or disposal; reset then clears `lastOutcome`. A queued submission has
no activity entry or snapshot until its first scheduler tick. If it is cancelled, released,
replaced, reset or disposed before activation, its handle is cancelled without utility feedback.
After cancelling an active handle, call `tick` to settle it, unless reset or disposal settles it first.

The repository's `life-demo` includes a small end-to-end example. Set `planWood` to a positive
whole number in `ValheimJS/config/life-demo/config.ini` before the plugin starts to request that
amount of wood (maximum 100; default 0 leaves the demo off). Each villager submits the plan once
when its utility scheduler is idle. If generation is blocked, it logs the reason and retries after
30 seconds when the scheduler is idle.
The example
can pick up visible wood and stone, find a supported stone axe recipe, craft the axe and gather
wood; it checks the NPC's actual inventory during execution. Its availability depends on the
nearby world, equipment and native crafting rules. Harvest drops have random chance and quantity;
the projected wood is a goal, not a guaranteed yield. Inspect `wood-capabilities.ts` for the
registered descriptions and handlers and the server log for the generated steps or a blocker.

`Planner` is a thin JS facade over the native planner. The C# `PlannerHost` owns goal metadata,
selection, cooldowns, hysteresis, active-plan state, preemption and callback ordering. The plugin
owns goal definitions, callbacks and interpretation; there is no JS selection loop.

`ctx.run` starts a host-owned plan: a linear, cancellable list of steps. C# owns the cursor,
timeouts, retries and native action settlement; `ctx.run` returns a `PlanHandle` with read-only
`planStatus`/`reason`/`stepIndex` accessors. `PlanHandle.cancel(reason?)` is the plugin mutator.

```ts
import { Planner, registerAction, type Goal } from "../../../sdk/index";

const planner = new Planner(this, { log: message => log(message) }); // inside the NPC class
planner.setGoals([
    {
        id: "store",
        score: view => view.self?.hungry ? 30 : 0,
        enter(ctx) {
            const chest = ctx.view.objects.find(entry => entry.kind === "container");
            if (!chest) return;
            ctx.run([
                { moveTo: chest.pos, run: true },
                { interact: { target: chest.id, verb: "store", prefab: "Wood", count: 10 } },
                { call: () => log("stored") }
            ], { timeoutMs: 30_000 });
        },
        tick(ctx) {
            if (ctx.planStatus === "failure") return "failure";
            return ctx.planStatus === "success" ? "success" : "running";
        }
    }
]);
// in onTick: planner.tick(view);
```

Native steps: `moveTo`, `wait`, `lookAt`, `face`, `pick`, `stop`, `idle`, `interact`, `attack`,
`jump`, `harvest`, `take`, `store`, `withdraw`, `cook`, `use`, `crouch`, `follow`. `interact` and
`harvest` approach their target by default; pass `approach: false` or
`approach: { distance, run }` to tune that. `follow` tracks a sensed target. `harvest` is one-shot
native execution; repeat it from a goal or behaviour tree, not an internal plan loop.
Script-dispatched steps are `until`, `call`, and inventory/crafting steps `equip`, `unequip`,
`consume`, `drop`, `craft`.
Each accepts `timeoutMs` and `retry` at the step level. Inventory steps use the accessor passed to
the plan:

```ts
ctx.run([
    { consume: { name: "Raspberry" } },
    { equip: { prefab: "Club" } }
], { inventory: npc.inventory(this), timeoutMs: 10_000 });
```

Native steps resolve directly through the host. The plug-in action registry now contains only
non-native steps (`inventory`, `craft` and flow helpers) plus actions your plugin registers. New
actions register the same way and are used as named steps:

```ts
registerAction<{ text: string }>("say", {
    tick(context, config) {
        log(`${context.view.id}: ${config.text}`);
        return "success";
    }
});

ctx.run([{ action: "say", config: { text: "hello" } }]);
```

The native host owns timeouts, retries, native action settlement by `seq`, pause grace,
cancellation, goal cooldowns and preemption. It never chooses reactions or domain priorities.

The same primitives support every policy without core changes:

- **Villager**: investigate the noise, open the door, return home.
- **Guard**: investigate, then raise an alarm.
- **Animal**: flee instead.
- **Worker**: ignore it while `work` scores higher.

`onHeard` and `onDamaged` are the edges; `affordances`/`interact` are the verbs; the choice
between fleeing, investigating and ignoring belongs to the plugin.

### Optional utility policy

`UtilityAI` is an optional layer over the same `Planner`. It does not replace goals, actions,
signals or behaviour trees, and the selectable capability remains an ordinary `Goal`:

| Existing piece | What UtilityAI uses |
|---|---|
| Planner goals | The activity catalogue; `id`, `eligible`, `cooldownMs`, `hysteresis`, `tick` |
| `Goal.score` | Fallback score when no description is present |
| `Goal.describe` | Optional contextual facts for selection |
| `Goal.eligible` | The existing availability conditions |
| `ctx.run(steps)` / actions | Existing execution for native and JS steps |
| A goal's `behaviour` block | Native YAML tree instantiated and ticked by the host |
| Goal settlement + `utility.record` | Before/after state plus events that happened during the run |
| Shared feedback rules | Plugin-defined, reusable stat adjustments |
| `npc.memory` / `npc.setMemory` | Durable store supplied by the plugin |

A goal optionally describes contextual facts before selection. It does not declare utility math
or stat deltas:

```ts
import { UtilityAI, type Goal } from "../../../sdk/index";

const gatherWood: Goal = {
    id: "gather-wood",
    score: () => 0, // ignore: UtilityAI uses describe instead
    eligible: view => view.objects.some(entry => entry.kind === "tree"),
    describe: ({ view }) => {
        const tree = view.objects.find(entry => entry.kind === "tree");
        return {
            factors: {
                distance: tree ? Math.hypot(tree.pos.x - view.x, tree.pos.z - view.z) / 30 : 0,
                effort: 0.5,
                outdoors: 1
            }
        };
    },
    enter(ctx) {
        const tree = ctx.view.objects.find(entry => entry.kind === "tree");
        if (!tree) return;
        ctx.run([{ moveTo: tree.pos }, { interact: { target: tree.id, verb: "harvest" } }]);
    },
    tick(ctx) {
        return ctx.planStatus === "success" ? "success"
            : ctx.planStatus === "failure" ? "failure"
            : "running";
    }
};
```

When `describe` is present, UtilityAI uses `description.base` plus the shared considerations and
does **not** call `score`. If a goal wants to retain its old urgency, it returns it as `base`.
Without `describe`, `score(view)` keeps its existing meaning.

`describe` can also declare `satisfies`, the effects the activity claims to deliver. UtilityAI
captures the selected goal's description at entry as `expected` in the settlement outcome, so a
discarded candidate evaluation can never become the committed expectation. Describing the effect
does not accomplish it: the runtime or activity still has to apply it. Feedback rules receive
both `expected` and `observed`, so they can compare what was promised with what was delivered.

Selection considerations are shared across activities. `cook` is another ordinary goal whose
description contributes facts to the same considerations.

```ts
const inventory = npc.inventory(this);

const utility = new UtilityAI({
    actor: this,
    goals: [gatherWood, cook],
    considerations: {
        social: ({ factors, stats }) => (factors.social ?? 0) * stats.Social * 10,
        distance: ({ factors, stats }) => -(factors.distance ?? 0) * (1 - stats.Explorer) * 10,
        effort: ({ factors, stats }) => -(factors.effort ?? 0) * (1 - stats.Patience) * 10
    },
    snapshot: () => ({ food: inventory.count("Raspberry") }),
    feedback: [
        {
            id: "wilderness-danger",
            adjust: context => {
                const attackedAway = context.events.some(
                    event => event.name === "damaged" && (event.observed.awayFromHome ?? 0) >= 10
                );
                return attackedAway ? { Explorer: -0.02 } : {};
            }
        },
        {
            id: "hunted-food",
            adjust: context =>
                context.goal.id === "hunt" && (context.observed.foodDelta ?? 0) > 0
                    ? { Hunter: 0.02 }
                    : {}
        }
    ],
    store: {
        load: () => npc.memory(this).utility as Record<string, number> | undefined,
        save: stats => npc.setMemory(this, { ...npc.memory(this), utility: stats })
    },
    planner: { log: message => log(message) }
});

// in onTick
utility.tick(view);
```

Feed existing events into the recorder while the activity is running:

```ts
onDamaged(payload) {
    utility.record("damaged", payload, npc.perception(this) ?? undefined);
}
```

Each event stores a context snapshot from the moment it happened. The feedback rule above still
sees that the attack occurred away from home even if the NPC returned before the activity settled.

`observed` contains state deltas (`healthDelta`, `staminaDelta`, `foodDelta`, `distance`,
`duration`) plus the differences of the plugin `snapshot` counters. The event list contains the
event context and payloads. Feedback rules receive the goal, description, current stats, observed
state and events, so they can combine factors and use the activity's identity. There are no
built-in psychological mappings and success is not automatically rewarded.

Stats are normalized `0..1` preference values. Base keys are `Intellect`, `Social`, `Curiosity`,
`Ambition`, `Patience` and `Predictability`; `Hunter`, `Cook`, `Crafter` and `Explorer` are
starting affinity keys. Plugins may add their own. They are behavioral preferences, not
mechanical proficiency: raising `Crafter` does not change crafting speed or output. Each
settlement's total adjustment is clamped per stat by `maxStep` (default `0.02`) before it is
applied and persisted.

`Predictability` controls selection: `1` always takes the highest utility; `0` chooses uniformly
among eligible activities; intermediate values prefer the top-ranked candidates. The Planner still
owns preemption and cooldowns.

### Commitment and resource intents

A goal may declare `commitMs` to own the execution window before ordinary preemption. This is
intended for activities whose reward arrives late, such as travelling to a drop, finishing a
harvest, or killing prey. Mark a goal `urgent: true` when it must still preempt a commitment
(survival, food, withdrawal). Commitment changes when preemption is allowed; it does not change
eligibility or turn an action into a native ownership claim.

```ts
const collect: Goal = {
    id: "collect",
    commitMs: 8_000,
    urgent: false,
    // ...
};
```

Resource reservations are separate from ownership. `npc.reserve(handle, owner, ttlMs)` and
`npc.release(handle, owner)` keep competing scripted actors from selecting the same drop during a
short window. The bridge owns the registry so it survives JS reloads and can be shared across
plugins. A reservation must be revalidated before interaction and released with the original
failure reason:

```ts
// target-missing: the object is gone; try another resource
// not-loaded: the ZDO exists but has no interactable instance; wait, move closer, or invalidate
```

Never use a reservation to suppress the native item's availability rules or to replace native
ownership checks. Item pickup requests a native ownership transfer and returns `not-owner` until
that transfer completes. Direct pickable, container and cooking writes return `not-owner` for
objects owned by another peer; retry only if ownership later changes. These operations do not
request a separate handover protocol.

### Storage and cooking

Storage is a supply relationship, not a score shortcut. Deposit goals are low priority; withdrawal
goals are demand-driven. A withdrawal should read the actual container inventory and distinguish
raw food from cooked food, because cooking needs raw food while eating can use either. Container
access failures are not resource failures: skip that container and revalidate another.

`CookingStation` is a native player-only interactable. Plugins should use the bridge adapter
(`src/AI/Extensions/CookingStation.cs`) rather than calling its `Interact` callback directly.
The adapter adds raw food, watches the station, takes finished items and publishes the per-NPC
`cook` board event. JS should wait for that event; it should not poll station slots.

A cooking station has no fuel of its own on the vanilla prefab. It requires a nearby burning fire.
The `Fireplace` adapter exposes `addFuel`, `inputs: ["Wood"]` and `state` (`empty`, `burning`,
`full`); a plugin can refuel from the NPC inventory, or withdraw wood from storage first. The
life-demo does both: it prefers cooked food, treats only the station’s declared `inputs` as
cookable, and adds a `refuel` goal for an empty fire.

The NPC inventory UI is native, not a plugin panel. A humanoid NPC’s `Container` opens the vanilla
`InventoryGui` container grid; the client edits a mirror snapshot and the server applies it. JS
inventory access (`npc.inventory`, `world().container`) remains the script-facing surface. Do not build
a parallel inventory panel.

`utility.available(view)` lists goals that pass eligibility, cooldown and the score threshold.
Use the quantitative capability descriptions with `generatePlan` to expand a requested sequence
with prerequisites. For tree-backed activities,
attach a `behaviour` block to the goal instead of forwarding `ai.tick` yourself:

```ts
const activity: Goal = {
    id: "wander",
    score: () => 0,
    describe: () => ({ base: 5 }),
    behaviour: {
        tree: wanderTree,
        state: () => ({ home: this.home, target: null }),
        action: (name, ctx) => this.runActivityAction(name, ctx),
        condition: (name, ctx) => this.runActivityCondition(name, ctx)
    }
};
```

The host instantiates the tree when the goal starts, ticks plan -> behaviour -> optional goal
`tick`, and releases the instance on success, failure or preemption. Omit `Goal.tick` for a pure
behaviour goal.

## 9. Full plugin: a companion hunter

```ts
import {
    ai,
    authorityHandler,
    definePlugin,
    log,
    npc,
    npcBase,
    players,
    signals,
    type AiActionOutcome,
    type NpcAction,
    type NpcSensed,
    type NpcView
} from "../../../sdk/index";

const HUNTER_TREE = `
id: hunter
state:
  chasing: false
root:
  type: selector
  children:
    - condition: threat
      true:
        action: chase
    - action: wander
`;

function makeHunter(tree: string, tickSeconds: number) {
    const Base = npcBase();
    return class Hunter extends Base {
        private brain = "";

        onSpawn(_view: NpcView) { this.ensureBrain(tree, tickSeconds); }
        onRehydrate(_view: NpcView) { this.ensureBrain(tree, tickSeconds); }
        onSensed(entry: NpcSensed) {
            if (!entry.isPlayer) return;
            const memory = npc.memory(this);
            memory.lastPlayer = { id: entry.id, name: entry.name, at: Date.now() };
            npc.setMemory(this, memory);
        }
        onAction(_view: NpcView, action: NpcAction) {
            if (action.status === "failed") log(`hunter ${this.id}: ${action.reason}`);
        }
        onTick(_view: NpcView) {
            if (!this.brain) this.ensureBrain(tree, tickSeconds);
            const result = ai.tick(this.brain, tickSeconds);
            if (result.status === "failure") log(`hunter ${this.id}: tree failed`);
        }
        onDespawn() { ai.release(this.brain); this.brain = ""; }

        private ensureBrain(tree: string, tickSeconds: number) {
            if (this.brain) return;
            this.brain = ai.instantiate(tree, {
                this: this,
                condition: (name, ctx): boolean => {
                    if (name !== "threat") return false;
                    const senses = ctx.state.senses as NpcView | undefined;
                    return !!senses && senses.nearby.some((entry) => entry.enemy && entry.visible);
                },
                action: (name, ctx): AiActionOutcome => {
                    if (name === "wander") {
                        return npc.perception(this)?.intent?.kind === "idle"
                            ? "success"
                            : this.idle() ? "success" : "failure";
                    }
                    if (name !== "chase") return "success";

                    const senses = ctx.state.senses as NpcView | undefined;
                    const target = senses?.nearby.find((entry) => entry.enemy && entry.visible);
                    if (!target) { ctx.state.chasing = false; return "failure"; }

                    const intent = npc.perception(this)?.intent;
                    if (ctx.state.chasing) {
                        if (intent?.status === "running") return "running";
                        ctx.state.chasing = false;
                        return intent?.status === "arrived" ? "success" : "failure";
                    }

                    if (this.moveTo(target.pos.x, target.pos.y, target.pos.z, true)) {
                        ctx.state.chasing = true;
                        return "running";
                    }
                    return "failure";
                }
            });
        }
    };
}

export default definePlugin({
    version: "1.0.0",
    setup() {
        const tickMs = 500;
        const tree = ai.compile(HUNTER_TREE, { source: "hunter.yaml" });
        npc.register(makeHunter(tree, tickMs / 1000), {
            kind: "hunter",
            body: "human",
            tickMs,
            faction: "Players",
            perception: {
                radius: 24, max: 12, viewRange: 24, viewAngle: 90,
                lineOfSight: true, objectRadius: 12, objectMax: 8
            }
        });

        const observer = signals({ intervalMs: 250 });
        observer.observe("hunter-threat", () =>
            npc.handles("hunter").some((entity) =>
                npc.sensed(entity, { enemy: true, visible: true, radius: 24 }).length > 0));
        observer.on("hunter-threat:Enter", () => log("a hunter sees an enemy"));
    },
    onServerTick: authorityHandler((ctx) => {
        if (ctx.state.spawned || !npc.available()) return;
        const player = players().online()[0] ?? players().local();
        if (!player) return;

        const entity = npc.spawn("hunter", {
            position: { x: player.x + 3, y: player.y, z: player.z },
            name: "Hunter"
        });
        if (entity) {
            ctx.state.spawned = true;
            log(`spawned ${entity.id}`);
        }
    })
});
```

The tree and the NPC have separate lifetimes: the shared C# `BehaviourService` owns compiled
definitions and instances; the `ai` binding is a thin facade over it. `npc` owns movement, ZDO
persistence and the perception store. `ai.release` on despawn prevents an instance from leaking
after the entity is removed. Planner behaviour goals use the same service.

## Example: two villagers with different lives

`scripting/testing/life-demo` spawns **Bob** and **Astrid** from the same repertoire and lets
`UtilityAI` drive them with different profiles.

The optional `home=x,y,z` setting selects the initial spawn area for missing villagers. Changing
it does not move or replace existing villagers; their claimed homes, identities and inventories
remain theirs. Duplicate or unrecognized villagers are left in place rather than removed.

- **Definitions** (`definitions/`):
  - `activities.ts` builds one ordinary `Goal` per activity. Each goal supplies contextual
    factors such as social exposure, novelty, exploration, effort and distance, the `satisfies`
    effects it delivers on success, and a `behaviour` block naming its compiled tree. `wander`/`forage`/`explore` select points from
    the current position, not permanently from home; `return` only pulls home beyond a wider
    distance or under night/low-energy pressure.
  - `profiles.ts` holds Bob's and Astrid's initial stats and needs, the shared selection
    considerations, and the demo feedback rules.
  - `index.ts` creates the `UtilityAI` for a named villager.
  - `VillagerRuntime.satisfy()` applies those effects to the fast needs state when an activity
    succeeds. Rest uses hysteresis so recovering energy does not make it preempt itself.
- **Runtime** (`lib/villager.ts`) owns durable facts, needs, blackboard publication and activity
  bookkeeping. It contains no activity selection and no tree instance lifecycle; the C# planning
  host compiles, instantiates and ticks the YAML.
- **YAML behaviours** (`behaviours/*.yaml`) own *how* the activity runs. `wander`, `forage`,
  `return-home`, `rest`, `seek-home`, `inspect`, `socialize`, `flee` and `eat` compose the micro
  trees in `behaviours/micro/`.
- **Native goals**: `cook` uses the station board event; `refuel` adds wood to an empty fireplace.
  The food policy prefers cooked items, uses the station’s declared `inputs` for raw food, and
  withdraws stored wood before trying to cook with an empty fire.
- **Loader** (`lib/behaviours.ts`) reads the YAML text through `importText` and compiles each
  activity once in setup.

The activity names are also the tree keys. Bob's profile leans social and patient; Astrid's leans
curious and exploratory. Their needs and stats feed the same considerations, so the same scene can
produce different choices.

- Needs (`energy`, `social`, `curiosity`) drift every tick; behaviours satisfy or spend them.
- `seek-home` claims a visible empty `bed`/`door` as the persistent home.
- `forage` walks 10–18 m from home, looks around and lowers curiosity; `return-home` scores higher
  once the villager is far away, it is getting dark or energy is low.
- Recognition facts live in `npc.memory` (`home`, `shelter`, `visited`, `blocked`, `lastMet`) plus
  the persisted utility stats under `utility`, so a reload resumes the same preferences.
- `onDamaged` and `onHeard` feed `utility.record`, preserving the event context from the moment it
  happened. The demo feedback rules can then react to danger away from home.
- **Hot state** lives in a per-villager blackboard scope (`board.local('npc:<id>')`): `activity`,
  `needs`, `threat`, `home`, `sheltered` and transitions such as `activity:start`/`activity:complete`.
- **Shared coordination** uses `board.join('village:life-demo')`. Each villager joins on spawn,
  publishes `villager:online`/`threat:seen`, and translates another villager's threat signal into
  its own local `heard:threat` event. It does not copy the other villager's state.
- **Lifetime** is explicit: `BoardMembership.dispose()` drops shared subscriptions, and
  `local.release()` drops the per-villager channel on despawn.

```ts
const local = board.local(`npc:${view.id}`);
const village = board.join("village:life-demo");

local.onSignal("threat:seen", (_name, threat) => {
    village.emit("threat:seen", { sourceId: view.id, threat });
});
village.onSignal("threat:seen", (_name, data) => {
    if (data && typeof data === "object" && !("sourceId" in data && data.sourceId === view.id)) {
        local.emit("heard:threat", data);
    }
});
```

Tests: `task probe:planning` covers the native plan/planner/utility path; `task probe:life`
compiles the real YAML files and asserts their composed action sequences; `scripting/test/board.test.ts`
covers board scope/membership lifetime. The old JS engine tests for `Plan`, `Planner` and
`UtilityAI` are intentionally gone because those engines no longer own execution state.

## Authority, cadence and limits

- **Server only.** Spawning, actions, perception and memory writes are authority-side. Clients
  receive the replicated pose and can read `npc.perception`/`npc.handles` for presentation.
- **Cadence.** `tickMs` is clamped to 100..5000; the host pump is the floor. The AI tick interval
  is whatever your plugin passes to `ai.tick`; keep it aligned with `tickMs / 1000`.
- **Store retention.** Recognized entries survive 5 minutes out of range, then are pruned.
  `npc.memory` is durable until you change or clear it.
- **Limits.** 32 live NPCs per kind per plugin; 16 KiB memory JSON; perception filters cap results
  (`max`, default 32).
- **Combat.** Native auto-combat is opt-in per kind (`autoEngage`); there are no scripted attack
  verbs. Do not fake attacks by writing health or teleporting.
- **Interaction.** Inventory queries/mutations and `pick` exist; building, crafting, taming and
  social interaction verbs do not. Add a native action first, then expose it through
  `ValheimBaseNPC`.

## Debugging

```ts
npc.debug(true);    // lifecycle, new senses, settled intent reason/target
ai.debug(true);     // tree filename, nodes, actions, conditions, imports
log(JSON.stringify(npc.perception(this), null, 2));
log(npc.sensed(this, { remembered: true, max: 64 }));
log(ai.status(this.brain));
```

An `ai.debug(true)` trace looks like:

```text
[ai] tree forage.yaml
[ai] sequence
[ai]   action select-point
[ai]   done action select-point success
[ai]   use move
[ai]   action move-to
[ai]   done action move-to success
[ai]   done use move success
[ai]   use look-around
[ai]   action look-around
...
```

`npc.debug(true)` adds lines such as `intent moveTo failed reason=nav-unavailable target=12,-4 id=-`
and `sensed Dverger Rogue (creature) distance=8.2 enemy=true`. Both flags are per plugin and off by
default; `life-demo` reads `debug=true` from its config.

Use `task probe:ai` for the binding and perception-model contract, `task probe:behaviour` for the
YAML engine, and `task probe:life` for the composed behaviour library.
