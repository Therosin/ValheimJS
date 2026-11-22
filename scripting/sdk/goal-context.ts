import type { NpcSensed, NpcView } from "./api/types";
import type { PlannerActor } from "./actions";
import type { Goal, GoalContext, PlanOptions, GeneratedPlanOptions, PlanStatus, Step, Plan } from "./planning";
import type { GeneratedPlan } from "./capabilities";

/** Context supplied to goal callbacks by either the utility or direct planner facade. */
export function createGoalContext(
    goal: Goal,
    args: unknown[],
    actor: PlannerActor,
    log: ((message: string) => void) | undefined,
    run: (steps: Step[], options?: PlanOptions) => Plan,
    runGenerated: (plan: GeneratedPlan, options: GeneratedPlanOptions) => Plan,
    cancelPlan: (reason?: string) => void
): GoalContext {
    const view = args[1] as NpcView;
    return {
        view,
        actor,
        now: args[2] as number,
        goal: goal.id,
        planStatus: (args[4] as PlanStatus | null | undefined) ?? null,
        planReason: (args[5] as string | null | undefined) ?? null,
        log: message => log?.(`[${goal.id}] ${message}`),
        moveTo: (x, y, z, run = false) => actor.moveTo(x, y, z, run),
        wait: seconds => actor.wait(seconds),
        face: id => actor.face(id),
        pick: id => actor.pick(id),
        interact: (id, options = {}) => actor.interact?.(id, options) ??
            { ok: false, reason: "unsupported", verb: options.verb ?? "", count: 0 },
        affordances: id => actor.affordances?.(id) ?? {
            id, kind: "", name: "", hoverName: null, hoverText: null,
            supported: false, playerOnly: false, reason: "unsupported", verbs: [], gives: [],
            requires: [], toolTier: 0, distance: 0, inRange: false
        },
        run,
        runGenerated,
        cancelPlan,
        sense: id => nearestSense(view, id)
    };
}

export function nearestSense(view: NpcView, id: string): NpcSensed | null {
    for (const entries of [view.nearby, view.objects, view.remembered]) {
        for (const entry of entries) if (entry.id === id) return entry;
    }
    return null;
}
