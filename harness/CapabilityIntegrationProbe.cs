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
