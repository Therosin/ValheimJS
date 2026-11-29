import { context } from "../runtime";
import { capabilityApi, generatePlan, type CapabilityResources, type GeneratedPlan, type PlanRequest } from "../capabilities";
import type { NpcView } from "../api/types";
import { createGoalContext } from "../goal-context";
import {
    type Goal,
    type GoalCandidate,
    type GoalContext,
    type GoalDescription,
    type GoalExitReason,
    PlanHandle,
    stepDispatch,
    type Step,
    type GeneratedPlanOptions
} from "../planning";
import { defaultUtilityStats } from "./stats";
import type {
    UtilityAIOptions,
    UtilityCandidate,
    UtilityFeedbackContext,
    UtilityStats
} from "./types";

/**
 * Utility policy facade. The host owns selection, prerequisite state, event capture, snapshots
 * and feedback math; this class supplies goal callbacks and the plugin's stats store.
 */
export class UtilityAI {
    readonly id: string;

    private readonly options: UtilityAIOptions;
    private readonly clock: () => number;
    private readonly considerations: NonNullable<UtilityAIOptions["considerations"]>;
    private readonly feedback: NonNullable<UtilityAIOptions["feedback"]>;
    private readonly store?: UtilityAIOptions["store"];
    private readonly debug?: (message: string) => void;
    private readonly log?: (message: string) => void;
    private goalsValue: Goal[] = [];
    private readonly goalsById = new Map<string, Goal>();
    private activePlan: PlanHandle | null = null;

    constructor(options: UtilityAIOptions) {
        this.options = options;
        this.clock = options.planner?.now ?? (() => Date.now());
        this.considerations = options.considerations ?? {};
        this.feedback = options.feedback ?? [];
        this.store = options.store;
        this.debug = options.debug;
        this.log = options.planner?.log;

        const loaded = options.store?.load() ?? {};
        const stats = { ...defaultUtilityStats, ...options.stats, ...loaded };
        this.id = context().host.api.planning.utilityCreate(
            options.actor,
            {
                maxStep: Math.max(0, options.maxStep ?? 0.02),
                considerations: Object.keys(this.considerations),
                feedback: this.feedback.map(rule => rule.id),
                stats,
                planner: options.planner ?? {}
            },
            ((kind: string, ...args: unknown[]) => this.dispatch(kind, args)) as unknown as (
                ...args: unknown[]
            ) => unknown
        );
        this.setGoals(options.goals ?? []);
    }

    get stats(): Readonly<UtilityStats> {
        return context().host.api.planning.utilityStats(this.id) as UtilityStats;
    }

    get goals(): readonly Goal[] {
        return this.goalsValue.slice();
    }

    get lastOutcome(): UtilityFeedbackContext | null {
        return context().host.api.planning.utilityLastOutcome(this.id) as UtilityFeedbackContext | null;
    }

    get current(): string | null {
        return context().host.api.planning.utilityCurrent(this.id);
    }

    get currentElapsedMs(): number {
        return context().host.api.planning.utilityCurrentElapsedMs(this.id);
    }

    generatePlan(request: PlanRequest, initial: CapabilityResources, view: NpcView): GeneratedPlan {
        return generatePlan(request, initial, view);
    }

    submitPlan(plan: GeneratedPlan, options: GeneratedPlanOptions): PlanHandle {
        if (plan.status !== "ready") throw new Error(`cannot execute plan: ${plan.reason ?? plan.status}`);
        const steps: Step[] = plan.steps.map(step => ({ action: step.action, config: step.params }));
        const actor = this.options.actor;
        const id = context().host.api.planning.planCreate(actor, steps, options, stepDispatch(actor, options) as unknown as (...values: unknown[]) => unknown);
        try {
            capabilityApi().planConfigureGenerated(id, plan.request, plan.steps, options.snapshot);
            capabilityApi().utilitySubmitPlan(this.id, id);
        } catch (error) {
            context().host.api.planning.planRelease(id);
            throw error;
        }
        return new PlanHandle(id);
    }

    setGoals(goals: readonly Goal[]): void {
        const metadata = goals.map(goal => ({
            id: goal.id,
            hasTick: typeof goal.tick === "function",
            cooldownMs: goal.cooldownMs,
            hysteresis: goal.hysteresis,
            commitMs: goal.commitMs,
            urgent: goal.urgent,
            behaviour: (goal as Goal & { behaviour?: unknown }).behaviour
        }));

        // The host finishes any active goal through the dispatcher, so keep the old goal map
        // installed until utilitySetGoals returns.
        context().host.api.planning.utilitySetGoals(this.id, metadata);
        this.goalsValue = goals.slice();
        this.goalsById.clear();
        for (const goal of goals) {
            this.goalsById.set(goal.id, goal);
        }
        this.activePlan = null;
    }

    available(view: NpcView, now = this.clock()): UtilityCandidate[] {
        const raw = context().host.api.planning.utilityAvailable(this.id, view, now) as {
            goal: string;
            score: number;
        }[];
        return raw
            .map(candidate => {
                const goal = this.goalsById.get(candidate.goal);
                return goal === undefined ? null : { goal, score: candidate.score };
            })
            .filter((candidate): candidate is UtilityCandidate => candidate !== null);
    }

    tick(view: NpcView, now = this.clock()): string | null {
        return context().host.api.planning.utilityTick(this.id, view, now);
    }

    record(name: string, data?: unknown, view?: NpcView): boolean {
        return context().host.api.planning.utilityRecord(this.id, name, data ?? null, view ?? null);
    }

    request(id: string, _view: NpcView, untilMs = 30_000): void {
        if (!this.goalsById.has(id)) return;
        context().host.api.planning.utilityRequest(this.id, id, this.clock() + untilMs);
    }

    reset(): void {
        context().host.api.planning.utilityReset(this.id);
        this.activePlan = null;
    }

    dispose(): void {
        context().host.api.planning.utilityDispose(this.id);
        this.goalsValue = [];
        this.goalsById.clear();
        this.activePlan = null;
    }

    setStats(stats: Partial<UtilityStats>): void {
        context().host.api.planning.utilitySetStats(this.id, stats);
    }

    private dispatch(kind: string, args: unknown[]): unknown {
        switch (kind) {
            case "score": {
                return this.goal(args[0])?.score(args[1] as NpcView);
            }
            case "eligible": {
                const goal = this.goal(args[0]);
                return goal?.eligible?.(args[1] as NpcView) ?? true;
            }
            case "describe": {
                const goal = this.goal(args[0]);
                if (goal?.describe === undefined) return null;
                return goal.describe({
                    view: args[1] as NpcView,
                    now: args[2] as number,
                    stats: args[3] as UtilityStats
                }) ?? {};
            }
            case "consideration": {
                const name = args[0] as string;
                const consideration = this.considerations[name];
                if (consideration === undefined) return 0;
                const description = (args[2] as GoalDescription | null) ?? {};
                const view = args[3] as NpcView;
                const now = args[4] as number;
                const stats = args[5] as UtilityStats;
                const goal = this.goal(args[1]);
                if (goal === undefined) return 0;
                return consideration({
                    goal,
                    description,
                    factors: description.factors ?? {},
                    view,
                    now,
                    stats
                });
            }
            case "enter": {
                const goal = this.goal(args[0]);
                if (goal === undefined) return undefined;
                this.activePlan = null;
                goal.enter?.(this.goalContext(goal, args));
                return undefined;
            }
            case "tick": {
                const goal = this.goal(args[0]);
                return goal?.tick?.(this.goalContext(goal, args)) ?? "running";
            }
            case "exit": {
                const goal = this.goal(args[0]);
                if (goal === undefined) return undefined;
                try {
                    goal.exit?.(
                        this.goalContext(goal, args, args[3] as GoalExitReason),
                        args[3] as GoalExitReason
                    );
                } finally {
                    this.activePlan = null;
                }
                return undefined;
            }
            case "feedback": {
                const rule = this.feedback.find(candidate => candidate.id === args[0]);
                if (rule === undefined) return {};
                return rule.adjust(args[1] as UtilityFeedbackContext);
            }
            case "snapshot": {
                if (this.options.snapshot === undefined) return {};
                const goal = this.goal(args[0]) ?? { id: String(args[0]), score: () => 0 };
                return this.options.snapshot(this.goalContext(goal, args));
            }
            case "random":
                return this.options.random?.() ?? Math.random();
            case "save":
                this.store?.save(args[0] as UtilityStats);
                return undefined;
            case "debug":
                this.debug?.(String(args[0] ?? ""));
                return undefined;
            case "log":
                this.log?.(String(args[0] ?? ""));
                return undefined;
            default:
                return undefined;
        }
    }

    private goal(id: unknown): Goal | undefined {
        return typeof id === "string" ? this.goalsById.get(id) : undefined;
    }

    private goalContext(goal: Goal, args: unknown[], _exitReason?: GoalExitReason): GoalContext {
        return createGoalContext(goal, args, this.options.actor, this.log, (steps, options = {}) => {
            const planId = context().host.api.planning.planCreate(
                this.options.actor, steps, options, stepDispatch(this.options.actor, options) as unknown as (...values: unknown[]) => unknown
            );
            context().host.api.planning.utilitySetPlan(this.id, planId);
            return this.activePlan = new PlanHandle(planId);
        }, (plan, options) => {
            if (plan.status !== "ready") throw new Error(`cannot execute plan: ${plan.reason ?? plan.status}`);
            const actor = this.options.actor;
            const steps: Step[] = plan.steps.map(step => ({ action: step.action, config: step.params }));
            const id = context().host.api.planning.planCreate(actor, steps, options, stepDispatch(actor, options) as unknown as (...values: unknown[]) => unknown);
            try { capabilityApi().planConfigureGenerated(id, plan.request, plan.steps, options.snapshot); context().host.api.planning.utilitySetPlan(this.id, id); }
            catch (error) { context().host.api.planning.planRelease(id); throw error; }
            return this.activePlan = new PlanHandle(id);
        }, reason => {
            if (this.activePlan !== null) { this.activePlan.cancel(reason); this.activePlan = null; }
            context().host.api.planning.utilitySetPlan(this.id, null);
        });
    }
}
