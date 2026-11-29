---
title: Examples & Debugging
description: Complete companion hunter plugin, two-villager life-demo architecture, and runtime tracing with npc.debug and ai.debug.
---

# Examples & Debugging

## Full plugin: companion hunter

This complete plugin compiles a YAML behaviour tree, registers a friendly `"hunter"` NPC with perception and durable player-recognition memory, attaches a `signals` threat observer, and spawns the hunter beside the first online player.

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
} from "@valheimjs/sdk";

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

        onSpawn(_view: NpcView) {
            this.ensureBrain(tree, tickSeconds);
        }

        onRehydrate(_view: NpcView) {
            this.ensureBrain(tree, tickSeconds);
        }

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

        onDespawn() {
            ai.release(this.brain);
            this.brain = "";
        }

        private ensureBrain(treeId: string, _tickSeconds: number) {
            if (this.brain) return;
            this.brain = ai.instantiate(treeId, {
                this: this,
                condition: (name, ctx): boolean => {
                    if (name !== "threat") return false;
                    const senses = ctx.state.senses as NpcView | undefined;
                    return !!senses && senses.nearby.some(entry => entry.enemy && entry.visible);
                },
                action: (name, ctx): AiActionOutcome => {
                    if (name === "wander") {
                        return npc.perception(this)?.action?.kind === "idle"
                            ? "success"
                            : this.idle().ok ? "success" : "failure";
                    }
                    if (name !== "chase") return "success";

                    const senses = ctx.state.senses as NpcView | undefined;
                    const target = senses?.nearby.find(entry => entry.enemy && entry.visible);
                    if (!target) {
                        ctx.state.chasing = false;
                        return "failure";
                    }

                    const intent = npc.perception(this)?.action;
                    if (ctx.state.chasing) {
                        if (intent?.status === "running") return "running";
                        ctx.state.chasing = false;
                        return intent?.status === "arrived" ? "success" : "failure";
                    }

                    if (this.moveTo(target.pos.x, target.pos.y, target.pos.z, true).ok) {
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
                radius: 24,
                max: 12,
                viewRange: 24,
                viewAngle: 90,
                lineOfSight: true,
                objectRadius: 12,
                objectMax: 8
            }
        });

        const observer = signals({ intervalMs: 250 });
        observer.observe("hunter-threat", () =>
            npc.handles("hunter").some(entity =>
                npc.sensed(entity, { enemy: true, visible: true, radius: 24 }).length > 0
            )
        );
        observer.on("hunter-threat:Enter", () => log("a hunter sees an enemy"));
    },

    onServerTick: authorityHandler(ctx => {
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

`BehaviourService` owns compiled trees and instances while `npc` owns movement, ZDO persistence, and perception. Always call `ai.release(this.brain)` in `onDespawn()` so tree instances do not leak when an entity is removed.

## Example: two villagers with different lives (`life-demo`)

`scripting/testing/life-demo` spawns **Bob** (social, patient) and **Astrid** (curious, exploratory) from a shared repertoire driven by `UtilityAI`. Optional `home=x,y,z` sets the spawn area for missing villagers without overwriting existing villager identities or inventories.

- **`definitions/`:**
  - `activities.ts`: One `Goal` per activity (`wander`, `forage`, `explore`, `return-home`, `rest`, `seek-home`, `inspect`, `socialize`, `flee`, `eat`) with contextual factors, `satisfies` expectations, and `behaviour` blocks.
  - `profiles.ts`: Initial stats, needs, shared considerations, and feedback rules.
  - `index.ts`: Instantiates `UtilityAI` per named villager; `VillagerRuntime.satisfy()` updates fast needs on success (with hysteresis on rest).
- **`lib/villager.ts`:** Owns durable facts, needs, blackboard publication, and bookkeeping while C# `PlannerHost` / `BehaviourService` run tree selection and ticks.
- **`behaviours/*.yaml` & `behaviours/micro/`:** YAML trees loaded via `importText` in `lib/behaviours.ts`.
- **Native goals:** `cook` listens to the station board event; `refuel` feeds wood into empty fireplaces (withdrawing from chests if needed).
- **Hot vs durable state:** Fast needs (`energy`, `social`, `curiosity`) and transitions (`activity:start`/`activity:complete`) live on `board.local('npc:<id>')`; durable facts (`home`, `shelter`, `visited`, `blocked`, `lastMet`, `utility`) persist in `npc.memory`.
- **Village coordination:** Villagers join `board.join('village:life-demo')` on spawn to share `villager:online` and translate another villager's `threat:seen` into a local `heard:threat` event:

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

## Debugging

Enable per-plugin tracing for NPC intents/perception and YAML tree execution:

```ts
npc.debug(true);    // lifecycle, new senses, settled intent reason/target
ai.debug(true);     // tree filename, nodes, actions, conditions, imports

log(JSON.stringify(npc.perception(this), null, 2));
log(npc.sensed(this, { remembered: true, max: 64 }));
log(ai.status(this.brain));
```

Sample `ai.debug(true)` output:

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

`npc.debug(true)` emits diagnostics like `intent moveTo failed reason=nav-unavailable target=12,-4 id=-` and `sensed Dverger Rogue (creature) distance=8.2 enemy=true`. Both debug flags default to `false`.

Run `task probe:ai`, `task probe:behaviour`, `task probe:planning`, and `task probe:life` in the repository to verify bindings, YAML engine behavior, and the `life-demo` library.
