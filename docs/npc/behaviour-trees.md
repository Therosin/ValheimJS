---
title: Behaviour Trees
description: Compile YAML behaviour trees, inject NPC senses into ctx.state.senses, and use native findObjects, forEach, and movement nodes.
---

# Behaviour Trees

The `ai` binding compiles YAML behaviour trees once and instantiates independent state per entity. Whenever `ai.instantiate` receives `this` with a string `id` (a `ValheimBaseNPC`), the host automatically injects the NPC's perception store into `ctx.state.senses` before every `ai.tick`: YAML nodes can reference `@[senses.nearby.0.id]`, and JS callbacks can read `ctx.state.senses` directly.

## A basic tree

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

Pair the YAML tree with plugin `action` and `condition` callbacks. A long-running action like `chase` issues `moveTo`, returns `"running"` while active, and returns `"success"` or `"failure"` once settled.

## Native queries, `forEach`, and movement

When instantiated with an NPC handle, `findObject`, `findObjects`, `moveTo`, `wait`, `lookAt`, and `face` resolve natively without JS loops or manual `moveIssued` flags:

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

### Node & query details

- **`forEach`:** Binds `args.item` (default `"item"`) and `args.index` (default `"index"`) in instance state for the child, restores prior values on exit, and propagates failure. Children can be any node, including a `sequence`.
- **`findObject(kind, query)` / `findObjects(kind, query)`:** Query the same store as `npc.sensed` (`findObject` forces `take: 1`). Supported `where` fields match `NpcSensed`: `kind`, `prefab`, `name`, `tags`, `verbs`, `requires`, `ready`, `usable`, `visible`, `inRange`, `enemy`, `isPlayer`, `isNpc`, `isTamed`, `isDead`, `isObject`, `food`, `distance`.
- **Operators:** `tags`/`verbs`/`requires` accept an array (any) or `{ anyOf }` / `{ allOf }`. `distance` accepts `{ lte, gte, eq }`. Group with `{ and: [...] }`, `{ or: [...] }`, and `{ not: {...} }`.
- **Native intents:** `moveTo`, `wait`, `lookAt`, and `face` issue the intent once and return `"running"` until `NpcActionState` settles.

See [`ai` in the API Reference](/api/npc-and-ai#ai) for the full `ai.compile`, `ai.instantiate`, callback return contract, `goto` limits, and plugin caps (`32` trees, `64` instances, `32` imports, `512 KiB` YAML).
