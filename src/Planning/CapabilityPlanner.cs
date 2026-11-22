using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ValheimJS.Planning;

/// <summary>One concrete execution of a capability. Maps use stable resource identifiers.</summary>
internal sealed class CapabilityDefinition
{
    internal string Id { get; set; } = "";
    internal Dictionary<string, double> Requires { get; set; } = new(StringComparer.Ordinal);
    internal Dictionary<string, double> Consumes { get; set; } = new(StringComparer.Ordinal);
    internal Dictionary<string, double> Provides { get; set; } = new(StringComparer.Ordinal);
    internal double Cost { get; set; } = 1;
    /// <summary>Optional limit across the complete generated plan, including requested steps.</summary>
    internal int? MaxUses { get; set; }
    internal object? Parameters { get; set; }
}

internal sealed class CapabilityRequest
{
    internal string Name { get; set; } = "";
    internal CapabilityDefinition Capability { get; set; } = new();
    internal object? Parameters { get; set; }
}

internal sealed class GeneratedPlanStep
{
    internal string Name { get; set; } = "";
    internal string Action { get; set; } = "";
    internal object? Parameters { get; set; }
    internal bool Inferred { get; set; }
    internal int RequestIndex { get; set; }
}

internal sealed class GeneratedPlan
{
    internal string Name { get; set; } = "";
    internal string Status { get; set; } = "blocked";
    internal string? Reason { get; set; }
    internal List<GeneratedPlanStep> Steps { get; set; } = new();
    internal Dictionary<string, double> Projected { get; set; } = new(StringComparer.Ordinal);
    internal double Cost { get; set; }
    /// <summary>True when search reached a limit; a found route might not be the cheapest.</summary>
    internal bool SearchLimited { get; set; }
}

/// <summary>
/// Bounded search over concrete capability effects. Planning never performs game actions.
/// Resource amounts describe one execution; providers may be repeated to cover a shortage.
/// </summary>
internal static class CapabilityPlanner
{
    internal static GeneratedPlan Generate(string name, IReadOnlyList<CapabilityRequest> requested,
        IReadOnlyList<CapabilityDefinition> providers, IReadOnlyDictionary<string, double> initial,
        int maxSteps = 128, int maxNodes = 10000)
    {
        if (requested == null || providers == null || initial == null) throw new ArgumentNullException();
        if (maxSteps < 1 || maxNodes < 1) throw new ArgumentOutOfRangeException(nameof(maxSteps));
        if (requested.Count > Math.Min(maxSteps, 128))
            return new GeneratedPlan { Name = name ?? "", Status = "limit", Reason = "too-many-requested-steps", SearchLimited = true, Projected = new Dictionary<string, double>(initial, StringComparer.Ordinal) };
        foreach (var pair in initial) ValidateAmount(pair.Key, pair.Value);
        foreach (var provider in providers) Validate(provider);
        foreach (var request in requested) Validate(request.Capability);
        var search = new Search(providers, maxSteps, maxNodes);
        var start = new Candidate { State = new Dictionary<string, double>(initial, StringComparer.Ordinal) };
        var best = search.FindRequested(requested, 0, start);
        return new GeneratedPlan
        {
            Name = name ?? "",
            Status = best != null ? "ready" : search.Limited ? "limit" : "blocked",
            Reason = best == null ? search.Reason ?? "no-plan" : null,
            Steps = best?.Steps ?? new List<GeneratedPlanStep>(),
            Projected = best?.State ?? new Dictionary<string, double>(initial, StringComparer.Ordinal),
            Cost = best?.Cost ?? 0,
            SearchLimited = search.Limited
        };
    }

    private static void Validate(CapabilityDefinition capability)
    {
        if (capability == null || string.IsNullOrWhiteSpace(capability.Id)) throw new ArgumentException("capability id is required");
        if (double.IsNaN(capability.Cost) || double.IsInfinity(capability.Cost) || capability.Cost < 0) throw new ArgumentException("capability cost must be finite and nonnegative");
        if (capability.MaxUses < 0) throw new ArgumentException("capability maxUses must be nonnegative");
        foreach (var map in new[] { capability.Requires, capability.Consumes, capability.Provides })
        {
            if (map == null) throw new ArgumentException("capability effects must be maps");
            foreach (var pair in map) ValidateAmount(pair.Key, pair.Value);
        }
    }

    private static void ValidateAmount(string key, double value)
    {
        if (string.IsNullOrWhiteSpace(key) || double.IsNaN(value) || double.IsInfinity(value) || value < 0)
            throw new ArgumentException("resource quantities must have nonempty names and finite nonnegative values");
    }

    private sealed class Candidate
    {
        internal Dictionary<string, double> State = new(StringComparer.Ordinal);
        internal List<GeneratedPlanStep> Steps = new();
        internal Dictionary<string, int> Uses = new(StringComparer.Ordinal);
        internal double Cost;
        internal Candidate Copy() => new() { State = new Dictionary<string, double>(State, StringComparer.Ordinal), Steps = new List<GeneratedPlanStep>(Steps), Uses = new Dictionary<string, int>(Uses, StringComparer.Ordinal), Cost = Cost };
    }

    private sealed class Search
    {
        private const double Epsilon = 0.000000001;
        private readonly IReadOnlyList<CapabilityDefinition> _providers;
        private readonly int _maxSteps;
        private readonly int _maxNodes;
        private int _nodes;
        private bool _exhausted;
        private double _bestCompleteCost = double.PositiveInfinity;
        private readonly Dictionary<string, List<(double Cost, int Steps)>> _visited = new(StringComparer.Ordinal);
        private readonly Dictionary<CapabilityDefinition, int> _capabilityIds = new();
        private readonly HashSet<string> _limitedIds;
        internal bool Limited;
        internal string? Reason;

        internal Search(IReadOnlyList<CapabilityDefinition> providers, int maxSteps, int maxNodes)
        {
            _providers = providers;
            _maxSteps = maxSteps;
            _maxNodes = maxNodes;
            _limitedIds = new HashSet<string>(providers.Where(provider => provider.MaxUses.HasValue).Select(provider => provider.Id), StringComparer.Ordinal);
        }

        internal Candidate? FindRequested(IReadOnlyList<CapabilityRequest> requested, int index, Candidate input)
        {
            if (!Visit(input)) return null;
            if (index == requested.Count)
            {
                _bestCompleteCost = Math.Min(_bestCompleteCost, input.Cost);
                return input;
            }
            var request = requested[index];
            Candidate? best = null;
            foreach (var candidate in Expand(request.Capability, request.Name, request.Parameters, false, index, input, new HashSet<string>(StringComparer.Ordinal)))
            {
                var completed = FindRequested(requested, index + 1, candidate);
                if (completed != null && (best == null || completed.Cost < best.Cost)) best = completed;
                if (_exhausted) break;
            }
            return best;
        }

        private IEnumerable<Candidate> Expand(CapabilityDefinition capability, string name, object? parameters,
            bool inferred, int requestIndex, Candidate input, HashSet<string> ancestors)
        {
            if (!Visit(input)) yield break;
            if (capability.MaxUses.HasValue && input.Uses.GetValueOrDefault(capability.Id) >= capability.MaxUses.Value)
            { Reason ??= "provider-exhausted:" + capability.Id; yield break; }
            if (ancestors.Contains(capability.Id)) { Reason ??= "dependency-cycle:" + capability.Id; yield break; }
            var path = new HashSet<string>(ancestors, StringComparer.Ordinal) { capability.Id };
            foreach (var ready in Satisfy(capability, input, requestIndex, path))
            {
                if (ready.Steps.Count >= _maxSteps) { Limited = true; yield break; }
                var next = ready.Copy();
                foreach (var consumed in capability.Consumes)
                    next.State[consumed.Key] = Amount(next.State, consumed.Key) - consumed.Value;
                foreach (var produced in capability.Provides)
                    next.State[produced.Key] = Amount(next.State, produced.Key) + produced.Value;
                if (capability.MaxUses.HasValue || _limitedIds.Contains(capability.Id))
                    next.Uses[capability.Id] = next.Uses.GetValueOrDefault(capability.Id) + 1;
                next.Cost += capability.Cost;
                next.Steps.Add(new GeneratedPlanStep { Name = string.IsNullOrEmpty(name) ? capability.Id : name, Action = capability.Id, Parameters = parameters, Inferred = inferred, RequestIndex = requestIndex });
                yield return next;
            }
        }

        private IEnumerable<Candidate> Satisfy(CapabilityDefinition capability, Candidate input, int requestIndex, HashSet<string> ancestors)
        {
            if (!Visit(input)) yield break;
            var signature = Signature(capability, input, requestIndex, ancestors);
            if (!_visited.TryGetValue(signature, out var known)) _visited[signature] = known = new List<(double, int)>();
            if (known.Any(item => item.Cost <= input.Cost && item.Steps <= input.Steps.Count)) yield break;
            known.RemoveAll(item => item.Cost >= input.Cost && item.Steps >= input.Steps.Count);
            known.Add((input.Cost, input.Steps.Count));
            // Required items must remain after this action's consumption.
            var names = capability.Requires.Keys.Concat(capability.Consumes.Keys).Distinct(StringComparer.Ordinal).OrderBy(key => key, StringComparer.Ordinal);
            string? missing = null;
            foreach (var key in names)
            {
                var needed = Amount(capability.Requires, key) + Amount(capability.Consumes, key);
                if (Amount(input.State, key) + Epsilon < needed) { missing = key; break; }
            }
            if (missing == null) { yield return input; yield break; }
            var alternatives = _providers.Where(p => Amount(p.Provides, missing) > Epsilon && !ancestors.Contains(p.Id) &&
                    (!p.MaxUses.HasValue || input.Uses.GetValueOrDefault(p.Id) < p.MaxUses.Value))
                .OrderBy(p => p.Cost / Amount(p.Provides, missing)).ThenBy(p => p.Id, StringComparer.Ordinal).ToArray();
            if (alternatives.Length == 0) { Reason ??= "missing:" + missing; yield break; }
            foreach (var provider in alternatives)
            {
                foreach (var provided in Expand(provider, provider.Id, provider.Parameters, true, requestIndex, input, ancestors))
                {
                    // A provider which uses as much as it supplies cannot make progress.
                    if (Amount(provided.State, missing) <= Amount(input.State, missing) + Epsilon) continue;
                    foreach (var result in Satisfy(capability, provided, requestIndex, ancestors)) yield return result;
                    if (_exhausted) yield break;
                }
                if (_exhausted) yield break;
            }
        }

        private bool Visit(Candidate candidate)
        {
            if (_exhausted) return false;
            if (++_nodes > _maxNodes) { Limited = true; _exhausted = true; return false; }
            if (candidate.Steps.Count > _maxSteps) { Limited = true; return false; }
            if (candidate.Cost >= _bestCompleteCost) return false;
            return true;
        }

        private static double Amount(IReadOnlyDictionary<string, double> map, string key) => map.TryGetValue(key, out var value) ? value : 0;

        private string Signature(CapabilityDefinition capability, Candidate input, int index, HashSet<string> ancestors)
        {
            // Length-prefix keys so arbitrary plugin resource names cannot collide with separators.
            static string Part(string value) => value.Length.ToString(CultureInfo.InvariantCulture) + ":" + value;
            if (!_capabilityIds.TryGetValue(capability, out var id)) _capabilityIds[capability] = id = _capabilityIds.Count;
            return index.ToString(CultureInfo.InvariantCulture) + "/" + id.ToString(CultureInfo.InvariantCulture) + "/" +
                string.Concat(ancestors.OrderBy(x => x, StringComparer.Ordinal).Select(Part)) + "/" +
                string.Concat(input.Uses.Where(pair => pair.Value > 0).OrderBy(pair => pair.Key, StringComparer.Ordinal)
                    .Select(pair => Part(pair.Key) + Part(pair.Value.ToString(CultureInfo.InvariantCulture)))) + "/" +
                string.Concat(input.State.Where(pair => Math.Abs(pair.Value) > Epsilon).OrderBy(pair => pair.Key, StringComparer.Ordinal)
                    .Select(pair => Part(pair.Key) + Part(pair.Value.ToString("R", CultureInfo.InvariantCulture))));
        }
    }
}
