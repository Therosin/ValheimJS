import { afterEach, expect, test } from "bun:test";
import { actions } from "../sdk/actions";
import type { ActionContext } from "../sdk/actions";
import type { NpcView } from "../sdk/api/types";
import { registerWoodCapabilities, woodPlanInventory } from "../testing/life-demo/lib/wood-capabilities";

afterEach(() => { delete (globalThis as { __vjs_context?: unknown }).__vjs_context; });

test("wood capabilities describe finite drops and confirm acquired inventory", () => {
    const descriptions = new Map<string, (params: unknown, view: NpcView) => Record<string, unknown>>();
    let wood = 0;
    const inventory = {
        available: true, items: [] as unknown[], count: (name: string) => name === "Wood" ? wood : 0,
        equip: () => ({ ok: true })
    };
    const recipe: { name: string; supported: boolean; output: { prefab: string; amount: number }; ingredients: { prefab: string; amount: number }[]; station: { prefab: string; requiredLevel: number } | null } = {
        name: "Recipe_AxeStone", supported: true, output: { prefab: "AxeStone", amount: 1 },
        ingredients: [{ prefab: "Wood", amount: 5 }, { prefab: "Stone", amount: 4 }], station: null
    };
    let blockers: { code: string }[] = [];
    (globalThis as { __vjs_context?: unknown }).__vjs_context = {
        host: { api: {
            planning: { capabilityRegister: (id: string, _defaults: unknown, describe: typeof descriptions extends Map<string, infer F> ? F : never) => descriptions.set(id, describe) },
            npc: {
                inventory: () => inventory, recipesFor: () => [recipe], reserveResource: () => true,
                releaseResource: () => true, interact: () => { wood += 3; return { ok: true }; },
                craftCheck: () => ({ blockedBy: blockers, missing: { ingredients: [], station: null } })
            }
        } }
    };
    registerWoodCapabilities();
    const view = { id: "npc", objects: [{ id: "drop", kind: "item", prefab: "Wood", visible: true, isDead: false, distance: 1, item: { stack: 3 } }] } as unknown as NpcView;
    expect(descriptions.get("pickup_wood")!({ amount: 1 }, view).maxUses).toBe(1);
    expect(descriptions.get("gather_wood")!({ amount: 1 }, view).requires).toEqual({});
    expect(descriptions.get("gather_wood")!({ amount: 2 }, view).available).toBe(false);
    const description = descriptions.get("craft_stone_axe")!({}, view);
    expect(description.consumes).toEqual({ Wood: 5, Stone: 4 });
    expect(description.provides).toEqual({ AxeStone: 1 });
    const action = actions.get("pickup_wood")!;
    const ctx = { view, actor: {}, now: 1000, local: {}, state: {} } as unknown as ActionContext;
    expect(action.tick(ctx, { amount: 1 })).toBe("running");
    expect(wood).toBe(3);
    expect(action.tick(ctx, { amount: 1 })).toBe("success");
    const emptyView = { id: "npc", objects: [{ id: "tree", kind: "tree", visible: true, isDead: false, distance: 1 }] } as unknown as NpcView;
    const harvest = actions.get("gather_wood")!;
    expect(harvest.tick({ ...ctx, view: emptyView, local: {} }, { amount: 1 })).toEqual({ status: "failure", reason: "tool-required" });
    expect(descriptions.get("gather_wood")!({ amount: 2 }, emptyView).requires).toEqual({ AxeStone: 1 });
    inventory.items.push({ prefab: "AxeStone", stack: 1, condition: "good", chop: 10, toolTier: 1, equipped: true });
    const harvesting = { ...ctx, view: emptyView, now: 2000, local: {} } as ActionContext;
    expect(harvest.tick(harvesting, { amount: 10 })).toBe("running");
    const noTarget = { id: "npc", objects: [] } as unknown as NpcView;
    expect(harvest.tick({ ...harvesting, view: noTarget, now: 3000 }, { amount: 10 })).toBe("running");
    expect(harvest.tick({ ...harvesting, view: noTarget, now: 8000 }, { amount: 10 })).toEqual({ status: "failure", reason: "no-harvest-target" });
    expect(woodPlanInventory({} as never)).toEqual({ AxeStone: 1 });
    recipe.station = { prefab: "forge", requiredLevel: 2 };
    blockers = [{ code: "missing-ingredient" }];
    expect(woodPlanInventory({} as never)["station:forge:2"]).toBe(1);
    for (const code of ["station-missing", "station-unusable", "station-level", "body-lost", "no-inventory", "native-unavailable"]) {
        blockers = [{ code }];
        expect(woodPlanInventory({} as never)["station:forge:2"]).toBeUndefined();
    }
});
