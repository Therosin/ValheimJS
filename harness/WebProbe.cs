using System.Net;
using System.Net.Sockets;
using System.Text;
using ValheimJS.Bindings;
using ValheimJS.Scripting;
using WebClient = ValheimJS.Core.WebClient;

internal static class WebProbe
{
    internal static int Run()
    {
        try
        {
            Assert(!WebClient.Allowed("api.example.com", ""), "empty allowlist allowed host");
            Assert(WebClient.Allowed("api.eu.example.com", "api.*.example.com"), "segment wildcard failed");
            Assert(WebClient.Allowed("my-api.example.com", "my-*.example.com"), "partial wildcard failed");
            Assert(!WebClient.Allowed("api.eu.west.example.com", "api.*.example.com"), "wildcard crossed label");
            Assert(!WebClient.Allowed("evil-example.com", "*.example.com"), "suffix matched without boundary");
            Assert(!WebClient.Allowed("example.com", "*.example.com"), "subdomain wildcard matched apex");
            Assert(!WebClient.Allowed("api.example.com", "https://api.example.com"), "URL accepted as pattern");

            using var server = new Server();
            var allow = "127.0.0.1";
            using var web = new WebClient(() => allow);
            var options = new WebClient.RequestOptions { TimeoutMs = 5000 };
            Throws(() => web.SendAsync("one", server.Url, "http://localhost/", "GET", options, null, CancellationToken.None).GetAwaiter().GetResult(), "unlisted resolved host accepted");
            Throws(() => web.SendAsync("one", server.Url, "//localhost/", "GET", options, null, CancellationToken.None).GetAwaiter().GetResult(), "network-path URL bypassed allowlist");
            Throws(() => web.SendAsync("one", "http://user@127.0.0.1/", "", "GET", options, null, CancellationToken.None).GetAwaiter().GetResult(), "URL credentials accepted");
            var response = web.SendAsync("one", server.Url, "", "GET", options, null, CancellationToken.None).GetAwaiter().GetResult();
            Assert(response.Status == 200 && response.Body == "ok" && response.Ok, "buffered response failed");
            response = web.SendAsync("one", server.Url, "item/42", "GET", options, null, CancellationToken.None).GetAwaiter().GetResult();
            Assert(response.Ok && server.Requests.Any(request => request.StartsWith("GET /base/item/42 ")), "relative route did not extend endpoint");
            response = web.SendAsync("one", server.Url, "item?next=https://other.example/path", "GET", options, null, CancellationToken.None).GetAwaiter().GetResult();
            Assert(response.Ok && server.Requests.Any(request => request.StartsWith("GET /base/item?next=https://other.example/path ")), "URL in query changed route resolution");
            response = web.SendAsync("one", server.Url, "/redirect", "GET", options, null, CancellationToken.None).GetAwaiter().GetResult();
            Assert(response.Status == 302 && response.Headers.ContainsKey("Location"), "redirect was followed or hidden");
            Throws(() => web.SendAsync("one", server.Url, "/big", "GET", options, null, CancellationToken.None).GetAwaiter().GetResult(), "oversized buffered response accepted");
            long streamed = 0;
            response = web.SendAsync("one", server.Url, "/large", "GET", options, (chunk, _) => { streamed += chunk.Length; return Task.CompletedTask; }, CancellationToken.None).GetAwaiter().GetResult();
            Assert(response.Ok && response.Body == "" && streamed == 1048577, "large streamed response was truncated or buffered");
            var limited = new WebClient.RequestOptions { TimeoutMs = 5000, MaxStreamedBytes = 1024 };
            Throws(() => web.SendAsync("one", server.Url, "/large", "GET", limited, (_, _) => Task.CompletedTask, CancellationToken.None).GetAwaiter().GetResult(), "stream byte limit was ignored");
            allow = "";
            Throws(() => web.SendAsync("one", server.Url, "", "GET", options, null, CancellationToken.None).GetAwaiter().GetResult(), "changed allowlist was ignored");
            allow = "127.0.0.1";

            var chunks = new StringBuilder();
            var first = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var resume = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var stream = web.SendAsync("one", server.Url, "/stream", "GET", options, async (chunk, token) =>
            {
                chunks.Append(chunk);
                if (first.TrySetResult(true)) await resume.Task.WaitAsync(token);
            }, CancellationToken.None);
            Assert(first.Task.Wait(5000), "stream did not deliver an early chunk");
            Assert(!stream.IsCompleted, "stream ignored consumer backpressure");
            resume.SetResult(true);
            response = stream.GetAwaiter().GetResult();
            Assert(chunks.ToString() == "a€b" && response.Body == "", "stream lost split UTF-8 or buffered output");

            using var cancel = new CancellationTokenSource(100);
            Throws(() => web.SendAsync("one", server.Url, "/slow", "GET", options, null, cancel.Token).GetAwaiter().GetResult(), "cancellation was ignored");
            var shortTimeout = new WebClient.RequestOptions { TimeoutMs = 100 };
            Throws(() => web.SendAsync("one", server.Url, "/slow", "GET", shortTimeout, null, CancellationToken.None).GetAwaiter().GetResult(), "request timeout was ignored");
            var slowCount = server.Requests.Count(request => request.StartsWith("GET /base/slow "));
            var released = web.SendAsync("released", server.Url, "/slow", "GET", options, null, CancellationToken.None);
            var readyBy = DateTime.UtcNow.AddSeconds(5);
            while (server.Requests.Count(request => request.StartsWith("GET /base/slow ")) == slowCount && DateTime.UtcNow < readyBy) Thread.Sleep(5);
            Assert(server.Requests.Count(request => request.StartsWith("GET /base/slow ")) > slowCount, "release test did not start request");
            web.Release("released");
            Throws(() => released.GetAwaiter().GetResult(), "owner release did not cancel request");
            ConcurrencyLimit(web, server.Url, options);
            DisposeDuringStream(server.Url, options);
            ReleaseBeforeValidationCompletes(server, options);
            DisposeBeforeValidationCompletes(server, options);
            DisposeDuringNonCooperativeCallback(server.Url, options);
            ScriptRequest(server.Url, ProcessSide.Server);
            ScriptRequest(server.Url, ProcessSide.Client);
            ScriptBackpressure(server.Url);
            ScriptSdkRequest(server.Url);
            ScriptStop(server.Url, false);
            ScriptStop(server.Url, true);
            ScriptDeferredPolicy(server.Url);
            Assert(server.Requests.Count(request => request.Contains("X-Test: override", StringComparison.OrdinalIgnoreCase)) >= 4, "per-call header did not override handle default");
            Assert(server.Requests.Count(request => request.StartsWith("POST /base?kind=test ") && request.Contains("Content-Type: application/json", StringComparison.OrdinalIgnoreCase) && request.EndsWith("{\"hello\":1}")) >= 2, "POST path, body or default content type missing");
            Console.WriteLine("PASS: web policy, request-time URL checks, streaming/backpressure, UTF-8, cancellation and JS handles");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine("FAIL: web probe: " + error); return 1; }
    }

    private static void DisposeDuringStream(string url, WebClient.RequestOptions options)
    {
        var client = new WebClient(() => "127.0.0.1");
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stalled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var request = client.SendAsync("dispose", url, "/stream", "GET", options, async (_, token) =>
        {
            entered.TrySetResult(true);
            await stalled.Task.WaitAsync(token);
        }, CancellationToken.None);
        Assert(entered.Task.Wait(5000), "dispose test did not start stream");
        client.Dispose();
        Assert(((IAsyncResult)request).AsyncWaitHandle.WaitOne(5000), "dispose did not cancel backpressured request");
        Throws(() => request.GetAwaiter().GetResult(), "disposed request unexpectedly succeeded");
        Throws(() => client.SendAsync("dispose", url, "", "GET", options, null, CancellationToken.None).GetAwaiter().GetResult(), "disposed client accepted request");
    }

    private static void ReleaseBeforeValidationCompletes(Server server, WebClient.RequestOptions options)
    {
        using var entered = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        using var client = new WebClient(() => { entered.Set(); resume.Wait(); return "127.0.0.1"; });
        var before = server.Requests.Count;
        var request = client.SendAsync("owner", server.Url, "/release-before-send", "GET", options, null, CancellationToken.None);
        try
        {
            Assert(entered.Wait(5000), "release test did not reach policy check");
            client.Release("owner");
        }
        finally { resume.Set(); }
        Assert(((IAsyncResult)request).AsyncWaitHandle.WaitOne(5000), "released request did not finish");
        ThrowsCancelled(() => request.GetAwaiter().GetResult(), "release before network dispatch was ignored");
        Assert(server.Requests.Count == before, "released request reached the server");
        Assert(client.SendAsync("owner", server.Url, "", "GET", options, null, CancellationToken.None).GetAwaiter().GetResult().Ok,
            "release prevented a subsequent request from the same owner");
    }

    private static void DisposeBeforeValidationCompletes(Server server, WebClient.RequestOptions options)
    {
        using var entered = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        var client = new WebClient(() => { entered.Set(); resume.Wait(); return "127.0.0.1"; });
        var before = server.Requests.Count;
        var request = client.SendAsync("owner", server.Url, "/dispose-before-send", "GET", options, null, CancellationToken.None);
        try
        {
            Assert(entered.Wait(5000), "dispose test did not reach policy check");
            client.Dispose();
            Throws(() => client.SendAsync("owner", server.Url, "", "GET", options, null, CancellationToken.None).GetAwaiter().GetResult(),
                "disposed client accepted work during validation");
        }
        finally { resume.Set(); client.Dispose(); }
        Assert(((IAsyncResult)request).AsyncWaitHandle.WaitOne(5000), "disposed request did not finish validation");
        ThrowsCancelled(() => request.GetAwaiter().GetResult(), "dispose before network dispatch was ignored");
        Assert(server.Requests.Count == before, "disposed request reached the server");
    }

    private static void DisposeDuringNonCooperativeCallback(string url, WebClient.RequestOptions options)
    {
        var client = new WebClient(() => "127.0.0.1");
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var request = client.SendAsync("owner", url, "/stream", "GET", options, async (_, _) =>
        {
            entered.TrySetResult(true);
            await resume.Task;
        }, CancellationToken.None);
        try
        {
            Assert(entered.Task.Wait(5000), "noncooperative callback did not start");
            client.Dispose();
            Assert(!request.IsCompleted, "dispose unexpectedly completed a callback that ignores cancellation");
        }
        finally { resume.TrySetResult(true); client.Dispose(); }
        Assert(((IAsyncResult)request).AsyncWaitHandle.WaitOne(5000), "request did not finish after callback returned");
        ThrowsCancelled(() => request.GetAwaiter().GetResult(), "cancelled request succeeded after callback returned");
    }

    private static void ConcurrencyLimit(WebClient web, string url, WebClient.RequestOptions options)
    {
        using var cancel = new CancellationTokenSource();
        var entered = 0;
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var wait = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = Enumerable.Range(0, 8).Select(_ => web.SendAsync("bounded", url, "/stream", "GET", options, async (_, token) =>
        {
            if (Interlocked.Increment(ref entered) == 8) ready.TrySetResult(true);
            await wait.Task.WaitAsync(token);
        }, cancel.Token)).ToArray();
        Assert(ready.Task.Wait(5000), "concurrent requests did not start");
        Throws(() => web.SendAsync("bounded", url, "/stream", "GET", options, null, CancellationToken.None).GetAwaiter().GetResult(), "per-owner request limit was bypassed");
        cancel.Cancel();
        try { Task.WhenAll(requests).GetAwaiter().GetResult(); } catch (OperationCanceledException) { }
    }

    private static void ScriptDeferredPolicy(string url)
    {
        var root = Path.Combine(Path.GetTempPath(), "valheimjs-web-policy-" + Guid.NewGuid().ToString("N"));
        var folder = Path.Combine(root, "plugins", "probe");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "manifest.ini"), "name=probe\napiVersion=1\n");
        File.WriteAllText(Path.Combine(folder, "shared.js"),
            "let api,h;export default {__vjsPlugin:'object',value:{setup:function(ctx){" +
            "api=ctx.host.api.web;h=api.create('" + url + "','{}');api.on(h,'data',function(){});ctx.host.log('info','handle-created');" +
            "},go:function(ctx){api.send(h,'GET','','',false,JSON.stringify({stream:false}),function(error){ctx.host.log('info',error?'denied':'ok');});}}};");
        var allowed = "";
        var log = new Log();
        var host = new JsHost(root, ProcessSide.Server, log, bindingFilter: type => type == typeof(WebBindings), webAllowlist: () => allowed);
        try
        {
            host.Load();
            Assert(!host.HasErrors && log.Messages.Contains("handle-created"), "handle creation incorrectly required allowlist");
            allowed = "127.0.0.1";
            host.DispatchTo("probe", "go", "{}");
            var until = DateTime.UtcNow.AddSeconds(5);
            while (!log.Messages.Contains("ok") && DateTime.UtcNow < until) { host.Tick(); Thread.Sleep(5); }
            Assert(log.Messages.Contains("ok"), "updated allowlist was not applied at send");
            allowed = "";
            host.DispatchTo("probe", "go", "{}");
            until = DateTime.UtcNow.AddSeconds(5);
            while (!log.Messages.Contains("denied") && DateTime.UtcNow < until) { host.Tick(); Thread.Sleep(5); }
            Assert(log.Messages.Contains("denied"), "revoked allowlist was not applied at send");
        }
        finally { host.Dispose(); Directory.Delete(root, true); }
    }

    private static void ScriptStop(string url, bool close)
    {
        var root = Path.Combine(Path.GetTempPath(), "valheimjs-web-stop-" + Guid.NewGuid().ToString("N"));
        var folder = Path.Combine(root, "plugins", "probe");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "manifest.ini"), "name=probe\napiVersion=1\n");
        var stop = close ? "api.close(h);" : "api.cancel(h,id);";
        File.WriteAllText(Path.Combine(folder, "shared.js"),
            "let api,h,id;export default {__vjsPlugin:'object',value:{setup:function(ctx){" +
            "api=ctx.host.api.web;h=api.create('" + url + "','{}');" +
            "api.on(h,'data',function(){ctx.host.log('info','unexpected data');});" +
            "id=api.send(h,'GET','/stream','',false,'{}',function(error){ctx.host.log('info',error?'stopped':'unexpected success');});" +
            "},stop:function(){" + stop + "}}};");
        var log = new Log();
        var host = new JsHost(root, ProcessSide.Server, log, bindingFilter: type => type == typeof(WebBindings), webAllowlist: () => "127.0.0.1");
        try
        {
            host.Load();
            Assert(!host.HasErrors, string.Join("; ", host.Errors));
            // Let the response finish off-thread, but do not pump events yet.
            Thread.Sleep(350);
            host.DispatchTo("probe", "stop", "{}");
            var until = DateTime.UtcNow.AddSeconds(5);
            while (!log.Messages.Contains("stopped") && DateTime.UtcNow < until) { host.Tick(); Thread.Sleep(5); }
            Assert(log.Messages.Contains("stopped") && !log.Messages.Contains("unexpected data") && !log.Messages.Contains("unexpected success"),
                "cancel/close failed to reject a finished but undelivered operation");
        }
        finally { host.Dispose(); Directory.Delete(root, true); }
    }

    private static void ScriptSdkRequest(string url)
    {
        var root = Path.Combine(Path.GetTempPath(), "valheimjs-web-sdk-" + Guid.NewGuid().ToString("N"));
        var folder = Path.Combine(root, "plugins", "probe");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "manifest.ini"), "name=probe\napiVersion=1\n");
        var project = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        var sdk = Path.Combine(project, "scripting", "sdk", "index.ts").Replace('\\', '/');
        var source = Path.Combine(root, "entry.ts");
        File.WriteAllText(source, "import {definePlugin,web} from '" + sdk + "';" +
            "export default definePlugin({setup(ctx){const req=web.createRequest('" + url + "');let text='';" +
            "req.on('data',(chunk,meta)=>{text+=chunk;ctx.state.id=meta.requestId;});" +
            "const op=req.get('/stream');op.then(r=>{if(r.requestId!==op.id||r.requestId!==ctx.state.id||text!=='a€b')throw Error('sdk stream');ctx.host.log('info','sdk-ok');}).catch(e=>ctx.host.log('error',String(e)));}});");
        var process = new System.Diagnostics.ProcessStartInfo("bun") { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true, CreateNoWindow = true };
        process.ArgumentList.Add("build"); process.ArgumentList.Add(source); process.ArgumentList.Add("--target=browser"); process.ArgumentList.Add("--format=esm"); process.ArgumentList.Add("--outdir=" + folder); process.ArgumentList.Add("--entry-naming=shared.js");
        using var build = System.Diagnostics.Process.Start(process)!;
        var buildOutput = build.StandardError.ReadToEnd() + build.StandardOutput.ReadToEnd();
        build.WaitForExit();
        Assert(build.ExitCode == 0, "SDK test bundle failed: " + buildOutput);
        var log = new Log();
        var host = new JsHost(root, ProcessSide.Server, log, bindingFilter: type => type == typeof(WebBindings), webAllowlist: () => "127.0.0.1");
        try
        {
            host.Load();
            Assert(!host.HasErrors, string.Join("; ", host.Errors));
            var until = DateTime.UtcNow.AddSeconds(8);
            while (!log.Messages.Contains("sdk-ok") && DateTime.UtcNow < until) { host.Tick(); Thread.Sleep(5); }
            Assert(log.Messages.Contains("sdk-ok"), "SDK Promise did not resolve after streaming: " + string.Join(";", log.Messages));
        }
        finally { host.Dispose(); Directory.Delete(root, true); }
    }

    private static void ScriptBackpressure(string url)
    {
        var root = Path.Combine(Path.GetTempPath(), "valheimjs-web-buffer-" + Guid.NewGuid().ToString("N"));
        var folder = Path.Combine(root, "plugins", "probe");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "manifest.ini"), "name=probe\napiVersion=1\n");
        File.WriteAllText(Path.Combine(folder, "shared.js"),
            "export default {__vjsPlugin:'object',value:{setup:function(ctx){" +
            "var api=ctx.host.api.web,h=api.create('" + url + "','{}'); ctx.state.bytes=0;" +
            "api.on(h,'data',function(chunk){ctx.state.bytes+=chunk.length;ctx.host.log('info','chunk');});" +
            "api.send(h,'GET','/bulk','',false,'{}',function(error){if(error)throw Error(error);ctx.host.log('info','bulk:'+ctx.state.bytes);});" +
            "}}};");
        var log = new Log();
        var host = new JsHost(root, ProcessSide.Server, log, bindingFilter: type => type == typeof(WebBindings), webAllowlist: () => "127.0.0.1");
        try
        {
            host.Load();
            Assert(!host.HasErrors, string.Join("; ", host.Errors));
            var bindingContext = typeof(JsHost).GetField("_bindings", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(host)!;
            var binders = (System.Collections.IEnumerable)bindingContext.GetType().GetField("_binders", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(bindingContext)!;
            var binder = binders.Cast<object>().Single(value => value is WebBindings);
            var events = (System.Collections.Concurrent.ConcurrentQueue<Action>)typeof(WebBindings).GetField("_events", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(binder)!;
            var until = DateTime.UtcNow.AddSeconds(5);
            while (events.Count < 8 && DateTime.UtcNow < until) Thread.Sleep(5);
            Assert(events.Count == 8, "stream buffer did not stop at eight queued chunks");
            host.Tick();
            Assert(log.Messages.Count(value => value == "chunk") <= 32, "web pump exceeded its event budget");
            until = DateTime.UtcNow.AddSeconds(8);
            while (!log.Messages.Contains("bulk:131072") && DateTime.UtcNow < until) { host.Tick(); Thread.Sleep(5); }
            Assert(log.Messages.Contains("bulk:131072"), "buffered streaming did not finish after draining");
        }
        finally { host.Dispose(); Directory.Delete(root, true); }
    }

    private static void ScriptRequest(string url, ProcessSide side)
    {
        var root = Path.Combine(Path.GetTempPath(), "valheimjs-web-" + Guid.NewGuid().ToString("N"));
        var folder = Path.Combine(root, "plugins", "probe");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "manifest.ini"), "name=probe\napiVersion=1\n");
        File.WriteAllText(Path.Combine(folder, "shared.js"),
            "export default {__vjsPlugin:'object',value:{setup:function(ctx){" +
            "var api=ctx.host.api.web; var h=api.create('" + url + "',JSON.stringify({headers:{'X-Test':'default','Content-Type':'application/json'}}));" +
            "var blocked=api.create('http://untrusted.example','{}'); api.on(blocked,'data',function(){}); ctx.host.log('info','created');" +
            "api.send(blocked,'GET','','',false,'{}',function(error){if(!error) throw Error('allowlist bypass');ctx.host.log('info','blocked');});" +
            "ctx.state.text={};ctx.state.head={};api.on(h,'headers',function(info,meta){if(info.status!==200)throw Error('headers');ctx.state.head[meta.requestId]=true;});" +
            "api.on(h,'data',function(chunk,meta){if(!ctx.state.head[meta.requestId])throw Error('header ordering');ctx.state.text[meta.requestId]=(ctx.state.text[meta.requestId]||'')+chunk;});" +
            "api.on(h,'complete',function(result,meta){ctx.host.log('info','complete:'+ctx.state.text[meta.requestId]+':'+meta.requestId);});" +
            "function finish(error,reply){if(error) throw Error(error);var result=JSON.parse(reply);" +
            "if(ctx.state.text[result.requestId]!=='a€b' || result.body!=='') throw Error('stream metadata');ctx.host.log('info','done:'+result.requestId);}" +
            "api.send(h,'GET','/stream','',false,JSON.stringify({headers:{'x-test':'override'}}),finish);" +
            "api.send(h,'GET','/stream','',false,JSON.stringify({headers:{'x-test':'override'}}),finish);" +
            "api.send(h,'POST','?kind=test','{\"hello\":1}',true,JSON.stringify({stream:false}),function(error,reply){" +
            "if(error || JSON.parse(reply).body!=='ok') throw Error('buffered post');ctx.host.log('info','posted');});" +
            "var cancel=api.send(h,'GET','/slow','',false,'{}',function(error){if(!error) throw Error('cancel failed');ctx.host.log('info','cancelled');}); api.cancel(h,cancel);" +
            "}}};");
        var log = new Log();
        var host = new JsHost(root, side, log, bindingFilter: type => type == typeof(WebBindings), webAllowlist: () => "127.0.0.1");
        try
        {
            host.Load();
            Assert(!host.HasErrors, string.Join("; ", host.Errors));
            var until = DateTime.UtcNow.AddSeconds(8);
            while ((log.Messages.Count(message => message.StartsWith("done:")) < 2 || !log.Messages.Contains("blocked") || !log.Messages.Contains("cancelled") || !log.Messages.Contains("posted")) && DateTime.UtcNow < until) { host.Tick(); Thread.Sleep(5); }
            Assert(log.Messages.Contains("created") && log.Messages.Contains("blocked"), "handle construction or deferred allowlist failed");
            Assert(log.Messages.Contains("cancelled"), "JS cancellation did not reject");
            Assert(log.Messages.Contains("posted"), "buffered POST did not complete");
            Assert(log.Messages.Count(message => message.StartsWith("done:")) == 2, "concurrent JS completions were not delivered: " + string.Join(";", log.Messages));
            Assert(log.Messages.Count(message => message.StartsWith("complete:a€b:")) == 2, "JS stream lost data or ordering");
            log.Messages.Clear();
            host.Reload();
            Assert(!host.HasErrors, "reload failed: " + string.Join("; ", host.Errors));
            until = DateTime.UtcNow.AddSeconds(8);
            while ((log.Messages.Count(message => message.StartsWith("done:")) < 2 || !log.Messages.Contains("posted")) && DateTime.UtcNow < until) { host.Tick(); Thread.Sleep(5); }
            Assert(log.Messages.Count(message => message.StartsWith("done:")) == 2 && log.Messages.Contains("posted"), "process web service did not survive plugin reload");
        }
        finally { host.Dispose(); Directory.Delete(root, true); }
    }

    private sealed class Log : IJsLog
    {
        internal readonly List<string> Messages = new();
        public void Write(string level, string plugin, string message) => Messages.Add(message);
    }

    private sealed class Server : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        public readonly System.Collections.Concurrent.ConcurrentQueue<string> Requests = new();
        public string Url { get; }
        public Server()
        {
            _listener.Start();
            Url = "http://127.0.0.1:" + ((IPEndPoint)_listener.LocalEndpoint).Port + "/base";
            _ = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        var client = await _listener.AcceptTcpClientAsync();
                        _ = Task.Run(async () =>
                        {
                            using (client)
                            using (var stream = client.GetStream())
                            {
                                try
                                {
                                    var buffer = new byte[8192];
                                    var count = await stream.ReadAsync(buffer);
                                    var request = Encoding.ASCII.GetString(buffer, 0, count);
                                    while (!request.Contains("\r\n\r\n") && count > 0)
                                    {
                                        count = await stream.ReadAsync(buffer);
                                        request += Encoding.ASCII.GetString(buffer, 0, count);
                                    }
                                    if (request.StartsWith("POST "))
                                        while (!request.EndsWith("{\"hello\":1}") && count > 0)
                                        {
                                            count = await stream.ReadAsync(buffer);
                                            request += Encoding.ASCII.GetString(buffer, 0, count);
                                        }
                                    Requests.Enqueue(request);
                                    if (request.StartsWith("GET /base/slow ")) { await Task.Delay(500); return; }
                                    if (request.StartsWith("GET /base/redirect "))
                                    { await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 302 Found\r\nLocation: http://untrusted.example/\r\nContent-Length: 0\r\nConnection: close\r\n\r\n")); return; }
                                    if (request.StartsWith("GET /base/big "))
                                    {
                                        await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 1048577\r\nConnection: close\r\n\r\n"));
                                        return;
                                    }
                                    if (request.StartsWith("GET /base/large "))
                                    {
                                        await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 1048577\r\nConnection: close\r\n\r\n"));
                                        await stream.WriteAsync(Enumerable.Repeat((byte)'x', 1048577).ToArray());
                                        return;
                                    }
                                    if (request.StartsWith("GET /base/bulk "))
                                    {
                                        await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 131072\r\nConnection: close\r\n\r\n"));
                                        await stream.WriteAsync(Enumerable.Repeat((byte)'x', 131072).ToArray());
                                        return;
                                    }
                                    if (request.StartsWith("GET /base/stream "))
                                    {
                                        await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 5\r\nConnection: close\r\n\r\n"));
                                        foreach (var value in new byte[] { 97, 0xe2, 0x82, 0xac, 98 })
                                        { await stream.WriteAsync(new[] { value }); await Task.Delay(20); }
                                        return;
                                    }
                                    await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok"));
                                }
                                catch (IOException) { }
                            }
                        });
                    }
                }
                catch (SocketException) { }
                catch (ObjectDisposedException) { }
            });
        }
        public void Dispose() => _listener.Stop();
    }
    private static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static void ThrowsCancelled(Action action, string message) { try { action(); } catch (OperationCanceledException) { return; } throw new Exception(message); }
    private static void Throws(Action action, string message) { try { action(); } catch { return; } throw new Exception(message); }
}
