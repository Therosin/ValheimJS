using System.Net;
using System.Net.Sockets;
using System.Text;
using Newtonsoft.Json.Linq;
using ValheimJS.LLM;
using ValheimJS.Bindings;
using ValheimJS.Scripting;
using WebClient = ValheimJS.Core.WebClient;

internal static class LlmProbe
{
    private const string Schema = "{\"type\":\"object\",\"properties\":{\"reply\":{\"type\":\"string\"}},\"required\":[\"reply\"],\"additionalProperties\":false}";
    private static LlmClient.ChatRequest Request(bool stream = false) => new()
    {
        messages = new List<LlmClient.Message> { new() { role = "user", content = "hello" } },
        responseFormat = new LlmClient.Format { type = "json_schema", name = "greeting", schemaJson = Schema },
        stream = stream,
        maxTokens = 64
    };
    internal static int Run()
    {
        try
        {
            using var server = new MockServer();
            using var web = new WebClient(() => "127.0.0.1");
            var chat = new LlmClient(web, "probe", new LlmClient.Settings { baseUrl = server.Url, model = "test", headers = new() { ["Authorization"] = "Bearer test" } });
            var result = chat.ChatAsync(Request(), null, CancellationToken.None).GetAwaiter().GetResult();
            Assert(result.text == "{\"reply\":\"ok\"}" && result.structured && result.status == "completed", "chat structured result");
            var captured = server.Requests.Last();
            var payload = JObject.Parse(captured.Body);
            Assert(captured.Path == "/v1/chat/completions" && captured.Headers.Contains("Authorization: Bearer test", StringComparison.OrdinalIgnoreCase), "chat endpoint or headers");
            Assert((string?)payload["response_format"]?["type"] == "json_schema" && (bool?)payload["response_format"]?["json_schema"]?["strict"] == true && (string?)payload["response_format"]?["json_schema"]?["schema"]?["properties"]?["reply"]?["type"] == "string", "chat schema payload");
            var text = new StringBuilder();
            result = chat.ChatAsync(Request(true), (delta, _) => { text.Append(delta); return Task.CompletedTask; }, CancellationToken.None).GetAwaiter().GetResult();
            Assert(result.text == "{\"reply\":\"ok\"}" && text.ToString() == result.text, "chat stream");

            var responses = new LlmClient(web, "probe", new LlmClient.Settings { baseUrl = server.Url, model = "test", mode = "responses" });
            result = responses.ChatAsync(Request(), null, CancellationToken.None).GetAwaiter().GetResult();
            Assert(result.text == "{\"reply\":\"ok\"}" && result.responseId == "response-id", "responses result");
            captured = server.Requests.Last();
            payload = JObject.Parse(captured.Body);
            Assert(captured.Path == "/v1/responses" && (string?)payload["text"]?["format"]?["type"] == "json_schema" && (string?)payload["text"]?["format"]?["name"] == "greeting" && (bool?)payload["text"]?["format"]?["strict"] == true, "responses schema payload");
            text.Clear();
            result = responses.ChatAsync(Request(true), (delta, _) => { text.Append(delta); return Task.CompletedTask; }, CancellationToken.None).GetAwaiter().GetResult();
            Assert(text.ToString() == "{\"reply\":\"ok\"}" && result.text == text.ToString() && result.status == "completed", "responses stream");

            var refusal = new LlmClient(web, "probe", new LlmClient.Settings { baseUrl = server.Url, model = "refusal" }).ChatAsync(Request(), null, CancellationToken.None).GetAwaiter().GetResult();
            Assert(refusal.refusal == "no" && refusal.text == "", "refusal handling");
            var incomplete = new LlmClient(web, "probe", new LlmClient.Settings { baseUrl = server.Url, model = "incomplete" }).ChatAsync(Request(), null, CancellationToken.None).GetAwaiter().GetResult();
            Assert(incomplete.status == "incomplete", "incomplete handling");
            Throws(() => new LlmClient(web, "probe", new LlmClient.Settings { baseUrl = "http://localhost:1/v1", model = "test" }).ChatAsync(Request(), null, CancellationToken.None).GetAwaiter().GetResult(), "allowlist bypass");
            var bad = Request(); bad.responseFormat!.schemaJson = "{} trailing";
            Throws(() => chat.ChatAsync(bad, null, CancellationToken.None).GetAwaiter().GetResult(), "invalid schema accepted");
            ScriptSdkRequest(server.Url, "test", 10);
            Console.WriteLine("PASS: LLM chat/responses, schema payloads, streamed deltas, refusal, incomplete and web policy");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine("FAIL: LLM probe: " + error); return 1; }
    }

    internal static int Live(string endpoint, string model)
    {
        try
        {
            var host = new Uri(endpoint).IdnHost;
            using var web = new WebClient(() => host);
            var client = new LlmClient(web, "ollama-probe", new LlmClient.Settings { baseUrl = endpoint, model = model, timeoutMs = 120000 });
            var request = Request(true);
            request.temperature = 0;
            request.messages![0].content = "Return a JSON object with reply set to hello.";
            for (var attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    var text = new StringBuilder();
                    var result = client.ChatAsync(request, (delta, _) => { text.Append(delta); return Task.CompletedTask; }, CancellationToken.None).GetAwaiter().GetResult();
                    var parsed = JObject.Parse(result.text);
                    Assert(result.status == "completed" && result.structured && parsed["reply"]?.Type == JTokenType.String && text.ToString() == result.text, "Ollama structured stream");
                    ScriptSdkRequest(endpoint, model, 120);
                    Console.WriteLine("PASS: Ollama structured streaming through native client and bundled JS SDK");
                    return 0;
                }
                catch (OperationCanceledException) when (attempt == 0) { Console.WriteLine("Cold-start timeout; retrying once."); }
            }
            throw new Exception("Ollama request timed out twice.");
        }
        catch (Exception error) { Console.Error.WriteLine("FAIL: Ollama probe: " + error.Message); return 1; }
    }

    private static void ScriptSdkRequest(string endpoint, string model, int seconds)
    {
        var root = Path.Combine(Path.GetTempPath(), "valheimjs-llm-sdk-" + Guid.NewGuid().ToString("N"));
        var folder = Path.Combine(root, "plugins", "probe");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "manifest.ini"), "name=probe\napiVersion=1\n");
        var project = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        var sdk = Path.Combine(project, "scripting", "sdk", "index.ts").Replace('\\', '/');
        var source = Path.Combine(root, "entry.ts");
        File.WriteAllText(source, "import {definePlugin,llm} from " + Newtonsoft.Json.JsonConvert.ToString(sdk) + ";" +
            "export default definePlugin({setup(ctx){const client=llm.createClient({baseUrl:" + Newtonsoft.Json.JsonConvert.ToString(endpoint) + ",model:" + Newtonsoft.Json.JsonConvert.ToString(model) + ",timeoutMs:120000});let text='';" +
            "const op=client.chat({messages:[{role:'user',content:'Return a JSON object with reply set to hello.'}],maxTokens:64,stream:true,responseFormat:{type:'json_schema',name:'greeting',schema:" + Schema + "}});" +
            "op.on('text',delta=>{text+=delta;});op.then(r=>{if(r.status!=='completed'||!r.value||typeof r.value.reply!=='string'||text!==r.text)throw Error('sdk result');ctx.host.log('info','sdk-ok');}).catch(e=>ctx.host.log('error',String(e)));}});");
        var process = new System.Diagnostics.ProcessStartInfo("bun") { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true, CreateNoWindow = true };
        process.ArgumentList.Add("build"); process.ArgumentList.Add(source); process.ArgumentList.Add("--target=browser"); process.ArgumentList.Add("--format=esm"); process.ArgumentList.Add("--outdir=" + folder); process.ArgumentList.Add("--entry-naming=shared.js");
        using var build = System.Diagnostics.Process.Start(process)!;
        var buildOutput = build.StandardError.ReadToEnd() + build.StandardOutput.ReadToEnd();
        build.WaitForExit();
        Assert(build.ExitCode == 0, "SDK bundle failed: " + buildOutput);
        var log = new Log();
        var host = new JsHost(root, ProcessSide.Server, log, bindingFilter: type => type == typeof(LlmBindings), webAllowlist: () => new Uri(endpoint).IdnHost);
        try
        {
            host.Load(); Assert(!host.HasErrors, string.Join("; ", host.Errors));
            var until = DateTime.UtcNow.AddSeconds(seconds);
            while (!log.Messages.Contains("sdk-ok") && !log.Failed && DateTime.UtcNow < until) { host.Tick(); Thread.Sleep(5); }
            Assert(log.Messages.Contains("sdk-ok"), "SDK streaming call failed: " + string.Join(";", log.Messages));
        }
        finally { host.Dispose(); Directory.Delete(root, true); }
    }
    private sealed class Log : IJsLog
    {
        internal readonly List<string> Messages = new();
        internal bool Failed;
        public void Write(string level, string plugin, string message) { Messages.Add(message); if (level == "error") Failed = true; }
    }

    private sealed class MockServer : IDisposable
    {
        internal sealed record RequestRecord(string Path, string Headers, string Body);
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        internal readonly System.Collections.Concurrent.ConcurrentQueue<RequestRecord> Requests = new();
        internal string Url { get; }
        internal MockServer()
        {
            _listener.Start(); Url = "http://127.0.0.1:" + ((IPEndPoint)_listener.LocalEndpoint).Port + "/v1";
            _ = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        var client = await _listener.AcceptTcpClientAsync();
                        _ = Task.Run(async () =>
                        {
                            using (client) using (var stream = client.GetStream())
                            {
                                try
                                {
                                    var bytes = new byte[4096];
                                    using var buffer = new MemoryStream();
                                    string header;
                                    while (true)
                                    {
                                        var count = await stream.ReadAsync(bytes); if (count == 0) return;
                                        buffer.Write(bytes, 0, count); header = Encoding.UTF8.GetString(buffer.ToArray());
                                        if (header.Contains("\r\n\r\n")) break;
                                    }
                                    var index = header.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                                    var headers = header.Substring(0, index);
                                    var lengthLine = headers.Split("\r\n").First(line => line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
                                    var length = int.Parse(lengthLine.Substring(lengthLine.IndexOf(':') + 1).Trim());
                                    while (buffer.Length < index + 4 + length) { var count = await stream.ReadAsync(bytes); if (count == 0) return; buffer.Write(bytes, 0, count); }
                                    var body = Encoding.UTF8.GetString(buffer.ToArray(), index + 4, length);
                                    var path = headers.Split(' ')[1];
                                    Requests.Enqueue(new RequestRecord(path, headers, body));
                                    var payload = JObject.Parse(body);
                                    var responses = path.EndsWith("/responses");
                                    var streaming = (bool?)payload["stream"] == true;
                                    var model = (string?)payload["model"];
                                    var text = streaming ? StreamPayload(responses) : model == "refusal"
                                        ? "{\"choices\":[{\"message\":{\"refusal\":\"no\"},\"finish_reason\":\"stop\"}]}"
                                        : model == "incomplete" ? "{\"choices\":[{\"message\":{\"content\":\"{\"},\"finish_reason\":\"length\"}]}"
                                        : responses ? "{\"id\":\"response-id\",\"status\":\"completed\",\"output\":[{\"type\":\"message\",\"content\":[{\"type\":\"output_text\",\"text\":\"{\\\"reply\\\":\\\"ok\\\"}\"}]}]}"
                                        : "{\"id\":\"chat-id\",\"choices\":[{\"message\":{\"content\":\"{\\\"reply\\\":\\\"ok\\\"}\"},\"finish_reason\":\"stop\"}]}";
                                    var data = Encoding.UTF8.GetBytes(text);
                                    await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: " + (streaming ? "text/event-stream" : "application/json") + "\r\nContent-Length: " + data.Length + "\r\nConnection: close\r\n\r\n"));
                                    for (var offset = 0; offset < data.Length; offset += 13) { var count = Math.Min(13, data.Length - offset); await stream.WriteAsync(data.AsMemory(offset, count)); }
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
        private static string StreamPayload(bool responses) => responses
            ? "data: {\"type\":\"response.created\",\"delta\":{\"ignored\":true}}\n\n" +
              "data: {\"type\":\"response.output_text.delta\",\"delta\":\"{\\\"reply\\\":\"}\n\n" +
              "data: {\"type\":\"response.output_text.delta\",\"delta\":\"\\\"ok\\\"}\"}\n\n" +
              "data: {\"type\":\"response.completed\",\"response\":{\"id\":\"response-id\",\"status\":\"completed\"}}\n\n"
            : "data: {\"id\":\"chat-id\",\"choices\":[{\"delta\":{\"content\":\"{\\\"reply\\\":\"}}]}\r\n\r\n" +
              "data: {\"choices\":[{\"delta\":{\"content\":\"\\\"ok\\\"}\"},\"finish_reason\":\"stop\"}]}\r\n\r\n" +
              "data: [DONE]\r\n\r\n";
        public void Dispose() => _listener.Stop();
    }
    private static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static void Throws(Action action, string message) { try { action(); } catch { return; } throw new Exception(message); }
}
