---
title: Planning & Utility AI
description: Capability-based plan generation, linear native plan execution, UtilityAI scoring and feedback, commitments, reservations, and station logistics.
---

# Planning & Utility AI

## Generate a plan from capabilities

Register capabilities once during `setup`. A capability pairs a quantitative resource description (`requires`, `consumes`, `provides`, `cost`, `available`, `maxUses`, `defaults`) with the `tick(ctx)` handler that executes it. The planner inserts prerequisite capabilities automatically before requested steps. Both scripted plugins and language models can submit the same JSON-safe request without allowing models to execute arbitrary code.

```ts
import {
    Planner,
    registerCapability,
    type ActionContext,
    type ActionOutcome,
    type NpcView
} from "@valheimjs/sdk";

declare function collectWood(ctx: ActionContext): ActionOutcome;
declare function makeProduct(ctx: ActionContext): ActionOutcome;
declare function resources(view: NpcView): Record<string, number>;

registerCapability("collect-wood", {
    defaults: {},
    describe: () => ({ provides: { Wood: 1 }, cost: 1 }),
    tick: ctx => collectWood(ctx)
});

registerCapability("make-product", {
    defaults: {},
    describe: () => ({
        requires: { Tool: 1 },
        consumes: { Wood: 2 },
        provides: { Product: 1 }
    }),
    tick: ctx => makeProduct(ctx)
});

const planner = new Planner(this);
const generated = planner.generatePlan(
    {
        name: "Make a product",
        steps: [{ name: "Make the product", action: "make-product" }]
    },
    resources(view),
    view
);

if (generated.status === "ready") {
    const execution = planner.submitPlan(generated, { snapshot: resources });
    // Tick planner.tick(view) in onTick, inspect execution.planStatus / reason / stepIndex,
    // and call execution.release() when no longer needed.
} else {
    // generated.reason describes the blocker or search bound.
}
```

### Capability semantics & replanning

- **`requires` vs `consumes`:** `requires` specifies quantities that must still remain *after* the step; `consumes` specifies quantities spent by the step. If a key appears in both, the amounts add together. Use non-negative numbers and consistent keys.
- **`cost`, `available`, `maxUses`, `defaults`:** `cost` ranks competing providers; `available: false` excludes a capability for the current view; `maxUses` bounds repetitions in one plan; `defaults` supplies JSON-safe parameters when a step is inferred automatically.
- **Non-mutating search:** `generatePlan` returns `{ status: "ready" | "blocked" | "limit", steps, projected, cost, searchLimited, reason }`. Requested steps keep `requestIndex` and inserted steps are marked `inferred`. `projected` is a prediction from declarations — handlers must still verify world/inventory state and fail if they cannot deliver.
- **Runtime verification & bounded recovery:** `submitPlan` requires `snapshot(view)` so the host revalidates resources before each step. If world state changes or an inferred provider fails, the host can replan the remaining suffix (excluding failed inferred providers) up to **3** replanning attempts before failing (`PlanHandle.reason` carries the failure).
- **In `UtilityAI`:** `UtilityAI` exposes the same `generatePlan` and `submitPlan` methods. Inside a goal's `enter(ctx)`, attach a ready plan via `ctx.runGenerated(generated, { snapshot: resources })` (goals without `tick` or `behaviour` settle when the generated plan completes).
- **Feedback lifecycle:** Utility feedback fires once per activated plan on completion, failure, cancellation (`status: "preempted"`, `planStatus: "cancelled"`), preemption, reset, or disposal. Queued submissions that never tick are cancelled without utility feedback. After cancelling an active handle, call `tick` (or reset/dispose) to settle it.

::: tip Example in `life-demo`
Set `planWood=10` (1..100; default `0` off) in `ValheimJS/config/life-demo/config.ini` before startup to watch villagers generate a plan that gathers visible wood/stone, crafts a stone axe, and harvests wood (see `wood-capabilities.ts` in `scripting/testing/life-demo/`).
:::

## Linear native plans (`Planner` & `ctx.run`)

`Planner` is a thin JS facade over C#'s `PlannerHost`, which owns goal selection, cooldowns, hysteresis, active-plan cursor, timeouts, retries, preemption, and native action settlement.

```ts
import { Planner, registerAction } from "@valheimjs/sdk";

const planner = new Planner(this, { log: message => log(message) });

planner.setGoals([
    {
        id: "store",
        score: view => (view.self?.hungry ? 30 : 0),
        enter(ctx) {
            const chest = ctx.view.objects.find(entry => entry.kind === "container");
            if (!chest) return;

            ctx.run(
                [
                    { moveTo: chest.pos, run: true },
                    { interact: { target: chest.id, verb: "store", prefab: "Wood", count: 10 } },
                    { call: () => log("stored") }
                ],
                { timeoutMs: 30_000 }
            );
        },
        tick(ctx) {
            if (ctx.planStatus === "failure") return "failure";
            return ctx.planStatus === "success" ? "success" : "running";
        }
    }
]);
// Call planner.tick(view) from onTick.
```

- **Native plan steps:** `moveTo`, `wait`, `lookAt`, `face`, `pick`, `stop`, `idle`, `interact`, `attack`, `jump`, `harvest`, `take`, `store`, `withdraw`, `cook`, `use`, `crouch`, `follow`.
  - `interact` and `harvest` approach their target automatically unless `approach: false` or `approach: { distance, run }` is set.
  - `follow` tracks a sensed target; `harvest` is one-shot native execution (repeat from a goal or behaviour tree).
- **Script-dispatched steps:** `until`, `call`, `equip`, `unequip`, `consume`, `drop`, `craft` (inventory steps use `{ inventory: npc.inventory(this), craft: ... }` options on `ctx.run`).
- **Custom actions:** Register custom named steps with `registerAction`:

```ts
registerAction<{ text: string }>("say", {
    tick(context, config) {
        log(`${context.view.id}: ${config.text}`);
        return "success";
    }
});

ctx.run([{ action: "say", config: { text: "hello" } }]);
```

## Optional utility policy (`UtilityAI`)

`UtilityAI` layers shared contextual scoring and outcome feedback over `Planner` using ordinary `Goal` definitions:

| Piece | Role in `UtilityAI` |
|---|---|
| `Goal.score` | Fallback score when `describe` is omitted |
| `Goal.describe` | Emits contextual `factors`, optional `base` urgency, and `satisfies` expectations |
| `Goal.eligible`, `cooldownMs`, `hysteresis`, `tick` | Standard planner availability and lifecycle |
| `Goal.behaviour` | Host-owned YAML tree instantiated and ticked automatically |
| `utility.record(name, payload, view?)` | Captures mid-activity events with their contextual snapshot |
| `feedback` rules | Compare `expected` vs `observed` deltas and adjust `0..1` preference stats |

```ts
import { UtilityAI, type Goal } from "@valheimjs/sdk";

const gatherWood: Goal = {
    id: "gather-wood",
    score: () => 0, // UtilityAI uses describe when present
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

// Record mid-run events:
// onDamaged(payload) { utility.record("damaged", payload, npc.perception(this) ?? undefined); }
```

- **Stats (`0..1`):** Base preference keys are `Intellect`, `Social`, `Curiosity`, `Ambition`, `Patience`, and `Predictability`; starting affinity keys are `Hunter`, `Cook`, `Crafter`, and `Explorer` (plugins may add custom keys). Adjustments per settlement clamp to `maxStep` (default `0.02`). Stats model behavioral preferences, not mechanical speed or yield.
- **`Predictability`:** `1` always picks the top-scoring goal; `0` picks uniformly among eligible goals; values in between weight toward higher-ranked goals.
- **`observed` deltas:** Includes `healthDelta`, `staminaDelta`, `foodDelta`, `distance`, `duration`, custom `snapshot` counter differences, and recorded `events`.

### Tree-backed goals

Attach a `behaviour` block directly to a `Goal` so C# compiles, instantiates, ticks, and releases the YAML tree automatically:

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

Omit `Goal.tick` for a pure behaviour goal; the host ticks `plan -> behaviour -> optional tick` and cleans up on exit or preemption.

## Commitment and resource reservations

- **`commitMs` & `urgent`:** Set `commitMs` on a `Goal` to prevent ordinary preemption during delayed-reward tasks (travelling to a drop, harvesting, hunting). Set `urgent: true` on survival/withdrawal goals that must still interrupt a commitment.
- **Reservations:** `npc.reserve(handle, owner, ttlMs)` and `npc.release(handle, owner)` prevent competing scripted actors from claiming the same resource simultaneously (survives JS reloads and works across plugins). Revalidate targets before interacting (`target-missing`, `not-loaded`), and never use reservations to bypass native ZDO ownership rules (`not-owner` indicates another peer owns the object).

## Storage and cooking logistics

- **Storage:** Keep deposit goals low-priority and withdrawals demand-driven; distinguish raw food (for cooking) from cooked food (ready to eat), and skip inaccessible containers rather than marking resources unavailable.
- **Cooking stations & fireplaces:** `CookingStation` is player-only natively; use the native bridge adapter (`src/AI/Extensions/CookingStation.cs`), which adds raw food, monitors conversion, collects cooked output, and emits the per-NPC `cook` board event. Pair it with the `Fireplace` adapter (`addFuel`, `inputs: ["Wood"]`, `state: "empty" | "burning" | "full"`) because vanilla cooking stations need an active fire nearby.
- **NPC inventory UI:** Humanoid NPCs open the native `InventoryGui` container grid for nearby players using a server-authoritative mirror snapshot — do not build a parallel JS inventory panel.
