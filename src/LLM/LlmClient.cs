using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ValheimJS.Core;
using ValheimJS.Networking;

namespace ValheimJS.LLM;

/// <summary>OpenAI-compatible text client; transport, policy and lifetime are supplied by the host.</summary>
public sealed class LlmClient
{
    [DataContract] public sealed class Settings
    {
        [DataMember] public string baseUrl { get; set; } = "";
        [DataMember] public string model { get; set; } = "";
        [DataMember] public string? mode { get; set; }
        [DataMember] public Dictionary<string, string>? headers { get; set; }
        [DataMember] public int? timeoutMs { get; set; }
    }
    [DataContract] public sealed class Message
    {
        [DataMember] public string role { get; set; } = "";
        [DataMember] public string content { get; set; } = "";
    }
    [DataContract] public sealed class Format
    {
        [DataMember] public string? type { get; set; }
        [DataMember] public string? name { get; set; }
        // JSON text avoids an untyped CLR object crossing the native boundary.
        [DataMember] public string? schemaJson { get; set; }
        [DataMember] public bool? strict { get; set; }
    }
    [DataContract] public sealed class ChatRequest
    {
        [DataMember] public List<Message>? messages { get; set; }
        [DataMember] public Format? responseFormat { get; set; }
        [DataMember] public bool? stream { get; set; }
        [DataMember] public int? maxTokens { get; set; }
        [DataMember] public double? temperature { get; set; }
        [DataMember] public Dictionary<string, string>? headers { get; set; }
        [DataMember] public int? timeoutMs { get; set; }
    }
    [DataContract] public sealed class Result
    {
        [DataMember] public string text { get; set; } = "";
        [DataMember] public string? refusal { get; set; }
        [DataMember] public string status { get; set; } = "completed";
        [DataMember] public string? finishReason { get; set; }
        [DataMember] public string? responseId { get; set; }
        [DataMember] public bool structured { get; set; }
    }
    [DataContract] private sealed class Envelope
    {
        [DataMember] public string? id { get; set; }
        [DataMember] public string? status { get; set; }
        [DataMember] public List<Choice>? choices { get; set; }
        [DataMember] public List<Output>? output { get; set; }
    }
    [DataContract] private sealed class Choice
    {
        [DataMember] public MessagePart? message { get; set; }
        [DataMember] public MessagePart? delta { get; set; }
        [DataMember(Name = "finish_reason")] public string? finishReason { get; set; }
    }
    [DataContract] private sealed class MessagePart
    {
        [DataMember] public string? content { get; set; }
        [DataMember] public string? refusal { get; set; }
    }
    [DataContract] private sealed class Output
    {
        [DataMember] public string? type { get; set; }
        [DataMember] public List<Content>? content { get; set; }
    }
    [DataContract] private sealed class Content
    {
        [DataMember] public string? type { get; set; }
        [DataMember] public string? text { get; set; }
        [DataMember] public string? refusal { get; set; }
    }
    [DataContract] private sealed class StreamEvent
    {
        [DataMember] public string? id { get; set; }
        [DataMember] public string? type { get; set; }
        [DataMember] public string? delta { get; set; }
        [DataMember] public List<Choice>? choices { get; set; }
        [DataMember] public Envelope? response { get; set; }
    }
    [DataContract] private sealed class EventKind
    {
        [DataMember] public string? type { get; set; }
    }

    private readonly WebClient _web;
    private readonly string _owner;
    private readonly Settings _settings;
    public LlmClient(WebClient web, string owner, Settings settings)
    {
        _web = web ?? throw new ArgumentNullException(nameof(web));
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    public async Task<Result> ChatAsync(ChatRequest request, Func<string, CancellationToken, Task>? onText, CancellationToken cancellation)
    {
        if (request == null) throw new ArgumentNullException(nameof(request));
        var mode = _settings.mode ?? "chat";
        if (mode != "chat" && mode != "responses") throw new ArgumentException("llm: mode must be chat or responses.");
        if (string.IsNullOrWhiteSpace(_settings.model)) throw new ArgumentException("llm: model is required.");
        if (request.messages == null || request.messages.Count == 0) throw new ArgumentException("llm: at least one message is required.");
        if (request.messages.Any(message => message == null || string.IsNullOrWhiteSpace(message.role) || message.content == null)) throw new ArgumentException("llm: each message needs a role and text content.");
        if (request.maxTokens.HasValue && request.maxTokens <= 0) throw new ArgumentException("llm: maxTokens must be positive.");
        if (request.temperature.HasValue && (double.IsNaN(request.temperature.Value) || double.IsInfinity(request.temperature.Value))) throw new ArgumentException("llm: temperature must be finite.");
        var format = request.responseFormat?.type ?? "text";
        if (format != "text" && format != "json_object" && format != "json_schema") throw new ArgumentException("llm: unsupported response format.");
        if (format == "json_schema")
        {
            if (string.IsNullOrWhiteSpace(request.responseFormat?.name) || string.IsNullOrWhiteSpace(request.responseFormat?.schemaJson)) throw new ArgumentException("llm: schema name and schema are required.");
            ValidateJson(request.responseFormat!.schemaJson!, true);
        }
        var stream = request.stream ?? false;
        if (!stream && onText != null) throw new ArgumentException("llm: a text callback requires streaming.");
        var body = BuildRequest(request, mode, format, stream);
        var http = new WebClient.RequestOptions { Body = body, TimeoutMs = request.timeoutMs ?? _settings.timeoutMs ?? 180000 };
        if (_settings.headers != null) foreach (var header in _settings.headers) http.Headers[header.Key] = header.Value;
        if (request.headers != null) foreach (var header in request.headers) http.Headers[header.Key] = header.Value;
        http.Headers["Content-Type"] = "application/json";
        http.Headers["Accept"] = stream ? "text/event-stream" : "application/json";
        var parser = stream ? new EventStream(mode, onText, cancellation) : null;
        var status = 0;
        var response = await _web.SendAsync(_owner, _settings.baseUrl, mode == "chat" ? "chat/completions" : "responses", "POST", http,
            parser == null ? null : async (chunk, token) => { if (status >= 200 && status < 300) await parser.FeedAsync(chunk, token).ConfigureAwait(false); },
            cancellation, (head, _) => { status = head.Status; return Task.CompletedTask; }).ConfigureAwait(false);
        if (!response.Ok) throw new InvalidOperationException("llm: HTTP " + response.Status + ".");
        var result = parser == null ? ParseResponse(response.Body, mode) : await parser.FinishAsync(cancellation).ConfigureAwait(false);
        result.structured = format != "text";
        if (result.structured && result.refusal == null && result.status == "completed") ValidateJson(result.text, false);
        return result;
    }

    private string BuildRequest(ChatRequest request, string mode, string format, bool stream)
    {
        var body = new JObject { ["model"] = _settings.model, [mode == "chat" ? "messages" : "input"] = JArray.FromObject(request.messages!), ["stream"] = stream };
        if (request.maxTokens.HasValue) body[mode == "chat" ? "max_tokens" : "max_output_tokens"] = request.maxTokens.Value;
        if (request.temperature.HasValue) body["temperature"] = request.temperature.Value;
        if (format != "text")
        {
            JObject value;
            if (format == "json_object") value = new JObject { ["type"] = "json_object" };
            else
            {
                var schema = new JObject { ["name"] = request.responseFormat!.name, ["strict"] = request.responseFormat.strict ?? true, ["schema"] = JObject.Parse(request.responseFormat.schemaJson!) };
                value = mode == "chat" ? new JObject { ["type"] = "json_schema", ["json_schema"] = schema }
                    : new JObject { ["type"] = "json_schema", ["name"] = request.responseFormat.name, ["strict"] = request.responseFormat.strict ?? true, ["schema"] = schema["schema"] };
            }
            if (mode == "chat") body["response_format"] = value;
            else body["text"] = new JObject { ["format"] = value };
        }
        return body.ToString(Formatting.None);
    }

    private static Result ParseResponse(string json, string mode)
    {
        var envelope = NetworkJson.Read<Envelope>(json) ?? throw new InvalidOperationException("llm: empty response.");
        var result = new Result { responseId = envelope.id };
        if (mode == "chat")
        {
            var choice = envelope.choices?.FirstOrDefault() ?? throw new InvalidOperationException("llm: response has no choice.");
            if (choice.message == null) throw new InvalidOperationException("llm: response has no message.");
            result.text = choice.message.content ?? "";
            result.refusal = choice.message.refusal;
            result.finishReason = choice.finishReason;
            result.status = choice.finishReason == "length" || choice.finishReason == "content_filter" ? "incomplete" : "completed";
        }
        else
        {
            result.status = envelope.status ?? "completed";
            var text = new StringBuilder();
            foreach (var item in envelope.output ?? new List<Output>())
                if (item.type == "message") foreach (var part in item.content ?? new List<Content>())
                {
                    if (part.type == "output_text") text.Append(part.text);
                    else if (part.type == "refusal") result.refusal = (result.refusal ?? "") + part.refusal;
                }
            result.text = text.ToString();
        }
        if (result.text.Length == 0 && result.refusal == null && result.status == "completed") throw new InvalidOperationException("llm: response contains no text or refusal.");
        return result;
    }

    private static void ValidateJson(string json, bool requireObject)
    {
        if (Encoding.UTF8.GetByteCount(json) > 262144 && requireObject) throw new ArgumentException("llm: schema is too large.");
        try
        {
            using var reader = new JsonTextReader(new StringReader(json)) { MaxDepth = 64, DateParseHandling = DateParseHandling.None };
            var value = JToken.ReadFrom(reader);
            if (requireObject && value.Type != JTokenType.Object) throw new ArgumentException("llm: schema must be a JSON object.");
            if (reader.Read()) throw new ArgumentException("llm: JSON has trailing content.");
        }
        catch (JsonException error) { throw new ArgumentException("llm: invalid JSON.", error); }
    }

    private sealed class EventStream
    {
        private readonly string _mode;
        private readonly Func<string, CancellationToken, Task>? _onText;
        private readonly StringBuilder _pending = new(), _event = new(), _text = new(), _refusal = new();
        private bool _terminal;
        private string? _finishReason, _id, _status;
        internal EventStream(string mode, Func<string, CancellationToken, Task>? onText, CancellationToken _) { _mode = mode; _onText = onText; }
        internal async Task FeedAsync(string chunk, CancellationToken cancellation)
        {
            _pending.Append(chunk);
            if (_pending.Length > 262144) throw new InvalidOperationException("llm: streaming line is too large.");
            while (true)
            {
                var current = _pending.ToString();
                var newline = current.IndexOf('\n');
                if (newline < 0) break;
                var line = current.Substring(0, newline).TrimEnd('\r');
                _pending.Remove(0, newline + 1);
                if (line.Length == 0) { await DispatchAsync(cancellation).ConfigureAwait(false); continue; }
                if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                if (_event.Length > 0) _event.Append('\n');
                _event.Append(line.Length > 5 && line[5] == ' ' ? line.Substring(6) : line.Substring(5));
                if (_event.Length > 262144) throw new InvalidOperationException("llm: streaming event is too large.");
            }
        }
        private async Task DispatchAsync(CancellationToken cancellation)
        {
            if (_event.Length == 0) return;
            var data = _event.ToString(); _event.Clear();
            if (data == "[DONE]") { _terminal = true; return; }
            if (_mode == "responses")
            {
                var kind = NetworkJson.Read<EventKind>(data)?.type;
                if (kind != "response.output_text.delta" && kind != "response.refusal.delta" &&
                    kind != "response.completed" && kind != "response.incomplete" && kind != "response.failed" && kind != "error") return;
            }
            var item = NetworkJson.Read<StreamEvent>(data) ?? throw new InvalidOperationException("llm: malformed streaming event.");
            _id = item.id ?? item.response?.id ?? _id;
            string? delta = null;
            if (_mode == "chat")
            {
                var choice = item.choices?.FirstOrDefault();
                delta = choice?.delta?.content;
                if (choice?.delta?.refusal != null) _refusal.Append(choice.delta.refusal);
                if (choice?.finishReason != null) _finishReason = choice.finishReason;
            }
            else
            {
                if (item.type == "response.output_text.delta") delta = item.delta;
                else if (item.type == "response.refusal.delta") _refusal.Append(item.delta);
                else if (item.type == "response.completed" || item.type == "response.incomplete" || item.type == "response.failed")
                { _terminal = true; _status = item.response?.status ?? item.type.Substring("response.".Length); }
                else if (item.type == "error") throw new InvalidOperationException("llm: provider reported a streaming error.");
            }
            if (delta != null)
            {
                _text.Append(delta);
                if (_text.Length > 1048576) throw new InvalidOperationException("llm: output is too large.");
                if (_onText != null) await _onText(delta, cancellation).ConfigureAwait(false);
            }
            if (_refusal.Length > 1048576) throw new InvalidOperationException("llm: refusal is too large.");
        }
        internal async Task<Result> FinishAsync(CancellationToken cancellation)
        {
            if (_pending.Length != 0) { _pending.Append('\n'); await FeedAsync("", cancellation).ConfigureAwait(false); }
            await DispatchAsync(cancellation).ConfigureAwait(false);
            if (!_terminal) throw new InvalidOperationException("llm: stream ended without a completion event.");
            var result = new Result { text = _text.ToString(), refusal = _refusal.Length == 0 ? null : _refusal.ToString(), finishReason = _finishReason, responseId = _id,
                status = _status ?? (_finishReason == "length" || _finishReason == "content_filter" ? "incomplete" : "completed") };
            if (result.text.Length == 0 && result.refusal == null && result.status == "completed") throw new InvalidOperationException("llm: stream contains no text or refusal.");
            return result;
        }
    }
}
