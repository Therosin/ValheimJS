---
title: Actions & Crafting
description: Drive NPC movement and combat intents, read/mutate NPC and container inventories, invoke world affordances, craft recipes, and watch core blackboards.
---

# Actions & Crafting

## Driving the NPC

Intent verbs (`moveTo`, `wait`, `lookAt`, `face`, `pick`, `idle`, `stop`) are asynchronous: they return `ActionResult` (`{ ok, reason, count? }`) immediately and report lifecycle progress in `view.action` and `onAction`. `attack(targetId, secondary?)` and `jump()` are immediate server actions that do not displace the active intent (`attack` requires a live character in weapon range, returning `out-of-range` otherwise).

```ts
interface ActionResult {
    ok: boolean;           // true only when the full request was applied
    reason: string | null; // e.g. "partial" when count < requested
    count?: number;        // items added or removed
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

- `onAction` fires **exactly once** per settled action (edge-driven, so consecutive arrivals both trigger).
- Issuing a new intent cancels any in-flight intent first (`cancelled` with `reason: "superseded"`).
- Body culls pause the action (`reason: "body-pending"` before first spawn, `"body-lost"` after attachment) and resume automatically when a player re-enters range.
- `moveTo` failure reasons: `nav-unreachable` (no navmesh path and far target), `nav-incomplete` (partial path), `nav-timeout` (60-second intent deadline), `nav-stuck` (no progress).
- `onHeard(entry)` fires once when a character becomes audible under Valheim's noise rule; `onDamaged(event)` fires from the native damage callback.
- `onSpawn` fires when the authority creates the NPC via `npc.spawn`; clients discovering pre-existing NPCs enter via `onRehydrate`.

```ts
onDamaged(hit: NpcDamageEvent) {
    log(`hit by ${hit.attackerName} for ${hit.damage} (${hit.health}/${hit.maxHealth})`);
}

onHeard(entry: NpcSensed) {
    if (entry.isPlayer) this.face(entry.id);
}
```

## Body, inventory & world interaction

A single `Inventory` facade backs both NPC body inventories (`npc.inventory(this)`) and world containers (`world().container(id)` or `npc.container(zdoId)`). The underlying provider determines legal verbs:

- **NPC bodies:** Support queries, `add`/`remove`, food/mead `consume`/`use`, and `equip`/`unequip`/`drop`. Equipment restores by item identity across scene culls even if slot indices change.
- **World containers:** Support queries and `add`/`remove` on the server authority; equipment verbs return `not-supported` and `equipment` is `null`.

```ts
const inventory = npc.inventory(this);       // owned body inventory
const chest = world().container(chestId);    // world container

inventory.has("CookedMeat");
inventory.count("Wood");
inventory.items;                             // slot/prefab/type/food snapshots
inventory.equipmentSupported;                // false for containers
inventory.canConsume(item);                  // mirrors vanilla CanEat

inventory.use(item);                         // food/mead → consume; gear → equip
inventory.equip(item);
inventory.unequip(item);
inventory.drop(item, 1);

npc.stats(this);                             // live NpcStats (clients read persisted ZDO snapshot)
npc.pick(this, berryId);                     // native pick + auto-pickup
```

`add` and `remove` apply as much as fits and return `{ ok: false, reason: "partial", count }` if truncated. The facade also exposes `available`, `kind`, `writable`, `weight`, `capacity`, `freeSlots`, `items`, and `equipment`.

## Interactions and affordances

Perceive the object first, inspect what verbs it supports with `npc.affordances`, then call `this.interact(...)`:

```ts
const chest = npc.sensed(this, { kinds: ["container"] })[0];
npc.affordances(this, chest.id);
// { kind: "container", verbs: ["store", "take"], supported: true, inRange: true, ... }

this.interact(chest.id, { verb: "store", prefab: "Wood", count: 10 });
this.interact(chest.id, { verb: "take", name: "$item_cookedmeat", count: 1 });
```

- **Supported verbs:** `pick` (pickables), `store` / `take` (containers, direct item transfer), `addOre` / `addFuel` (smelters), `addFuel` (fireplaces), `cook` (cooking stations via native adapter), and `use` / `open` / `close` / `toggle` for doors, beehives, item stands, armor stands, chairs, and vagons. `hoverName` and `hoverText` are included for parity.
- **Player/UI-only refusals:** Beds, crafting stations, portals, and traders return `player-only` because their vanilla `Interact` methods depend on `Player.m_localPlayer`, `InventoryGui`, or `TextInput` (cooking stations and fireplaces use dedicated native adapters instead).
- **Server rules & failure reasons:** Interactions execute server-side within **3.5 m** and claim ZDO ownership first. Failure reasons: `out-of-range`, `not-loaded`, `no-access`, `rejected`, `no-item`, `no-room`, `verb-required`, `not-owner`.

## Crafting (standard recipes)

Standard `Recipe` crafting covers weapons, tools, armor, and station food (`CookingStation` conversions, smelting, and building are separate systems). Native checks verify that the recipe exists and is enabled, station type/level/shelter/fire requirements are met, and ingredients exist. Outputs enter the NPC's inventory (or drop at its feet if full, matching vanilla).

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

const result = npc.craft(this, "club"); // { ok: true, count: 1 }
```

- **Metadata inspection:** `npc.recipe(name)` and `npc.recipesFor(outputPrefab)` return static `CraftRecipe` metadata (prefab names, amounts, station requirements, `supported`, `blockedBy`). Use `npc.canCraft(this, id)` to evaluate a live NPC's inventory, nearby stations, and custom conditions.
- **Validation rules:** Recipes with missing/null requirement entries, non-positive output amounts, non-positive ingredient amounts, or missing item data fail with `invalid-recipe`. Upgrade-only and single-ingredient recipes are unsupported. Note that recipe metadata uses prefab names while `canCraft` reports shortfalls using shared item names (e.g. `$item_wood`) — verify against `canCraft` rather than assuming prefab-keyed inventory projections match aliases.
- **Station search:** Uses a bounded nearby physics query; a station in range missing access, roof/shelter, or fire reports `station-unusable`.
- **Native blocker codes:** `recipe-missing`, `recipe-disabled`, `invalid-recipe`, `unsupported`, `upgrade-only`, `station-missing`, `station-unusable`, `station-level`, `missing-ingredient`, `body-lost`, `no-inventory`.
- **Conditions:** Built-ins are `notSwimming`, `atHome`, `hasItem`, and `missingItem`; register pure custom conditions with `npc.registerCondition(name, handler)`.

A plan step executes the same craft check:

```ts
ctx.run([{ craft: "club" }], { craft: recipe => npc.craft(this, recipe) });
```

## Core blackboard

`npc.boardGet`, `npc.boardSnapshot`, `npc.boardOnChange`, and `npc.boardOff` expose the core-owned reactive `Blackboard` channel for each NPC. The host publishes `ready`, `action`, `combat`, `self`, and `hungry` whenever they change (plugin boards via `board.local(...)` remain separate):

```ts
const off = npc.boardOnChange(this, "", (key, value) => {
    if (key === "action") log(`action changed: ${JSON.stringify(value)}`);
});
```
