using System;
using Jint;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Jint.Native.Function;
using Jint.Native.Object;
using Jint.Native;
using ValheimJS.Planning;
using ValheimJS.Scripting.Binding;
using ValheimJS.Scripting.Types;

namespace ValheimJS.Bindings;

/// <summary>
/// Native plan execution and (later) goal scheduling. Plans are scoped to the calling plugin and
/// released when it unloads.
/// </summary>
[JsBinder("planning", Phase = JsBindPhase.Gameplay, Order = 146,
    Description = "Native plan execution and goal scheduling mechanics.")]
internal sealed class PlanningBindings : ScopedBindings<string, PlanHost>
{
    private readonly Dictionary<string, int> _planIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _plannerIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, PlannerHost>> _planners = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _utilityIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, UtilityHost>> _utilities = new(StringComparer.Ordinal);
    private sealed class RegisteredCapability
    {
        internal JsValue Defaults = JsValue.Undefined;
        internal JsCallback Describe = null!;
    }
    private readonly Dictionary<string, Dictionary<string, RegisteredCapability>> _capabilities = new(StringComparer.Ordinal);

    public PlanningBindings(JsBindingContext context) : base(context)
    {
    }

    [JsBinding("capabilityRegister", Scoped = true, Description = "Registers a plugin-scoped capability with a parameter-sensitive description callback.")]
    public void CapabilityRegister(string plugin, string id, JsValue defaults, JsCallback describe)
    {
        if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("planning: capability id is required.");
        if (!_capabilities.TryGetValue(plugin, out var capabilities))
            _capabilities[plugin] = capabilities = new Dictionary<string, RegisteredCapability>(StringComparer.Ordinal);
        if (capabilities.ContainsKey(id)) throw new InvalidOperationException("planning: capability already registered: " + id);
        // Validate that defaults can cross the native boundary at registration time.
        JsPlain.From(defaults);
        capabilities.Add(id, new RegisteredCapability { Defaults = defaults, Describe = describe });
    }

    [JsBinding("capabilityUnregister", Scoped = true, Description = "Unregisters one plugin-scoped capability.")]
    public bool CapabilityUnregister(string plugin, string id) =>
        _capabilities.TryGetValue(plugin, out var capabilities) && capabilities.Remove(id);

    [JsBinding("generatePlan", Scoped = true, ReturnKind = JsReturnKind.Native,
        Returns = "{ name: string; status: string; reason: string | null; steps: { name: string; action: string; params: unknown; inferred: boolean; requestIndex: number }[]; projected: Record<string, number>; cost: number; searchLimited: boolean }",
        Description = "Expands requested registered capabilities against an initial resource snapshot without performing actions.")]
    public JsValue GeneratePlan(string plugin, string name, JsValue steps, JsValue initial, JsValue view) =>
        GeneratePlanInternal(plugin, name, steps, initial, view, null);

    private JsValue GeneratePlanInternal(string plugin, string name, JsValue steps, JsValue initial, JsValue view, HashSet<string>? excluded)
    {
        if (!steps.IsArray()) throw new ArgumentException("planning: requested steps must be an array.");
        if (steps.AsArray().Length > 128) throw new ArgumentException("planning: at most 128 requested steps are allowed.");
        if (!_capabilities.TryGetValue(plugin, out var capabilities)) capabilities = new Dictionary<string, RegisteredCapability>(StringComparer.Ordinal);
        var providers = new List<CapabilityDefinition>();
        foreach (var pair in capabilities)
        {
            if (excluded != null && excluded.Contains(pair.Key)) continue;
            var provider = DescribeCapability(pair.Key, pair.Value, pair.Value.Defaults, view);
            if (provider != null) providers.Add(provider);
        }
        var requests = new List<CapabilityRequest>();
        var array = steps.AsArray();
        for (var index = 0; index < (int)array.Length; index++)
        {
            if (array.Get(index) is not ObjectInstance step || !step.Get("action").IsString())
                throw new ArgumentException("planning: each requested step needs an action id.");
            var action = step.Get("action").AsString();
            if (!capabilities.TryGetValue(action, out var entry)) throw new ArgumentException("planning: unknown capability " + action);
            var parameters = step.Get("params");
            if (parameters.IsUndefined()) parameters = entry.Defaults;
            var description = DescribeCapability(action, entry, parameters, view);
            if (description == null)
                return JsPlain.FromPlain(Engine, new Dictionary<string, object?>
                {
                    ["name"] = name, ["status"] = "blocked", ["reason"] = "unavailable:" + action,
                    ["steps"] = new List<object?>(), ["projected"] = ReadAmounts(initial).ToDictionary(pair => pair.Key, pair => (object?)pair.Value),
                    ["cost"] = 0d, ["searchLimited"] = false
                });
            requests.Add(new CapabilityRequest
            {
                Name = step.Get("name").IsString() ? step.Get("name").AsString() : action,
                Capability = description,
                Parameters = JsPlain.From(parameters)
            });
        }
        var result = CapabilityPlanner.Generate(name, requests, providers, ReadAmounts(initial));
        var resultSteps = result.Steps.Select(step => (object?)new Dictionary<string, object?>
        {
            ["name"] = step.Name, ["action"] = step.Action, ["params"] = step.Parameters,
            ["inferred"] = step.Inferred, ["requestIndex"] = step.RequestIndex
        }).ToList();
        return JsPlain.FromPlain(Engine, new Dictionary<string, object?>
        {
            ["name"] = result.Name, ["status"] = result.Status, ["reason"] = result.Reason,
            ["steps"] = resultSteps, ["projected"] = result.Projected.ToDictionary(pair => pair.Key, pair => (object?)pair.Value),
            ["cost"] = result.Cost, ["searchLimited"] = result.SearchLimited
        });
    }

    private CapabilityDefinition? DescribeCapability(string id, RegisteredCapability entry, JsValue parameters, JsValue view)
    {
        if (entry.Describe.Invoke(parameters, view) is not ObjectInstance description)
            throw new ArgumentException("planning: capability description must be an object: " + id);
        var available = description.Get("available");
        if (available.IsBoolean() && !available.AsBoolean()) return null;
        var cost = description.Get("cost");
        if (!cost.IsUndefined() && !cost.IsNull() && !cost.IsNumber()) throw new ArgumentException("planning: capability cost must be numeric.");
        var uses = description.Get("maxUses");
        if (!uses.IsUndefined() && !uses.IsNull() && (!uses.IsNumber() || !double.IsFinite(uses.AsNumber()) || uses.AsNumber() < 0 || uses.AsNumber() != Math.Floor(uses.AsNumber()) || uses.AsNumber() > int.MaxValue))
            throw new ArgumentException("planning: maxUses must be a nonnegative integer.");
        return new CapabilityDefinition
        {
            Id = id, Parameters = JsPlain.From(parameters),
            Requires = ReadAmounts(description.Get("requires")), Consumes = ReadAmounts(description.Get("consumes")),
            Provides = ReadAmounts(description.Get("provides")), Cost = cost.IsNumber() ? cost.AsNumber() : 1,
            MaxUses = uses.IsNumber() ? (int)uses.AsNumber() : null
        };
    }

    private static Dictionary<string, double> ReadAmounts(JsValue value)
    {
        var result = new Dictionary<string, double>(StringComparer.Ordinal);
        if (value.IsUndefined() || value.IsNull()) return result;
        if (value is not ObjectInstance obj || value.IsArray()) throw new ArgumentException("planning: quantities must be an object.");
        foreach (var key in obj.GetOwnPropertyKeys(Jint.Runtime.Types.String))
        {
            var amount = obj.Get(key.ToString());
            if (!amount.IsNumber()) throw new ArgumentException("planning: quantity must be numeric: " + key);
            result[key.ToString()] = amount.AsNumber();
        }
        return result;
    }

    [JsBinding("planConfigureGenerated", Scoped = true, Description = "Enables bounded generated-plan revalidation and recovery with an authoritative resource snapshot callback.")]
    public void PlanConfigureGenerated(string plugin, string planId, JsValue request, JsValue generatedSteps, JsCallback snapshot)
    {
        var plan = Require(plugin, planId, "planning: plan");
        if (plan.Status != "idle") throw new InvalidOperationException("planning: generated plan must be configured before execution.");
        if (request is not ObjectInstance input || !input.Get("steps").IsArray() || !generatedSteps.IsArray())
            throw new ArgumentException("planning: generated request and steps are required.");
        var controller = new GeneratedController(this, plugin, plan, input, generatedSteps, snapshot);
        plan.BeforeStep = controller.BeforeStep;
        plan.CompletedStep = controller.CompletedStep;
        plan.RecoverFailure = controller.RecoverFailure;
    }

    private sealed class GeneratedController
    {
        private readonly PlanningBindings _binding;
        private readonly string _plugin;
        private readonly PlanHost _plan;
        private readonly ObjectInstance _request;
        private readonly JsCallback _snapshot;
        private readonly HashSet<string> _excluded = new(StringComparer.Ordinal);
        private JsValue _steps;
        private int _completed;
        private int _attempts;

        internal GeneratedController(PlanningBindings binding, string plugin, PlanHost plan, ObjectInstance request, JsValue steps, JsCallback snapshot)
        { _binding = binding; _plugin = plugin; _plan = plan; _request = request; _steps = steps; _snapshot = snapshot; }

        internal void CompletedStep(int index)
        {
            if (GetStep(index) is not ObjectInstance step) return;
            var inferred = step.Get("inferred");
            var requestIndex = step.Get("requestIndex");
            if (inferred.IsBoolean() && !inferred.AsBoolean() && requestIndex.IsNumber())
                _completed = Math.Max(_completed, (int)requestIndex.AsNumber() + 1);
        }

        internal bool BeforeStep(int index, JsValue view, double now)
        {
            if (GetStep(index) is not ObjectInstance step) return true;
            var action = step.Get("action");
            if (!action.IsString() || !_binding._capabilities.TryGetValue(_plugin, out var capabilities) ||
                !capabilities.TryGetValue(action.AsString(), out var registered))
                return Replan(view, now);
            var description = _binding.DescribeCapability(action.AsString(), registered, step.Get("params"), view);
            if (description == null) return Replan(view, now);
            var actual = ReadAmounts(_snapshot.Invoke(view));
            foreach (var id in description.Requires.Keys.Union(description.Consumes.Keys))
            {
                description.Requires.TryGetValue(id, out var required);
                description.Consumes.TryGetValue(id, out var consumed);
                actual.TryGetValue(id, out var available);
                if (available + 1e-9 < required + consumed) return Replan(view, now);
            }
            return true;
        }

        internal bool RecoverFailure(int index, string reason, JsValue view, double now)
        {
            if (GetStep(index) is ObjectInstance step && step.Get("inferred").IsBoolean() && step.Get("inferred").AsBoolean() && step.Get("action").IsString())
                _excluded.Add(step.Get("action").AsString());
            return Replan(view, now);
        }

        private ObjectInstance? GetStep(int index) => _steps.IsArray() && index >= 0 && index < (int)_steps.AsArray().Length
            ? _steps.AsArray().Get(index) as ObjectInstance : null;

        private bool Replan(JsValue view, double now)
        {
            if (++_attempts > 3) return false;
            var source = _request.Get("steps").AsArray();
            var remaining = new List<JsValue?>();
            for (var i = _completed; i < (int)source.Length; i++) remaining.Add(source.Get(i));
            var name = _request.Get("name").IsString() ? _request.Get("name").AsString() : "plan";
            var generated = _binding.GeneratePlanInternal(_plugin, name, JsPayload.Array(_binding.Engine, remaining), _snapshot.Invoke(view), view, _excluded);
            if (generated is not ObjectInstance result || !result.Get("status").IsString() || result.Get("status").AsString() != "ready" || !result.Get("steps").IsArray()) return false;
            var steps = result.Get("steps").AsArray();
            var metadata = new List<JsValue?>();
            var executable = new List<JsValue?>();
            for (var i = 0; i < (int)steps.Length; i++)
            {
                if (steps.Get(i) is not ObjectInstance step) return false;
                var index = step.Get("requestIndex");
                var action = step.Get("action");
                var parameters = step.Get("params");
                metadata.Add(JsPayload.Object(_binding.Engine).Set("name", step.Get("name")).Set("action", action).Set("params", parameters)
                    .Set("inferred", step.Get("inferred")).Set("requestIndex", index.AsNumber() + _completed).Build());
                executable.Add(JsPayload.Object(_binding.Engine).Set("action", action).Set("config", parameters).Build());
            }
            _steps = JsPayload.Array(_binding.Engine, metadata);
            _plan.ReplaceSteps(JsPayload.Array(_binding.Engine, executable), now);
            return true;
        }
    }

    [JsBinding("planCreate", Scoped = true,
        Description = "Creates a native plan. Steps are advanced by planTick; dispatch handles non-native steps.")]
    public string PlanCreate(string plugin, JsValue actor, JsValue steps, JsValue options, JsCallback dispatch)
    {
        if (!steps.IsArray())
        {
            throw new ArgumentException("planning.planCreate: steps must be an array.");
        }

        var id = "plan" + Next(_planIds, plugin);
        var plan = new PlanHost(
            plugin,
            id,
            actor,
            steps,
            PlanOptionsData.Parse(options),
            dispatch,
            new Dictionary<string, object?>(StringComparer.Ordinal));
        For(plugin)[id] = plan;
        return id;
    }

    [JsBinding("planTick", Scoped = true, ReturnKind = JsReturnKind.Native, Returns = "PlanTickResult",
        Description = "Advances a plan and returns its current status, reason and step index.")]
    public JsValue PlanTick(string plugin, string id, JsValue view, double now)
    {
        var plan = Require(plugin, id, "planning: plan");
        plan.Tick(view, now);
        return plan.Snapshot();
    }

    [JsBinding("planStatus", Scoped = true, Description = "Current plan status.")]
    public string PlanStatus(string plugin, string id) =>
        Require(plugin, id, "planning: plan").Status;

    [JsBinding("planReason", Scoped = true, Returns = "string | null",
        Description = "Terminal plan reason, or null.")]
    public string? PlanReason(string plugin, string id) =>
        Require(plugin, id, "planning: plan").Reason;

    [JsBinding("planStepIndex", Scoped = true, Description = "Zero-based step index.")]
    public double PlanStepIndex(string plugin, string id) =>
        Require(plugin, id, "planning: plan").StepIndex;

    [JsBinding("planCancel", Scoped = true, Description = "Cancels a running plan; terminal plans are unchanged.")]
    public void PlanCancel(string plugin, string id, [JsNullable] string? reason) =>
        Require(plugin, id, "planning: plan").Cancel(reason);

    [JsBinding("planRelease", Scoped = true, Description = "Cancels and drops a plan.")]
    public bool PlanRelease(string plugin, string id)
    {
        if (!Remove(plugin, id, out var plan))
        {
            return false;
        }

        plan.Cancel("released");
        return true;
    }

    [JsBinding("plannerCreate", Scoped = true,
        Description = "Creates a host-owned goal scheduler. Goal callbacks cross through dispatch.")]
    public string PlannerCreate(string plugin, JsValue actor, JsValue options, JsCallback dispatch)
    {
        var id = "planner" + Next(_plannerIds, plugin);
        var planner = new PlannerHost(
            plugin,
            id,
            actor,
            PlannerOptionsData.Parse(options),
            dispatch,
            behaviours: Context.Behaviours);
        Planners(plugin)[id] = planner;
        return id;
    }

    [JsBinding("plannerSetGoals", Scoped = true,
        Description = "Replaces goal metadata. Goal callbacks remain in JS and are addressed by id.")]
    public void PlannerSetGoals(string plugin, string id, JsValue goals)
    {
        var planner = RequirePlanner(plugin, id);
        if (!goals.IsArray())
        {
            throw new ArgumentException("planning.plannerSetGoals: goals must be an array.");
        }

        var parsed = new List<GoalMeta>();
        var array = goals.AsArray();
        for (var index = 0; index < (int)array.Length; index++)
        {
            if (array.Get(index) is not ObjectInstance goal)
            {
                throw new ArgumentException("planning.plannerSetGoals: every goal must be an object.");
            }

            parsed.Add(ParseGoal(goal));
        }

        planner.SetGoals(parsed);
    }

    [JsBinding("plannerTick", Scoped = true, Returns = "string | null",
        Description = "Selects, preempts and ticks the active goal. Returns the active goal id or null.")]
    public string? PlannerTick(string plugin, string id, JsValue view, double now) =>
        RequirePlanner(plugin, id).Tick(view, now);

    [JsBinding("plannerCandidates", Scoped = true, ReturnKind = JsReturnKind.Native,
        Returns = "{ goal: string; score: number }[]",
        Description = "Eligible, non-cooled goals with their current scores. Does not mutate selection.")]
    public JsValue PlannerCandidates(string plugin, string id, JsValue view, double now)
    {
        var planner = RequirePlanner(plugin, id);
        return JsPayload.Array(
            Engine,
            planner.Candidates(view, now).Select(candidate => (JsValue?)JsPayload.Object(Engine)
                .Set("goal", candidate.Id)
                .Set("score", candidate.Score)
                .Build()));
    }

    [JsBinding("plannerRequest", Scoped = true,
        Description = "Forces a known goal on the next eligible tick until an absolute clock value.")]
    public void PlannerRequest(string plugin, string id, string goalId, double until) =>
        RequirePlanner(plugin, id).Request(goalId, until);

    [JsBinding("plannerSetPlan", Scoped = true,
        Description = "Associates the active goal with a plan created by planCreate; null clears it.")]
    public void PlannerSetPlan(string plugin, string id, [JsNullable] string? planId)
    {
        var planner = RequirePlanner(plugin, id);
        if (planId == null)
        {
            planner.SetPlan(null, null);
            return;
        }

        var plan = Require(plugin, planId, "planning: plan");
        planner.SetPlan(planId, plan);
    }

    [JsBinding("plannerSubmitPlan", Scoped = true, Description = "Schedules a new plan through the goal scheduler.")]
    public void PlannerSubmitPlan(string plugin, string id, string planId) =>
        RequirePlanner(plugin, id).SubmitPlan(planId, Require(plugin, planId, "planning: plan"));

    [JsBinding("utilityCreate", Scoped = true,
        Description = "Creates a host-owned utility policy over the same goal scheduler.")]
    public string UtilityCreate(string plugin, JsValue actor, JsValue options, JsCallback dispatch)
    {
        var id = "utility" + Next(_utilityIds, plugin);
        var utility = new UtilityHost(plugin, id, actor, options, dispatch, Context.Behaviours);
        Utilities(plugin)[id] = utility;
        return id;
    }

    [JsBinding("utilitySetGoals", Scoped = true,
        Description = "Replaces utility goal metadata. Descriptions and rules stay in JS callbacks.")]
    public void UtilitySetGoals(string plugin, string id, JsValue goals)
    {
        var utility = RequireUtility(plugin, id);
        if (!goals.IsArray())
        {
            throw new ArgumentException("planning.utilitySetGoals: goals must be an array.");
        }

        var parsed = new List<GoalMeta>();
        var array = goals.AsArray();
        for (var index = 0; index < (int)array.Length; index++)
        {
            if (array.Get(index) is not ObjectInstance goal)
            {
                throw new ArgumentException("planning.utilitySetGoals: every goal must be an object.");
            }

            parsed.Add(ParseGoal(goal));
        }

        utility.SetGoals(parsed);
    }

    [JsBinding("utilityTick", Scoped = true, Returns = "string | null",
        Description = "Selects, preempts and ticks the active utility goal.")]
    public string? UtilityTick(string plugin, string id, JsValue view, double now) =>
        RequireUtility(plugin, id).Tick(view, now);

    [JsBinding("utilityAvailable", Scoped = true, ReturnKind = JsReturnKind.Native,
        Returns = "{ goal: string; score: number }[]",
        Description = "Goals whose current prerequisites are satisfied.")]
    public JsValue UtilityAvailable(string plugin, string id, JsValue view, double now)
    {
        var utility = RequireUtility(plugin, id);
        return JsPayload.Array(
            Engine,
            utility.Available(view, now).Select(candidate => (JsValue?)JsPayload.Object(Engine)
                .Set("goal", candidate.Id)
                .Set("score", candidate.Score)
                .Build()));
    }

    [JsBinding("utilityStats", Scoped = true, ReturnKind = JsReturnKind.Native,
        Returns = "Record<string, number>",
        Description = "Normalized utility stats.")]
    public JsValue UtilityStats(string plugin, string id) =>
        JsPlain.FromPlain(Engine, RequireUtility(plugin, id).Stats());

    [JsBinding("utilityLastOutcome", Scoped = true, ReturnKind = JsReturnKind.Native,
        Returns = "Record<string, unknown> | null",
        Description = "The latest settled feedback context, or null.")]
    public JsValue UtilityLastOutcome(string plugin, string id) =>
        RequireUtility(plugin, id).LastOutcome();

    [JsBinding("utilitySetStats", Scoped = true,
        Description = "Merges partial stats, clamps them and saves through the plugin callback.")]
    public void UtilitySetStats(string plugin, string id, JsValue stats) =>
        RequireUtility(plugin, id).SetStats(stats);

    [JsBinding("utilityRecord", Scoped = true,
        Description = "Records an observation while a utility goal is active.")]
    public bool UtilityRecord(string plugin, string id, string name, JsValue data, JsValue view) =>
        RequireUtility(plugin, id).Record(name, data, view);

    [JsBinding("utilityRequest", Scoped = true,
        Description = "Forces a known utility goal until an absolute clock value.")]
    public void UtilityRequest(string plugin, string id, string goalId, double until) =>
        RequireUtility(plugin, id).Request(goalId, until);

    [JsBinding("utilitySetPlan", Scoped = true,
        Description = "Associates the active utility goal with a native plan; null clears it.")]
    public void UtilitySetPlan(string plugin, string id, [JsNullable] string? planId)
    {
        var utility = RequireUtility(plugin, id);
        if (planId == null)
        {
            utility.SetPlan(null, null);
            return;
        }

        utility.SetPlan(planId, Require(plugin, planId, "planning: plan"));
    }

    [JsBinding("utilitySubmitPlan", Scoped = true, Description = "Schedules a new plan through the utility goal scheduler.")]
    public void UtilitySubmitPlan(string plugin, string id, string planId) =>
        RequireUtility(plugin, id).Planner.SubmitPlan(planId, Require(plugin, planId, "planning: plan"));

    [JsBinding("utilityCurrent", Scoped = true, Returns = "string | null",
        Description = "The active utility goal id, or null.")]
    public string? UtilityCurrent(string plugin, string id) =>
        RequireUtility(plugin, id).Planner.ActiveGoal;

    [JsBinding("utilityCurrentElapsedMs", Scoped = true,
        Description = "Milliseconds the active utility goal has been running.")]
    public double UtilityCurrentElapsedMs(string plugin, string id) =>
        RequireUtility(plugin, id).Planner.ActiveElapsedMs;

    [JsBinding("utilityReset", Scoped = true,
        Description = "Drops active state, plan, prerequisites and cooldowns.")]
    public void UtilityReset(string plugin, string id) =>
        RequireUtility(plugin, id).Reset();

    [JsBinding("utilityDispose", Scoped = true, Description = "Releases a utility host and its active plan.")]
    public bool UtilityDispose(string plugin, string id)
    {
        if (!_utilities.TryGetValue(plugin, out var utilities) || !utilities.Remove(id, out var utility))
        {
            return false;
        }

        utility.Dispose();
        return true;
    }

    [JsBinding("behaviourCompile", Scoped = true,
        Description = "Compiles a shared behaviour tree for planning goals; returns a tree id.")]
    public string BehaviourCompile(string plugin, string yaml, JsValue options) =>
        Context.Behaviours.Compile(plugin, yaml, options);

    [JsBinding("behaviourLoad", Scoped = true,
        Description = "Compiles a behaviour YAML file confined to this plugin's folder.")]
    public string BehaviourLoad(string plugin, string relativePath, JsValue options)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new ArgumentException("planning.behaviourLoad: path is required.");
        }

        var root = Path.GetFullPath(Context.PluginDirectoryFor(plugin));
        var path = Path.GetFullPath(Path.Combine(root, relativePath));
        var prefix = root.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
            ? root
            : root + Path.DirectorySeparatorChar;
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("planning.behaviourLoad: path escapes the plugin folder.");
        }

        return Context.Behaviours.Compile(plugin, File.ReadAllText(path), options);
    }

    [JsBinding("plannerCurrent", Scoped = true, Returns = "string | null",
        Description = "The active goal id, or null.")]
    public string? PlannerCurrent(string plugin, string id) =>
        RequirePlanner(plugin, id).ActiveGoal;

    [JsBinding("plannerCurrentElapsedMs", Scoped = true,
        Description = "Milliseconds the active goal has been running.")]
    public double PlannerCurrentElapsedMs(string plugin, string id) =>
        RequirePlanner(plugin, id).ActiveElapsedMs;

    [JsBinding("plannerReset", Scoped = true, Description = "Drops active state, plan and cooldowns; goals stay installed.")]
    public void PlannerReset(string plugin, string id) =>
        RequirePlanner(plugin, id).Reset();

    [JsBinding("plannerDispose", Scoped = true, Description = "Releases a planner and its active plan.")]
    public bool PlannerDispose(string plugin, string id)
    {
        if (!_planners.TryGetValue(plugin, out var planners) || !planners.Remove(id, out var planner))
        {
            return false;
        }

        planner.Dispose();
        return true;
    }

    private UtilityHost RequireUtility(string plugin, string id)
    {
        if (_utilities.TryGetValue(plugin, out var utilities) && utilities.TryGetValue(id, out var utility))
        {
            return utility;
        }

        throw new InvalidOperationException($"planning: utility {id} does not exist for plugin '{plugin}'.");
    }

    private Dictionary<string, UtilityHost> Utilities(string plugin)
    {
        if (!_utilities.TryGetValue(plugin, out var utilities))
        {
            utilities = new Dictionary<string, UtilityHost>(StringComparer.Ordinal);
            _utilities[plugin] = utilities;
        }

        return utilities;
    }

    private PlannerHost RequirePlanner(string plugin, string id)
    {
        if (_planners.TryGetValue(plugin, out var planners) && planners.TryGetValue(id, out var planner))
        {
            return planner;
        }

        throw new InvalidOperationException($"planning: planner {id} does not exist for plugin '{plugin}'.");
    }

    private Dictionary<string, PlannerHost> Planners(string plugin)
    {
        if (!_planners.TryGetValue(plugin, out var planners))
        {
            planners = new Dictionary<string, PlannerHost>(StringComparer.Ordinal);
            _planners[plugin] = planners;
        }

        return planners;
    }

    private GoalMeta ParseGoal(ObjectInstance value)
    {
        var id = value.Get("id");
        if (!id.IsString() || string.IsNullOrWhiteSpace(id.AsString()))
        {
            throw new ArgumentException("planning.plannerSetGoals: goal id must be a non-empty string.");
        }

        var goal = new GoalMeta
        {
            Id = id.AsString(),
            CooldownMs = ReadNumber(value, "cooldownMs") ?? 0,
            Hysteresis = ReadNumber(value, "hysteresis") ?? 0,
            CommitMs = ReadNumber(value, "commitMs") ?? 0
        };

        var urgent = value.Get("urgent");
        goal.Urgent = urgent.IsBoolean() && urgent.AsBoolean();
        var hasTick = value.Get("hasTick");
        goal.HasTick = (hasTick.IsBoolean() && hasTick.AsBoolean()) || value.Get("tick") is Function;

        if (value.Get("behaviour") is ObjectInstance behaviour)
        {
            var tree = behaviour.Get("tree");
            if (tree.IsString())
            {
                goal.BehaviourTree = tree.AsString();
            }

            goal.BehaviourAction = Callback(behaviour, "action", "planning: behaviour action");
            goal.BehaviourCondition = Callback(behaviour, "condition", "planning: behaviour condition");
            goal.BehaviourExec = Callback(behaviour, "exec", "planning: behaviour exec");
            goal.BehaviourRandom = Callback(behaviour, "random", "planning: behaviour random");
            var state = behaviour.Get("state");
            if (state is Function stateFactory)
            {
                goal.BehaviourStateFactory = new JsCallback(Engine, stateFactory, "planning: behaviour state");
            }
            else
            {
                goal.BehaviourState = state;
            }

            var jumps = behaviour.Get("maxJumpsPerTick");
            if (jumps.IsNumber())
            {
                goal.BehaviourJumps = (int)Math.Clamp(jumps.AsNumber(), 1, 10000);
            }
        }

        return goal;
    }

    private JsCallback? Callback(ObjectInstance options, string name, string label)
    {
        var value = options.Get(name);
        if (value.IsUndefined() || value.IsNull())
        {
            return null;
        }

        return value is Function function
            ? new JsCallback(Engine, function, label)
            : throw new ArgumentException($"{label} must be a function.");
    }

    private static double? ReadNumber(ObjectInstance value, string name)
    {
        var number = value.Get(name);
        if (number.IsUndefined() || number.IsNull())
        {
            return null;
        }

        if (!number.IsNumber())
        {
            throw new ArgumentException($"planning: goal field '{name}' must be a number.");
        }

        var result = number.AsNumber();
        return double.IsNaN(result) || double.IsInfinity(result) ? null : result;
    }

    protected override void OnRelease(PlanHost value) => value.Cancel("plugin-released");

    public override void Release(string plugin)
    {
        if (_planners.Remove(plugin, out var planners))
        {
            foreach (var planner in planners.Values)
            {
                planner.Dispose();
            }
        }

        if (_utilities.Remove(plugin, out var utilities))
        {
            foreach (var utility in utilities.Values)
            {
                utility.Dispose();
            }
        }

        base.Release(plugin);
        _capabilities.Remove(plugin);
        _planIds.Remove(plugin);
        _plannerIds.Remove(plugin);
        _utilityIds.Remove(plugin);
    }

    private static int Next(Dictionary<string, int> counters, string plugin)
    {
        counters.TryGetValue(plugin, out var value);
        value++;
        counters[plugin] = value;
        return value;
    }
}
