using System;
using System.Collections.Generic;
using System.Linq;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using ValheimJS.Scripting.Binding;

namespace ValheimJS.Planning;

internal sealed class GeneratedPlanController
{
    private readonly Engine _engine;
    private readonly PlanHost _plan;
    private readonly ObjectInstance _request;
    private readonly Func<JsValue, JsValue> _snapshot;
    private readonly Func<JsValue, Dictionary<string, double>> _amounts;
    private readonly Func<string, JsValue, JsValue, CapabilityDefinition?> _describe;
    private readonly Func<string, JsValue, JsValue, JsValue, HashSet<string>, JsValue> _generate;
    private readonly HashSet<string> _excluded = new(StringComparer.Ordinal);
    private JsValue _steps;
    private int _completed, _attempts;

    internal GeneratedPlanController(Engine engine, PlanHost plan, ObjectInstance request, JsValue steps,
        Func<JsValue, JsValue> snapshot, Func<JsValue, Dictionary<string, double>> amounts,
        Func<string, JsValue, JsValue, CapabilityDefinition?> describe,
        Func<string, JsValue, JsValue, JsValue, HashSet<string>, JsValue> generate)
    { _engine = engine; _plan = plan; _request = request; _steps = steps; _snapshot = snapshot; _amounts = amounts; _describe = describe; _generate = generate; }

    internal void CompletedStep(int index)
    {
        if (GetStep(index) is not ObjectInstance step) return;
        var inferred = step.Get("inferred"); var requestIndex = step.Get("requestIndex");
        if (inferred.IsBoolean() && !inferred.AsBoolean() && requestIndex.IsNumber())
            _completed = Math.Max(_completed, (int)requestIndex.AsNumber() + 1);
    }

    internal bool BeforeStep(int index, JsValue view, double now)
    {
        if (GetStep(index) is not ObjectInstance step) return true;
        var action = step.Get("action");
        if (!action.IsString()) return Replan(view, now);
        var description = _describe(action.AsString(), step.Get("params"), view);
        if (description == null) return Replan(view, now);
        var actual = _amounts(_snapshot(view));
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
        var generated = _generate(name, JsPayload.Array(_engine, remaining), _snapshot(view), view, _excluded);
        if (generated is not ObjectInstance result || !result.Get("status").IsString() || result.Get("status").AsString() != "ready" || !result.Get("steps").IsArray()) return false;
        var steps = result.Get("steps").AsArray();
        var metadata = new List<JsValue?>(); var executable = new List<JsValue?>();
        for (var i = 0; i < (int)steps.Length; i++)
        {
            if (steps.Get(i) is not ObjectInstance step) return false;
            var index = step.Get("requestIndex"); var action = step.Get("action"); var parameters = step.Get("params");
            metadata.Add(JsPayload.Object(_engine).Set("name", step.Get("name")).Set("action", action).Set("params", parameters)
                .Set("inferred", step.Get("inferred")).Set("requestIndex", index.AsNumber() + _completed).Build());
            executable.Add(JsPayload.Object(_engine).Set("action", action).Set("config", parameters).Build());
        }
        _steps = JsPayload.Array(_engine, metadata);
        _plan.ReplaceSteps(JsPayload.Array(_engine, executable), now);
        return true;
    }
}
