using ValheimJS.Planning;

internal static class CapabilityPlannerProbe
{
    private static Dictionary<string, double> Items(params (string, double)[] entries) => entries.ToDictionary(x => x.Item1, x => x.Item2);
    private static CapabilityDefinition Cap(string id, (string, double)[]? requires = null, (string, double)[]? consumes = null,
        (string, double)[]? provides = null, double cost = 1) => new()
        { Id = id, Requires = Items(requires ?? Array.Empty<(string, double)>()), Consumes = Items(consumes ?? Array.Empty<(string, double)>()), Provides = Items(provides ?? Array.Empty<(string, double)>()), Cost = cost };
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }

    internal static int Run()
    {
        try
        {
            var collect = Cap("pickup", provides: new[] { ("wood", 1d) });
            var axe = Cap("axe", consumes: new[] { ("wood", 2d) }, provides: new[] { ("axe", 1d) });
            var chop = Cap("chop", requires: new[] { ("axe", 1d) }, provides: new[] { ("wood", 4d) });
            var target = Cap("make", requires: new[] { ("axe", 1d) }, consumes: new[] { ("wood", 6d) }, provides: new[] { ("bow", 1d) });
            var plan = CapabilityPlanner.Generate("craft", new[] { new CapabilityRequest { Name = "make bow", Capability = target } }, new[] { collect, axe, chop }, Items());
            Check(plan.Status == "ready", "multi-level chain did not resolve: " + plan.Reason);
            Check(plan.Steps.Last().Name == "make bow" && !plan.Steps.Last().Inferred && plan.Steps.Take(plan.Steps.Count - 1).All(s => s.Inferred), "requested/inferred metadata incorrect");
            Check(plan.Projected["axe"] == 1 && plan.Projected["bow"] == 1 && plan.Projected["wood"] >= 0, "projected balances incorrect");
            Check(plan.Steps.Count(s => s.Action == "axe") == 1, "tool was duplicated or consumed");

            var overlap = Cap("overlap", requires: new[] { ("wood", 2d) }, consumes: new[] { ("wood", 3d) });
            var withExisting = CapabilityPlanner.Generate("overlap", new[] { new CapabilityRequest { Capability = overlap } }, new[] { collect }, Items(("wood", 4)));
            Check(withExisting.Status == "ready" && withExisting.Steps.Count == 2 && withExisting.Projected["wood"] == 2, "required and consumed quantities were not combined");

            var slow = Cap("slow", provides: new[] { ("stone", 2d) }, cost: 4);
            var fast = Cap("fast", requires: new[] { ("pick", 1d) }, provides: new[] { ("stone", 2d) }, cost: 0);
            var stoneGoal = Cap("need-stone", consumes: new[] { ("stone", 3d) });
            var alternative = CapabilityPlanner.Generate("alternative", new[] { new CapabilityRequest { Capability = stoneGoal } }, new[] { fast, slow }, Items());
            Check(alternative.Status == "ready" && alternative.Steps.Count(s => s.Action == "slow") == 2, "failed to explore viable alternative or repeat yields");

            var expensive = Cap("expensive", provides: new[] { ("wood", 1d) }, cost: 2);
            var twenty = Cap("twenty", consumes: new[] { ("wood", 20d) });
            var ranked = CapabilityPlanner.Generate("ranked", new[] { new CapabilityRequest { Capability = twenty } }, new[] { expensive, collect }, Items());
            Check(ranked.Status == "ready" && !ranked.SearchLimited && ranked.Cost == 21 && ranked.Steps.Count == 21, "repeated alternatives did not find a bounded lowest-cost route");

            var finite = Cap("finite", provides: new[] { ("stone", 2d) }, cost: 0);
            finite.MaxUses = 1;
            var finiteFallback = CapabilityPlanner.Generate("finite", new[] { new CapabilityRequest { Capability = stoneGoal } }, new[] { finite, slow }, Items());
            Check(finiteFallback.Status == "ready" && finiteFallback.Steps.Count(s => s.Action == "finite") <= 1 && finiteFallback.Steps.Any(s => s.Action == "slow"), "finite provider must fall back after exhaustion");
            var finiteOnly = CapabilityPlanner.Generate("finite", new[] { new CapabilityRequest { Capability = stoneGoal } }, new[] { finite }, Items());
            Check(finiteOnly.Status == "blocked", "finite provider cannot manufacture unlimited items");

            var cycleA = Cap("a", consumes: new[] { ("b", 1d) }, provides: new[] { ("a", 1d) });
            var cycleB = Cap("b", consumes: new[] { ("a", 1d) }, provides: new[] { ("b", 1d) });
            var impossible = CapabilityPlanner.Generate("cycle", new[] { new CapabilityRequest { Capability = cycleA } }, new[] { cycleA, cycleB }, Items());
            Check(impossible.Status == "blocked", "cycle should be blocked");
            var limited = CapabilityPlanner.Generate("limit", new[] { new CapabilityRequest { Capability = stoneGoal } }, new[] { slow }, Items(), maxNodes: 1);
            Check(limited.Status == "limit" && limited.SearchLimited, "search limit was not reported");
            var oversized = Enumerable.Range(0, 129).Select(_ => new CapabilityRequest { Capability = stoneGoal }).ToArray();
            var rejected = CapabilityPlanner.Generate("oversized", oversized, new[] { slow }, Items());
            Check(rejected.Status == "limit" && rejected.Reason == "too-many-requested-steps", "oversized request was not bounded");
            Console.WriteLine("PASS: capability planning quantities, dependencies, alternatives, cycles and limits");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("FAIL: capability planning: " + exception.Message);
            return 1;
        }
    }
}
