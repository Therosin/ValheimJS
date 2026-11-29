using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;
using ValheimJS.Networking;
using ValheimJS.Scripting.Binding;

namespace ValheimJS.Bindings;

[JsBinder("web", Phase = JsBindPhase.Engine, Order = 35,
    Description = "Reusable, allowlisted HTTP request handles.")]
internal sealed class WebBindings : ScopedBindings<int, WebBindings.Handle>
{
    [DataContract]
    private sealed class Options
    {
        [DataMember] public Dictionary<string, string>? headers { get; set; }
        [DataMember] public int? timeoutMs { get; set; }
        [DataMember] public bool? stream { get; set; }
        [DataMember] public long? maxStreamedBytes { get; set; }
    }
    [DataContract]
    private sealed class Reply
    {
        [DataMember] public int status { get; set; }
        [DataMember] public bool ok { get; set; }
        [DataMember] public string body { get; set; } = "";
        [DataMember] public Dictionary<string, string> headers { get; set; } = new();
        [DataMember] public int requestId { get; set; }
    }
    internal sealed class Handle
    {
        public string Owner = "";
        public int Id;
        public string BaseUrl = "";
        public string Defaults = "{}";
        public bool Active = true;
        public bool Closed;
        public readonly Dictionary<int, (string Event, JsCallback Callback)> Listeners = new();
        public readonly Dictionary<int, Operation> Operations = new();
    }
    internal sealed class Operation
    {
        public int Id;
        public Handle Handle = null!;
        public JsCallback Done = null!;
        public readonly object Gate = new();
        public readonly CancellationTokenSource Cancellation = new();
        public readonly SemaphoreSlim Slots = new(8, 8);
        public bool Finished;
        public bool Cancelled;
    }
    private readonly ConcurrentQueue<Action> _events = new();
    private readonly HashSet<Operation> _active = new();
    private int _nextHandle, _nextListener, _nextOperation;
    public WebBindings(JsBindingContext context) : base(context) { }

    [JsBinding(Scoped = true, Description = "Creates a local reusable request handle; does not access the network.")]
    public int Create(string plugin, string baseUrl, string defaultsJson)
    {
        if (For(plugin).Count >= 128) throw new InvalidOperationException("web: too many request handles.");
        var id = ++_nextHandle;
        For(plugin)[id] = new Handle { Owner = plugin, Id = id, BaseUrl = baseUrl, Defaults = defaultsJson };
        return id;
    }

    [JsBinding(Scoped = true, Description = "Registers a headers, data, complete or error listener on a handle.")]
    public int On(string plugin, int handle, string eventName, JsCallback callback)
    {
        if (eventName != "headers" && eventName != "data" && eventName != "complete" && eventName != "error") throw new ArgumentException("web: unsupported event.");
        var target = Require(plugin, handle, "web handle");
        if (target.Closed) throw new InvalidOperationException("web: handle is closed.");
        if (target.Listeners.Count >= 64) throw new InvalidOperationException("web: too many listeners.");
        var id = ++_nextListener;
        target.Listeners.Add(id, (eventName, callback));
        return id;
    }

    [JsBinding(Scoped = true, Description = "Removes a listener from a handle.")]
    public void Off(string plugin, int handle, int listener)
    {
        if (TryGet(plugin, handle, out var target)) target.Listeners.Remove(listener);
    }

    [JsBinding(Scoped = true, Description = "Starts an operation and returns its id; completion callback runs on the host thread.")]
    public int Send(string plugin, int handle, string method, string path, string body, bool hasBody, string optionsJson, JsCallback callback)
    {
        var target = Require(plugin, handle, "web handle");
        if (target.Closed) throw new InvalidOperationException("web: handle is closed.");
        if (_active.Count >= 64 || _active.Count(value => value.Handle.Owner == plugin) >= 8)
            throw new InvalidOperationException("web: too many pending requests.");
        if (target.Defaults.Length > 1048576 || optionsJson.Length > 1048576) throw new ArgumentException("web: options exceed the size limit.");
        var defaults = NetworkJson.Read<Options>(target.Defaults) ?? throw new ArgumentException("web: defaults must be an object.");
        var overrides = NetworkJson.Read<Options>(optionsJson) ?? throw new ArgumentException("web: options must be an object.");
        var options = new Core.WebClient.RequestOptions { TimeoutMs = overrides.timeoutMs ?? defaults.timeoutMs ?? 30000, MaxStreamedBytes = overrides.maxStreamedBytes ?? defaults.maxStreamedBytes, Body = hasBody ? body : null };
        if (defaults.headers != null) foreach (var pair in defaults.headers) options.Headers[pair.Key] = pair.Value;
        if (overrides.headers != null) foreach (var pair in overrides.headers) options.Headers[pair.Key] = pair.Value;
        var streaming = overrides.stream ?? defaults.stream ?? target.Listeners.Values.Any(listener => listener.Event == "data");
        var reportHeaders = target.Listeners.Values.Any(listener => listener.Event == "headers");
        var operation = new Operation { Id = ++_nextOperation, Handle = target, Done = callback };
        target.Operations.Add(operation.Id, operation);
        _active.Add(operation);
        var token = operation.Cancellation.Token;
        var transport = Context.Web;
        _ = Task.Run(async () =>
        {
            Core.WebClient.Response? response = null;
            string? error = null;
            try
            {
                response = await transport.SendAsync(plugin, target.BaseUrl, path, method, options,
                    streaming ? async (chunk, cancellation) =>
                    {
                        await operation.Slots.WaitAsync(cancellation).ConfigureAwait(false);
                        _events.Enqueue(() =>
                        {
                            try { if (target.Active && !operation.Cancelled) Emit(target, "data", chunk, operation.Id, false); }
                            finally { operation.Slots.Release(); }
                        });
                    } : null, token, reportHeaders ? (head, _) =>
                    {
                        var headerJson = NetworkJson.Write(new Reply { status = head.Status, ok = head.Ok, headers = head.Headers, requestId = operation.Id });
                        _events.Enqueue(() => { if (target.Active && !operation.Cancelled) Emit(target, "headers", headerJson, operation.Id, true); });
                        return Task.CompletedTask;
                    } : null).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { error = "web: request timed out or was cancelled."; }
            catch (Exception exception) { error = "web: " + exception.Message; }
            lock (operation.Gate) { operation.Finished = true; operation.Cancellation.Dispose(); }
            var json = response == null ? null : NetworkJson.Write(new Reply { status = response.Status, ok = response.Ok, body = response.Body, headers = response.Headers, requestId = operation.Id });
            _events.Enqueue(() =>
            {
                target.Operations.Remove(operation.Id);
                _active.Remove(operation);
                if (!target.Active) return;
                if (target.Closed && target.Operations.Count == 0) Remove(target.Owner, target.Id, out _);
                var failure = operation.Cancelled ? "web: request was cancelled." : error;
                var reply = failure == null ? json : null;
                Emit(target, failure == null ? "complete" : "error", failure ?? reply!, operation.Id, failure == null);
                operation.Done.Invoke(failure, reply);
            });
        });
        return operation.Id;
    }

    [JsBinding(Scoped = true, Description = "Cancels one operation on this handle.")]
    public bool Cancel(string plugin, int handle, int requestId)
    {
        if (!TryGet(plugin, handle, out var target)) return false;
        if (!target.Operations.TryGetValue(requestId, out var operation)) return false;
        lock (operation.Gate)
        {
            if (operation.Cancelled) return false;
            operation.Cancelled = true;
            if (!operation.Finished) operation.Cancellation.Cancel();
            return true;
        }
    }

    [JsBinding(Scoped = true, Description = "Closes a handle and cancels its operations.")]
    public void Close(string plugin, int handle)
    {
        if (!TryGet(plugin, handle, out var target)) return;
        if (target.Closed) return;
        target.Closed = true;
        target.Listeners.Clear();
        foreach (var operation in target.Operations.Values)
            lock (operation.Gate) { operation.Cancelled = true; if (!operation.Finished) operation.Cancellation.Cancel(); }
        if (target.Operations.Count == 0) Remove(plugin, handle, out _);
    }

    public override void Pump()
    {
        for (var i = 0; i < 32 && _events.TryDequeue(out var action); i++)
        {
            try { action(); }
            catch (Exception exception) { Context.Log("warn", "web callback failed: " + exception.Message); }
        }
    }

    private void Emit(Handle handle, string eventName, string value, int requestId, bool json)
    {
        foreach (var listener in handle.Listeners.Values.Where(item => item.Event == eventName).ToArray())
        {
            try
            {
                var metadata = listener.Callback.Parse("{\"requestId\":" + requestId + "}");
                listener.Callback.Invoke(json ? listener.Callback.Parse(value) : value, metadata);
            }
            catch (Exception error) { Context.Log("warn", "web listener failed: " + error.Message); }
        }
    }

    protected override void OnRelease(Handle target)
    {
        target.Active = false;
        foreach (var operation in target.Operations.Values)
        {
            _active.Remove(operation);
            lock (operation.Gate) if (!operation.Finished) { operation.Cancelled = true; operation.Cancellation.Cancel(); }
        }
        target.Listeners.Clear();
        target.Operations.Clear();
    }

    public override void Release(string plugin)
    {
        base.Release(plugin);
        Context.Web.Release(plugin);
    }
}
