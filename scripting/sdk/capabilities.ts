import { context, type Json } from "./runtime";
import { actions, registerAction, type ActionContext, type ActionOutcome } from "./actions";
import type { NpcView } from "./api/types";

export type CapabilityResources = Record<string, number>;
export interface CapabilityDescription {
    requires?: CapabilityResources;
    consumes?: CapabilityResources;
    provides?: CapabilityResources;
    cost?: number;
    /** False means the environment cannot currently execute this provider. */
    available?: boolean;
    /** Maximum uses of this provider in one generated plan; omitted means unlimited. */
    maxUses?: number;
}
export interface Capability<T extends Json = Json> {
    defaults: T;
    describe(params: T, view: NpcView): CapabilityDescription;
    tick(context: ActionContext, params: T): ActionOutcome;
}
export interface RequestedCapability { name: string; action: string; params?: Json }
export interface PlanRequest { name: string; steps: RequestedCapability[] }
export interface GeneratedStep extends RequestedCapability { inferred: boolean; requestIndex: number }
export interface GeneratedPlan {
    request: PlanRequest;
    name: string;
    status: "ready" | "blocked" | "limit";
    reason: string | null;
    steps: GeneratedStep[];
    projected: CapabilityResources;
    cost: number;
    searchLimited: boolean;
}
interface CapabilityApi {
    capabilityRegister(id: string, defaults: Json, describe: (params: Json, view: NpcView) => CapabilityDescription): void;
    capabilityUnregister(id: string): boolean;
    generatePlan(name: string, steps: RequestedCapability[], initial: CapabilityResources, view: NpcView): GeneratedPlan;
    plannerSubmitPlan(id: string, plan: string): void;
    utilitySubmitPlan(id: string, plan: string): void;
    planConfigureGenerated(id: string, request: PlanRequest, steps: GeneratedStep[], snapshot: (view: NpcView) => CapabilityResources): void;
}
export function capabilityApi(): CapabilityApi {
    return context().host.api.planning as unknown as CapabilityApi;
}

/** Register both the host-owned planning description and the JS executor for this plugin. */
export function registerCapability<T extends Json>(id: string, capability: Capability<T>): void {
    if (actions.has(id)) throw new Error(`action already registered: ${id}`);
    capabilityApi().capabilityRegister(id, capability.defaults, capability.describe as Capability<Json>["describe"]);
    registerAction(id, { tick: capability.tick });
}
export function unregisterCapability(id: string): boolean {
    const removed = capabilityApi().capabilityUnregister(id);
    if (removed) actions.unregister(id);
    return removed;
}
export function generatePlan(request: PlanRequest, initial: CapabilityResources, view: NpcView): GeneratedPlan {
    const saved = JSON.parse(JSON.stringify(request)) as PlanRequest;
    return { ...capabilityApi().generatePlan(saved.name, saved.steps, initial, view), request: saved };
}
