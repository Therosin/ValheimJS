import { npc, type ValheimBaseNPC } from "../../../sdk/index";
import { registerCapability, type ActionContext, type ActionOutcome } from "../../../sdk/planning";
import type { CraftRecipe, NpcSensed, NpcView } from "../../../sdk/api/types";

type Params = { amount?: number };
const amount = (params: Params): number => Math.max(1, Math.floor(params.amount ?? 1));
const actorFor = (ctx: ActionContext): ValheimBaseNPC => ctx.actor as unknown as ValheimBaseNPC;

/** Only visible, concrete drops are promised by the pickup providers. */
function drop(view: NpcView, prefab: string): NpcSensed | undefined {
    return view.objects.filter(entry => entry.kind === "item" && entry.visible && !entry.isDead && entry.prefab === prefab)
        .sort((a, b) => a.distance - b.distance)[0];
}

function tree(view: NpcView, tier = Infinity): NpcSensed | undefined {
    return view.objects.filter(entry => entry.visible && !entry.isDead && (entry.kind === "tree" || entry.kind === "log") && (entry.toolTier ?? 0) <= tier)
        .sort((a, b) => a.distance - b.distance)[0];
}

function failure(reason: string): ActionOutcome { return { status: "failure", reason }; }

/** Approach a sensed object using the ordinary NPC movement intent. */
function approach(ctx: ActionContext, target: NpcSensed): ActionOutcome | null {
    if (target.distance <= 2) { delete ctx.local.approaching; delete ctx.local.arrivedAt; return null; }
    if (ctx.local.approaching !== target.id) {
        const result = ctx.actor.moveTo(target.pos.x, target.pos.y, target.pos.z, false);
        if (!result.ok) return failure(result.reason ?? "move-rejected");
        delete ctx.local.arrivedAt;
        ctx.local.approaching = target.id;
        return "running";
    }
    const current = ctx.view.action;
    if (current?.kind !== "moveTo") return failure("move-interrupted");
    if (current.status === "failed" || current.status === "cancelled") return failure(current.reason ?? "move-failed");
    if (current.status === "arrived") {
        const arrivedAt = typeof ctx.local.arrivedAt === "number" ? ctx.local.arrivedAt : ctx.now;
        ctx.local.arrivedAt = arrivedAt;
        return ctx.now - arrivedAt < 1500 ? "running" : failure("out-of-range");
    }
    return "running";
}

function gather(ctx: ActionContext, params: Params, prefab: "Wood" | "Stone", allowHarvest: boolean): ActionOutcome {
    const actor = actorFor(ctx);
    const inventory = npc.inventory(actor);
    if (!inventory.available) return failure("body-lost");
    const have = inventory.count(prefab);
    const targetAmount = typeof ctx.local.targetAmount === "number" ? ctx.local.targetAmount : have + amount(params);
    ctx.local.targetAmount = targetAmount;
    if (have >= targetAmount) {
        if (typeof ctx.local.reserved === "string") npc.release(ctx.local.reserved, ctx.view.id);
        return "success";
    }

    const item = drop(ctx.view, prefab);
    if (item) {
        if (ctx.local.reserved !== item.id) {
            if (typeof ctx.local.reserved === "string") npc.release(ctx.local.reserved, ctx.view.id);
            if (!npc.reserve(item.id, ctx.view.id, 5000)) return failure("resource-reserved");
            ctx.local.reserved = item.id;
        } else npc.reserve(item.id, ctx.view.id, 5000);
        const moving = approach(ctx, item);
        if (moving) {
            if (typeof moving === "object" && moving.status === "failure") {
                if (typeof ctx.local.reserved === "string") npc.release(ctx.local.reserved, ctx.view.id);
                delete ctx.local.reserved;
            }
            return moving;
        }
        const result = npc.interact(actor, item.id, { verb: "pickup" });
        if (result.ok || result.reason === "not-owner") return "running";
        npc.release(item.id, ctx.view.id);
        delete ctx.local.reserved;
        return failure(result.reason ?? "pickup-failed");
    }
    if (!allowHarvest) return failure("resource-unavailable");

    const axe = inventory.items.find(item => item.prefab === "AxeStone" && item.condition !== "broken" && item.chop > 0);
    if (!axe) return failure("tool-required");
    if (!axe.equipped) {
        const equipped = inventory.equip(axe);
        if (!equipped.ok) return failure(equipped.reason ?? "equip-failed");
    }
    const target = tree(ctx.view, axe.toolTier);
    if (!target) {
        if (typeof ctx.local.lastHarvestAt === "number" && ctx.now - ctx.local.lastHarvestAt < 5000) return "running";
        return failure("no-harvest-target");
    }
    const moving = approach(ctx, target);
    if (moving) return moving;
    if (typeof ctx.local.nextHit === "number" && ctx.now < ctx.local.nextHit) return "running";
    const result = npc.interact(actor, target.id, { verb: "harvest" });
    if (!result.ok) return failure(result.reason ?? "harvest-failed");
    ctx.local.lastHarvestAt = ctx.now;
    ctx.local.nextHit = ctx.now + 1000;
    return "running";
}

function axeRecipe(): CraftRecipe | undefined {
    return npc.recipesFor("AxeStone").find(recipe => recipe.supported && recipe.output?.prefab === "AxeStone");
}

/** Register once during plugin setup. All state belongs to each running plan step. */
export function registerWoodCapabilities(): void {
    for (const prefab of ["Wood", "Stone"] as const) {
        registerCapability(`pickup_${prefab.toLowerCase()}`, {
            defaults: { amount: 1 },
            describe: (params: Params, view: NpcView) => {
                const maxUses = Math.floor(view.objects.filter(entry => entry.kind === "item" && entry.visible && !entry.isDead && entry.prefab === prefab)
                    .length / amount(params));
                return { available: maxUses > 0, provides: { [prefab]: amount(params) }, cost: 1, maxUses };
            },
            tick: (ctx: ActionContext, params: Params) => gather(ctx, params, prefab, false)
        });
    }
    registerCapability("gather_wood", {
        defaults: { amount: 1 },
        describe: (params: Params, view: NpcView) => {
            const drops = view.objects.filter(entry => entry.kind === "item" && entry.visible && !entry.isDead && entry.prefab === "Wood").length;
            const requires: Record<string, number> = drops >= amount(params) ? {} : { AxeStone: 1 };
            return {
                available: drops >= amount(params) || !!tree(view),
                requires,
                // A planning estimate: harvest drops are random. The action succeeds only
                // after the requested amount is actually present in inventory.
                provides: { Wood: amount(params) }, cost: 5
            };
        },
        tick: (ctx: ActionContext, params: Params) => gather(ctx, params, "Wood", true)
    });
    registerCapability("craft_stone_axe", {
        defaults: {},
        describe: () => {
            const recipe = axeRecipe();
            const consumes: Record<string, number> = {};
            for (const item of recipe?.ingredients ?? []) consumes[item.prefab] = (consumes[item.prefab] ?? 0) + item.amount;
            return {
                available: !!recipe,
                requires: recipe?.station ? { [`station:${recipe.station.prefab}:${recipe.station.requiredLevel}`]: 1 } : {},
                consumes, provides: recipe?.output ? { [recipe.output.prefab]: recipe.output.amount } : {}, cost: 2
            };
        },
        tick: (ctx: ActionContext) => {
            const recipe = axeRecipe();
            if (!recipe?.output) return failure("recipe-unavailable");
            const actor = actorFor(ctx);
            const inventory = npc.inventory(actor);
            if (!inventory.available) return failure("body-lost");
            const before = inventory.count(recipe.output.prefab);
            const result = npc.craft(actor, recipe.name);
            if (!result.ok) return failure(result.blockedBy[0]?.code ?? "craft-failed");
            return inventory.count(recipe.output.prefab) >= before + recipe.output.amount ? "success" : failure("output-not-in-inventory");
        }
    });
}

/** Snapshot only the NPC's own inventory; world stocks are not implicitly its resources. */
export function woodPlanInventory(actor: ValheimBaseNPC): Record<string, number> {
    const result: Record<string, number> = {};
    for (const item of npc.inventory(actor).items) {
        if (item.prefab === "AxeStone" && (item.condition === "broken" || item.chop <= 0)) continue;
        result[item.prefab] = (result[item.prefab] ?? 0) + item.stack;
    }
    const recipe = axeRecipe();
    if (recipe?.station) {
        const check = npc.canCraft(actor, recipe.name);
        if (!check.blockedBy.some(block => block.code === "station-missing" || block.code === "station-unusable" || block.code === "station-level" || block.code === "body-lost" || block.code === "no-inventory" || block.code === "invalid-recipe" || block.code === "recipe-missing" || block.code === "native-unavailable")) {
            result[`station:${recipe.station.prefab}:${recipe.station.requiredLevel}`] = 1;
        }
    }
    return result;
}
