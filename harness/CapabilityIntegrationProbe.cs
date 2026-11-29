using System.Diagnostics;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ValheimJS.Bindings;
using ValheimJS.Scripting;

/// <summary>Runs independently bundled SDK plugins through the real Jint host and planner binding.</summary>
internal static class CapabilityIntegrationProbe
{
    internal static int Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "vjs-capability-sdk-" + Guid.NewGuid().ToString("N"));
        JsHost? host = null;
        try
        {
            var project = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
            var sdk = Path.Combine(project, "scripting", "sdk", "index.ts").Replace('\\', '/');
            Bundle(root, "first", First(sdk));
            Bundle(root, "second", Second(sdk));
            var log = new ProbeLog();
            host = new JsHost(root, ProcessSide.Server, log, bindingFilter: type => type == typeof(PlanningBindings));
            host.Load();
            Assert(!host.HasErrors, "plugin load: " + string.Join("; ", host.Errors));

            var setup = Read(host, "first", "start");
            Assert((string?)setup["status"] == "ready", "expected generated plan: " + setup);
            Assert((int?)setup["count"] == 3 && (string?)setup["actions"] == "gather,gather,make", "wrong dependency expansion: " + setup);
            Assert((int?)setup["inferred"] == 2 && (int?)setup["axe"] == 1 && (int?)setup["wood"] == 0, "wrong predicted state: " + setup);

            var isolated = Read(host, "second", "isolation");
            Assert((bool?)isolated["invisible"] == true, "capability leaked to another plugin: " + isolated);
            Assert((string?)isolated["status"] == "ready" && (int?)isolated["ore"] == 7 && (int?)isolated["wood"] == 0,
                "same-name registration was not plugin isolated: " + isolated);

            var finished = Read(host, "first", "finish");
            Assert((string?)finished["status"] == "success", "plan did not complete: " + finished);
            Assert((string?)finished["calls"] == "gather,gather,make" && (int?)finished["axe"] == 1 && (int?)finished["wood"] == 0,
                "executed actions did not match generated plan: " + finished);
            Assert((bool?)finished["parameters"] == true, "requested parameters lost: " + finished);

            var fallback = Read(host, "first", "fallback");
            Assert((string?)fallback["actions"] == "gather,gather,make", "expected cheapest initial provider: " + fallback);
            finished = Read(host, "first", "finish");
            Assert((string?)finished["status"] == "success" && (string?)finished["calls"] == "gather,gatherAlt,gatherAlt,make" && (int?)finished["axe"] == 1,
                "failed provider did not recover via alternate: " + finished);

            var changed = Read(host, "first", "lostStock");
            Assert((string?)changed["actions"] == "make", "expected direct initial plan with wood: " + changed);
            finished = Read(host, "first", "finish");
            Assert((string?)finished["status"] == "success" && (string?)finished["calls"] == "gather,gather,make" && (int?)finished["axe"] == 1,
                "changed inventory did not trigger replanning: " + finished);
            Read(host, "first", "permanentFailure");
            finished = Read(host, "first", "finish");
            Assert((string?)finished["status"] == "failure" && ((string?)finished["calls"] ?? "").Split(',').Length <= 5,
                "unrecoverable requested step did not terminate: " + finished);
            var selected = Read(host, "first", "utilityGoal");
            Assert((string?)selected["result"] == "success" && (int?)selected["axe"] == 1 && (string?)selected["feedback"] == "success",
                "utility selected goal failed to execute generated plan and settle feedback: " + selected);
            var interrupted = Read(host, "first", "utilityInterrupt");
            Assert((string?)interrupted["result"] == "preempted" && (string?)interrupted["plan"] == "cancelled" && (string?)interrupted["current"] == "alarm",
                "urgent goal did not preempt the generated plan: " + interrupted);
            var submitted = Read(host, "first", "utilitySubmitted");
            Assert((string?)submitted["status"] == "success" && (int?)submitted["settlements"] == 1 && (int?)submitted["snapshots"] == 2,
                "submitted utility plan did not settle exactly once: " + submitted);
            var lifecycle = Read(host, "first", "utilitySubmittedLifecycle");
            Assert((bool?)lifecycle["ok"] == true, "submitted utility lifecycle: " + lifecycle);
            Assert(!log.Errors.Any(), "runtime errors: " + string.Join("; ", log.Errors));
            Console.WriteLine("PASS: bundled SDK capability generation, execution, replanning, failure bounds and plugin isolation");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine("FAIL: capability SDK integration: " + error); return 1; }
        finally { host?.Dispose(); if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private static JObject Read(JsHost host, string plugin, string hook)
    {
        var json = host.DispatchTo(plugin, hook, "{}");
        if (json == null) throw new Exception(plugin + "." + hook + " returned null");
        return JObject.Parse(json);
    }

    private static void Bundle(string root, string name, string source)
    {
        var folder = Path.Combine(root, "plugins", name);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "manifest.ini"), "name=" + name + "\napiVersion=1\n");
        var entry = Path.Combine(root, name + ".ts");
        File.WriteAllText(entry, source);
        var process = new ProcessStartInfo("bun") { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true, CreateNoWindow = true };
        process.ArgumentList.Add("build"); process.ArgumentList.Add(entry); process.ArgumentList.Add("--target=browser");
        process.ArgumentList.Add("--format=esm"); process.ArgumentList.Add("--outdir=" + folder); process.ArgumentList.Add("--entry-naming=shared.js");
        using var build = Process.Start(process)!;
        var output = build.StandardError.ReadToEnd() + build.StandardOutput.ReadToEnd();
        build.WaitForExit();
        Assert(build.ExitCode == 0, "SDK bundle failed: " + output);
    }

    private static string First(string sdk) => "import {definePlugin,Planner,UtilityAI,registerCapability} from " + JsonConvert.ToString(sdk) + ";\n" + """
        const view = { id: 'test', nearby: [], objects: [], remembered: [] };
        const stock = { wood: 0, axe: 0 }; const calls = []; let parameters = false; let failGather = false; let failMake = false;
        let planner; let handle;
        export default definePlugin({
          setup() {
            registerCapability('gather', {
              defaults: {}, describe: () => ({ provides: { wood: 1 }, cost: 1 }),
              tick: () => { calls.push('gather'); if (failGather) return {status:'failure',reason:'unavailable'}; stock.wood++; return 'success'; }
            });
            registerCapability('gatherAlt', {
              defaults: {}, describe: () => ({ provides: { wood: 1 }, cost: 2 }),
              tick: () => { calls.push('gatherAlt'); stock.wood++; return 'success'; }
            });
            registerCapability('make', {
              defaults: { amount: 2 }, describe: p => ({ consumes: { wood: p.amount }, provides: { axe: 1 } }),
              tick: (_ctx, p) => { calls.push('make'); parameters = p.amount === 2; if (failMake) return {status:'failure',reason:'unavailable'}; stock.wood -= p.amount; stock.axe++; return 'success'; }
            });
            registerCapability('lifecycleRunning', {defaults:{}, describe:()=>({}), tick:()=> 'running'});
            registerCapability('lifecycleFail', {defaults:{}, describe:()=>({}), tick:()=> ({status:'failure',reason:'broken'})});
            planner = new Planner({}, {});
          },
          start() {
            const plan = planner.generatePlan({name:'make axe',steps:[{name:'make axe',action:'make',params:{amount:2}}]}, {wood:0,axe:0}, view);
            handle = planner.submitPlan(plan, {snapshot: () => ({...stock})});
            return {status:plan.status,count:plan.steps.length,actions:plan.steps.map(s=>s.action).join(','),
              inferred:plan.steps.filter(s=>s.inferred).length, axe:plan.projected.axe, wood:plan.projected.wood};
          },
          finish() {
            for(let i=0;i<10 && handle.planStatus!=='success' && handle.planStatus!=='failure';i++) planner.tick(view, 1000 + i*100);
            return {status:handle.planStatus,calls:calls.join(','),axe:stock.axe,wood:stock.wood,parameters};
          },
          fallback() {
            stock.wood=0; stock.axe=0; calls.length=0; failGather=true;
            const plan = planner.generatePlan({name:'make axe',steps:[{name:'make axe',action:'make',params:{amount:2}}]}, {...stock}, view);
            handle = planner.submitPlan(plan, {snapshot: () => ({...stock})});
            return {actions:plan.steps.map(s=>s.action).join(',')};
          },
          lostStock() {
            stock.wood=0; stock.axe=0; calls.length=0; failGather=false;
            const plan = planner.generatePlan({name:'make axe',steps:[{name:'make axe',action:'make',params:{amount:2}}]}, {wood:2,axe:0}, view);
            handle = planner.submitPlan(plan, {snapshot: () => ({...stock})});
            return {actions:plan.steps.map(s=>s.action).join(',')};
          },
          utilityGoal() {
            stock.wood=0; stock.axe=0; calls.length=0; failGather=false; failMake=false;
            let result=null, goalDone=false;
            const utility = new UtilityAI({actor:{}, goals:[{
              id:'work', score:()=>1, eligible:()=>!goalDone,
              enter(ctx) {
                const plan = utility.generatePlan({name:'make axe',steps:[{name:'make',action:'make',params:{amount:2}}]}, {...stock}, view);
                handle = ctx.runGenerated(plan, {snapshot:()=>({...stock})});
              },
              exit(_ctx,reason) { result=reason; goalDone=true; }
            }]});
            for(let i=0;i<12 && result===null;i++) utility.tick(view, 1000+i*100);
            const feedback=utility.lastOutcome?.status ?? null;
            utility.dispose();
            return {result,axe:stock.axe,feedback};
          },
          utilityInterrupt() {
            let alarm=false, result=null;
            registerCapability('slow', {defaults:{}, describe:()=>({}), tick:()=> 'running'});
            const utility = new UtilityAI({actor:{}, planner:{replanMs:5}, goals:[
              {id:'work', score:()=>1, enter(ctx) {
                const plan=utility.generatePlan({name:'slow',steps:[{name:'slow',action:'slow'}]}, {}, view);
                handle=ctx.runGenerated(plan,{snapshot:()=>({})});
              }, exit(_ctx,reason){result=reason;}},
              {id:'alarm',urgent:true,eligible:()=>alarm,score:()=>100,tick:()=> 'running'}
            ]});
            utility.tick(view,1000); alarm=true; utility.tick(view,1010);
            const output={result,plan:handle.planStatus,current:utility.current}; utility.dispose();
            return output;
          },
          utilitySubmitted() {
            stock.wood=2; stock.axe=0; failMake=false;
            let settlements=0, snapshots=0;
            const utility = new UtilityAI({actor:{}, snapshot: () => { snapshots++; return {axe:stock.axe}; },
              feedback:[{id:'observe', adjust:()=>{settlements++; return {};}}]});
            const plan=utility.generatePlan({name:'make axe',steps:[{name:'make',action:'make',params:{amount:2}}]}, {...stock}, view);
            const submitted=utility.submitPlan(plan,{snapshot:()=>({...stock})});
            for(let i=0;i<10 && submitted.planStatus!=='success' && submitted.planStatus!=='failure';i++) utility.tick(view,1000+i*100);
            const status=utility.lastOutcome?.status ?? null;
            utility.dispose();
            return {status,settlements,snapshots};
          },
          utilitySubmittedLifecycle() {
            const errors=[];
            function check(value, message) { if (!value) errors.push(message); }
            function fixture(goals=[]) {
              const outcomes=[];
              const utility = new UtilityAI({actor:{}, goals, planner:{replanMs:5},
                snapshot:()=>({}), feedback:[{id:'track',adjust:outcome=>{outcomes.push({id:outcome.goal.id,status:outcome.status,planStatus:outcome.planStatus,planReason:outcome.planReason});return {};}}]});
              function submit(action='lifecycleRunning') {
                const plan=utility.generatePlan({name:action,steps:[{name:action,action}]},{},view);
                return utility.submitPlan(plan,{snapshot:()=>({})});
              }
              return {utility,outcomes,submit};
            }
            function own(f, plan) { return f.outcomes.filter(outcome=>outcome.id===plan.id); }
            {
              const f=fixture(), plan=f.submit('lifecycleFail');
              for(let i=0;i<20 && plan.planStatus!=='failure';i++) f.utility.tick(view,1000+i*10);
              f.utility.tick(view,1300); const out=own(f,plan);
              check(plan.planStatus==='failure' && out.length===1 && out[0].status==='failure' && out[0].planReason==='broken','failure: '+JSON.stringify(out));
              f.utility.dispose(); plan.release();
            }
            {
              const f=fixture(), plan=f.submit(); f.utility.tick(view,1000); plan.cancel('user-stop');
              f.utility.tick(view,1010); f.utility.tick(view,1020); const out=own(f,plan);
              check(out.length===1 && out[0].status==='preempted' && out[0].planStatus==='cancelled' && out[0].planReason==='user-stop','active cancellation: '+JSON.stringify(out));
              f.utility.dispose(); plan.release();
            }
            {
              const f=fixture(), plan=f.submit(); f.utility.tick(view,1000); plan.release(); f.utility.tick(view,1010);
              const out=own(f,plan); check(out.length===1 && out[0].status==='preempted' && out[0].planReason==='released','active release: '+JSON.stringify(out));
              f.utility.dispose(); check(own(f,plan).length===1,'active release settled twice');
            }
            {
              let alarm=false;
              const f=fixture([{id:'alarm',urgent:true,eligible:()=>alarm,score:()=>100,tick:()=> 'running'}]), plan=f.submit();
              f.utility.tick(view,1000); alarm=true; f.utility.tick(view,1010); const out=own(f,plan);
              check(out.length===1 && out[0].status==='preempted' && out[0].planReason==='preempted' && f.utility.current==='alarm','urgent preemption: '+JSON.stringify(out));
              f.utility.dispose(); check(own(f,plan).length===1,'preemption settled twice'); plan.release();
            }
            for(const how of ['reset','dispose']) {
              const f=fixture(), plan=f.submit(); f.utility.tick(view,1000); f.utility[how](); const out=own(f,plan);
              check(out.length===1 && out[0].status==='preempted' && out[0].planReason==='preempted',how+': '+JSON.stringify(out));
              if(how==='reset') { check(f.utility.lastOutcome===null,'reset did not clear lastOutcome'); f.utility.dispose(); }
              check(own(f,plan).length===1,how+' settled twice'); plan.release();
            }
            {
              const f=fixture(), plan=f.submit(); plan.cancel('before-start'); f.utility.tick(view,1000);
              check(own(f,plan).length===0 && f.utility.lastOutcome===null,'pending cancellation emitted feedback'); f.utility.dispose(); plan.release();
            }
            {
              const f=fixture(), plan=f.submit(); plan.release(); f.utility.tick(view,1000);
              check(own(f,plan).length===0,'pending release emitted feedback'); f.utility.dispose();
            }
            {
              const f=fixture(), plan=f.submit(); f.utility.dispose();
              check(plan.planStatus==='cancelled' && own(f,plan).length===0,'pending disposal'); plan.release();
            }
            {
              const f=fixture(), first=f.submit(), second=f.submit();
              check(first.planStatus==='cancelled' && first.reason==='superseded' && own(f,first).length===0,'pending replacement');
              f.utility.reset(); check(second.planStatus==='cancelled' && own(f,second).length===0,'pending reset');
              f.utility.dispose(); first.release(); second.release();
            }
            {
              const f=fixture(), first=f.submit(); f.utility.tick(view,1000); const second=f.submit(); f.utility.tick(view,1010);
              check(own(f,first).length===1 && own(f,first)[0].status==='preempted','active replacement');
              f.utility.dispose(); check(own(f,first).length===1 && own(f,second).length===1,'replacement settlement count'); first.release(); second.release();
            }
            return {ok:errors.length===0, errors};
          },
          permanentFailure() {
            stock.wood=2; stock.axe=0; calls.length=0; failMake=true;
            const plan = planner.generatePlan({name:'make axe',steps:[{name:'make axe',action:'make',params:{amount:2}}]}, {...stock}, view);
            handle = planner.submitPlan(plan, {snapshot: () => ({...stock})});
            return {actions:plan.steps.map(s=>s.action).join(',')};
          }
        });
        """;

    private static string Second(string sdk) => "import {definePlugin,registerCapability,generatePlan} from " + JsonConvert.ToString(sdk) + ";\n" + """
        const view = {id:'test',nearby:[],objects:[],remembered:[]};
        export default definePlugin({
          isolation() {
            let invisible = false;
            try { generatePlan({name:'hidden',steps:[{name:'make',action:'make'}]}, {}, view); }
            catch (_) { invisible = true; }
            registerCapability('gather', { defaults:{}, describe:()=>({provides:{ore:7}}), tick:()=> 'success' });
            const plan = generatePlan({name:'ore',steps:[{name:'gather',action:'gather'}]}, {wood:0,ore:0}, view);
            return {invisible,status:plan.status,ore:plan.projected.ore,wood:plan.projected.wood};
          }
        });
        """;

    private sealed class ProbeLog : IJsLog
    {
        internal readonly List<string> Errors = new();
        public void Write(string level, string plugin, string message) { if (level == "error") Errors.Add(plugin + ": " + message); }
    }
    private static void Assert(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
