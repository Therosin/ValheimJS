using System;
using System.Collections.Generic;
using Jint;
using Jint.Native;
using Jint.Native.Function;
using ValheimJS.Planning;
using ValheimJS.Scripting.Binding;

internal static class PlanValidationProbe
{
    internal static void Run()
    {
        var engine = new Engine();
        PlanHost NewPlan(string steps, string callback) => new("probe", "plan", JsValue.Undefined,
            engine.Evaluate(steps), PlanOptionsData.Parse(JsValue.Undefined),
            new JsCallback(engine, (Function)engine.Evaluate("(" + callback + ")"), "test"), new Dictionary<string, object?>());
        void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

        var replan = NewPlan("[{action:'old'}]", "function(){return 'success'}");
        var checks = 0;
        replan.BeforeStep = (_, _, now) => { checks++; if (checks == 1) replan.ReplaceSteps(engine.Evaluate("[{action:'new'}]"), now); return true; };
        Check(replan.Tick(JsValue.Null, 1) == "running" && checks == 1, "replacement must not execute before its own validation");
        Check(replan.Tick(JsValue.Null, 2) == "success" && checks == 2, "replacement step was not revalidated");

        var retry = NewPlan("[{action:'retry',retry:{attempts:1}}]", "function(){globalThis.attempt=(globalThis.attempt||0)+1;return globalThis.attempt==1?'failure':'success'}");
        checks = 0;
        retry.BeforeStep = (_, _, _) => { checks++; return true; };
        Check(retry.Tick(JsValue.Null, 1) == "running", "retry did not start");
        Check(retry.Tick(JsValue.Null, 2) == "success" && checks == 2, "retried step was not revalidated");

        var completion = NewPlan("[{action:'done'}]", "function(){return 'success'}");
        completion.CompletedStep = _ => throw new InvalidOperationException("bad callback");
        Check(completion.Tick(JsValue.Null, 1) == "failure" && completion.Reason == "plan-completion: bad callback", "completion callback escaped plan lifecycle");

        var owner = NewPlan("[]", "function(){return 'success'}");
        var first = new object(); owner.ClaimScheduler(first); owner.ClaimScheduler(first);
        var rejected = false;
        try { owner.ClaimScheduler(new object()); } catch (InvalidOperationException) { rejected = true; }
        Check(rejected, "cross-scheduler ownership was accepted");
    }
}
