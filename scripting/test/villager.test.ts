import { expect, test } from "bun:test";
import type { NpcView } from "../sdk/api/types";
import type { BehaviourActionContext } from "../sdk/planning";
import { VillagerRuntime, type VillagerActor } from "../testing/life-demo/lib/villager";

const actor = { moveTo: () => ({ ok: true, reason: null }), wait: () => ({ ok: true, reason: null }) } as unknown as VillagerActor;
const home = { x: 0, y: 0, z: 0 };
const view = (action: unknown): NpcView => ({ ...home, action, objects: [], nearby: [] } as unknown as NpcView);
const action = (kind: string, status: string, seq: number) => ({ kind, status, seq, reason: null });

test("villager restores saved needs and persists changes over time", () => {
    const initial = new VillagerRuntime({ actor, home, needs: { energy: 0.8, social: 0.4, curiosity: 0.6 } });
    initial.tick(view(null), 1000);
    initial.tick(view(null), 2000);
    expect(initial.isDirty).toBe(true);
    const restored = new VillagerRuntime({ actor, home, needs: { energy: 0.8, social: 0.4, curiosity: 0.6 }, memory: initial.snapshotMemory() });
    expect(restored.needs).toEqual(initial.needs);
    const partial = new VillagerRuntime({ actor, home, memory: { energy: 0, social: "bad" }, needs: { energy: 0.8, social: 0.3 } });
    expect(partial.needs).toEqual({ energy: 0, social: 0.3, curiosity: 0.55 });
});

for (const [name, kind] of [["move-to", "moveTo"], ["wait", "wait"]] as const) {
    test(`${name} finishes, pauses, and fails when interrupted or replaced`, () => {
        const runtime = new VillagerRuntime({ actor, home });
        const state: Record<string, unknown> = { senses: view(action("idle", "idle", 1)), destination: home };
        const ctx: BehaviourActionContext = { args: {}, state, this: null, deltaTime: 1, interrupted: false };
        expect(runtime.action(name, ctx)).toBe("running");
        state.senses = view(action(kind, "paused", 2));
        expect(runtime.action(name, ctx)).toBe("running");
        state.senses = view(action(kind, "arrived", 2));
        expect(runtime.action(name, ctx)).toBe("success");
        state.senses = view(action(kind, "running", 3));
        expect(runtime.action(name, ctx)).toBe("failure");
        state.senses = view(action("stop", "idle", 4));
        expect(runtime.action(name, ctx)).toBe("failure");
        state.senses = view(null);
        expect(runtime.action(name, ctx)).toBe("failure");
        state.senses = undefined;
        expect(runtime.action(name, ctx)).toBe("failure");
    });
}
