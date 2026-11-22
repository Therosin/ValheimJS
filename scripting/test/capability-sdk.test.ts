import { afterEach, expect, test } from "bun:test";
import { Planner, type PlannerActor } from "../sdk/planning";
import type { NpcView } from "../sdk/api/types";

afterEach(() => { (globalThis as { __vjs_context?: unknown }).__vjs_context = undefined; });

test("generated plans retain their request and configure snapshots before scheduling", () => {
    const calls: unknown[][] = [];
    const api = {
        plannerCreate: () => "planner1",
        generatePlan: (name: string, steps: unknown) => ({ name, status: "ready", reason: null, steps: [{ name: "gather", action: "gather", params: {}, inferred: false, requestIndex: 0 }], projected: {}, cost: 1, searchLimited: false }),
        planCreate: () => { calls.push(["create"]); return "plan1"; },
        planConfigureGenerated: (...args: unknown[]) => calls.push(["configure", ...args]),
        plannerSubmitPlan: (...args: unknown[]) => calls.push(["submit", ...args]),
        planRelease: (...args: unknown[]) => calls.push(["release", ...args])
    };
    (globalThis as { __vjs_context?: unknown }).__vjs_context = { name: "test", host: { api: { planning: api } } };
    const planner = new Planner({} as PlannerActor);
    const view = {} as NpcView;
    const request = { name: "work", steps: [{ name: "gather", action: "gather", params: { amount: 2 } }] };
    const plan = planner.generatePlan(request, {}, view);
    request.steps[0]!.params.amount = 999;
    expect((plan.request.steps[0]!.params as { amount: number }).amount).toBe(2);
    const snapshot = () => ({ Wood: 1 });
    expect(planner.submitPlan(plan, { snapshot }).id).toBe("plan1");
    expect(calls).toEqual([["create"], ["configure", "plan1", plan.request, plan.steps, snapshot], ["submit", "planner1", "plan1"]]);
    api.planConfigureGenerated = () => { throw new Error("bad snapshot"); };
    expect(() => planner.submitPlan(plan, { snapshot })).toThrow("bad snapshot");
    expect(calls.at(-1)).toEqual(["release", "plan1"]);
});
