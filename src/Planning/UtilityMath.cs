using System;
using Jint;
using System.Collections.Generic;
using System.Linq;
using Jint.Native;
using Jint.Native.Object;
using ValheimJS.Scripting.Binding;

namespace ValheimJS.Planning;

/// <summary>Parsed <c>describe()</c> result. The original JS object is retained for callbacks.</summary>
internal sealed class UtilityDescription
{
    internal double Base;
    internal Dictionary<string, double> Factors = new(StringComparer.Ordinal);
    internal Dictionary<string, double> Satisfies = new(StringComparer.Ordinal);
    internal JsValue Original = JsValue.Null;

    internal static UtilityDescription? Parse(JsValue value)
    {
        if (value.IsNull() || value.IsUndefined() || value is not ObjectInstance obj)
        {
            return null;
        }

        var description = new UtilityDescription { Original = value };
        var baseValue = obj.Get("base");
        description.Base = baseValue.IsNumber() ? baseValue.AsNumber() : 0;

        if (obj.Get("factors") is ObjectInstance factors)
        {
            foreach (var key in factors.GetOwnPropertyKeys(Jint.Runtime.Types.String))
            {
                var number = factors.Get(key.ToString());
                if (number.IsNumber() && double.IsFinite(number.AsNumber()))
                {
                    description.Factors[key.ToString()] = number.AsNumber();
                }
            }
        }

        if (obj.Get("satisfies") is ObjectInstance satisfies)
        {
            foreach (var key in satisfies.GetOwnPropertyKeys(Jint.Runtime.Types.String))
            {
                var number = satisfies.Get(key.ToString());
                if (number.IsNumber() && double.IsFinite(number.AsNumber()))
                {
                    description.Satisfies[key.ToString()] = number.AsNumber();
                }
            }
        }

        return description;
    }

}

internal static class UtilityMath
{
    internal static readonly IReadOnlyDictionary<string, double> DefaultStats =
        new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["Intellect"] = 0.5,
            ["Social"] = 0.5,
            ["Curiosity"] = 0.5,
            ["Ambition"] = 0.5,
            ["Patience"] = 0.5,
            ["Predictability"] = 0.5,
            ["Hunter"] = 0.25,
            ["Cook"] = 0.25,
            ["Crafter"] = 0.25,
            ["Explorer"] = 0.25
        };

    internal static Dictionary<string, double> Normalize(IEnumerable<KeyValuePair<string, double>> stats)
    {
        var result = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var pair in stats)
        {
            if (double.IsFinite(pair.Value))
            {
                result[pair.Key] = Clamp01(pair.Value);
            }
        }

        return result;
    }

    internal static Dictionary<string, double> FromJs(JsValue value)
    {
        var result = new Dictionary<string, double>(StringComparer.Ordinal);
        if (value is not ObjectInstance obj)
        {
            return result;
        }

        foreach (var key in obj.GetOwnPropertyKeys(Jint.Runtime.Types.String))
        {
            var number = obj.Get(key.ToString());
            if (number.IsNumber() && double.IsFinite(number.AsNumber()))
            {
                result[key.ToString()] = number.AsNumber();
            }
        }

        return result;
    }

    internal static (Dictionary<string, double> Next, Dictionary<string, double> Applied, bool Changed) Adjust(
        IReadOnlyDictionary<string, double> stats,
        IReadOnlyDictionary<string, double> adjustments,
        double maxStep)
    {
        var next = new Dictionary<string, double>(stats, StringComparer.Ordinal);
        var applied = new Dictionary<string, double>(StringComparer.Ordinal);
        var changed = false;
        foreach (var pair in adjustments)
        {
            if (!double.IsFinite(pair.Value))
            {
                continue;
            }

            var delta = Math.Max(-maxStep, Math.Min(maxStep, pair.Value));
            if (Math.Abs(delta) < double.Epsilon)
            {
                continue;
            }

            var current = next.TryGetValue(pair.Key, out var value) ? value : 0.5;
            var updated = Clamp01(current + delta);
            if (Math.Abs(updated - current) < double.Epsilon)
            {
                continue;
            }

            next[pair.Key] = updated;
            applied[pair.Key] = updated - current;
            changed = true;
        }

        return (next, applied, changed);
    }

    internal static double Clamp(double value, double minimum, double maximum) =>
        Math.Max(minimum, Math.Min(maximum, value));

    internal static double Clamp01(double value) => Clamp(value, 0, 1);

    internal static Dictionary<string, double> ObserveView(JsValue value)
    {
        var map = JsPlain.From(value) as IReadOnlyDictionary<string, object?>
            ?? new Dictionary<string, object?>();
        var self = Child(map, "self");
        var nearby = Array(map, "nearby");
        var combat = Child(map, "combat");
        var environment = Child(map, "environment");
        var home = Child(map, "home");
        var health = Number(map, "health");
        var maxHealth = Number(map, "maxHealth");

        return new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["health"] = health,
            ["maxHealth"] = maxHealth,
            ["healthRatio"] = maxHealth > 0 ? health / maxHealth : 0,
            ["stamina"] = Number(self, "stamina"),
            ["staminaRatio"] = Number(self, "staminaRatio"),
            ["food"] = Array(self, "food").Count,
            ["x"] = Number(map, "x"),
            ["y"] = Number(map, "y"),
            ["z"] = Number(map, "z"),
            ["awayFromHome"] = Horizontal(map, home),
            ["combat"] = Bool(combat, "engaged") ? 1 : 0,
            ["isDay"] = Bool(environment, "isDay") ? 1 : 0,
            ["nearbyPlayers"] = nearby.Count(entry =>
                entry is IReadOnlyDictionary<string, object?> item &&
                Bool(item, "isPlayer") &&
                !Bool(item, "isDead"))
        };
    }

    internal static Dictionary<string, double> TransitionFacts(
        JsValue before,
        JsValue after,
        double durationMs)
    {
        var left = ObserveView(before);
        var right = ObserveView(after);
        return new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["healthDelta"] = right["health"] - left["health"],
            ["staminaDelta"] = right["stamina"] - left["stamina"],
            ["foodDelta"] = right["food"] - left["food"],
            ["distance"] = Math.Sqrt(
                Math.Pow(right["x"] - left["x"], 2) + Math.Pow(right["z"] - left["z"], 2)),
            ["awayFromHome"] = right["awayFromHome"],
            ["duration"] = durationMs / 1000
        };
    }

    internal static Dictionary<string, double> SnapshotDelta(
        IReadOnlyDictionary<string, double> before,
        IReadOnlyDictionary<string, double> after)
    {
        var result = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var key in before.Keys.Concat(after.Keys).Distinct(StringComparer.Ordinal))
        {
            var hasStart = before.TryGetValue(key, out var start);
            var hasEnd = after.TryGetValue(key, out var end);
            if (hasStart && hasEnd)
            {
                result[key] = end - start;
            }
            else if (hasEnd)
            {
                result[key] = end;
            }
        }

        return result;
    }

    internal static GoalCandidate PickCandidate(
        IReadOnlyList<GoalCandidate> candidates,
        double predictability,
        double random)
    {
        if (candidates.Count == 1)
        {
            return candidates[0];
        }

        var sorted = candidates.OrderByDescending(candidate => candidate.Score).ToList();
        var confidence = Clamp01(predictability);
        if (confidence >= 1)
        {
            return sorted[0];
        }

        var slope = 4 * confidence;
        var weights = sorted.Select((_, index) => Math.Exp(-slope * index)).ToArray();
        var total = weights.Sum();
        var roll = random * total;
        for (var index = 0; index < sorted.Count; index++)
        {
            roll -= weights[index];
            if (roll <= 0)
            {
                return sorted[index];
            }
        }

        return sorted[^1];
    }

    private static IReadOnlyDictionary<string, object?> Child(
        IReadOnlyDictionary<string, object?> map,
        string key) =>
        map.TryGetValue(key, out var value) && value is IReadOnlyDictionary<string, object?> child
            ? child
            : new Dictionary<string, object?>();

    private static List<object?> Array(IReadOnlyDictionary<string, object?> map, string key) =>
        map.TryGetValue(key, out var value) && value is List<object?> list ? list : new List<object?>();

    private static double Number(IReadOnlyDictionary<string, object?> map, string key) =>
        map.TryGetValue(key, out var value) && value is double number && double.IsFinite(number)
            ? number
            : 0;

    private static bool Bool(IReadOnlyDictionary<string, object?> map, string key) =>
        map.TryGetValue(key, out var value) && value is bool flag && flag;

    private static double Horizontal(
        IReadOnlyDictionary<string, object?> view,
        IReadOnlyDictionary<string, object?> home) =>
        Math.Sqrt(
            Math.Pow(Number(view, "x") - Number(home, "x"), 2) +
            Math.Pow(Number(view, "z") - Number(home, "z"), 2));
}
