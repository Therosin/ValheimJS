using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ValheimJS.LLM;
using ValheimJS.Networking;
using ValheimJS.Scripting.Binding;

namespace ValheimJS.Bindings;

[JsBinder("llm", Phase = JsBindPhase.Engine, Order = 36, Description = "OpenAI-compatible text clients over the host web service.")]
internal sealed class LlmBindings : ScopedBindings<int, LlmBindings.Client>
{
    internal sealed class Client
    {
        public int Id;
        public string Owner = "";
        public LlmClient Native = null!;
        public bool Active = true, Closed;
        public Dictionary<int, Operation> Operations = new();
    }
    internal sealed class Operation
    {
        public int Id;
        public Client Client = null!;
        public JsCallback Done = null!;
        public readonly object Gate = new();
        public readonly CancellationTokenSource Cancellation = new();
        public readonly SemaphoreSlim Slots = new(8, 8);
        public readonly Dictionary<int, (string Event, JsCallback Callback)> Listeners = new();
        public bool Finished, Cancelled;
    }
    private readonly ConcurrentQueue<Action> _events = new();
    private readonly HashSet<Operation> _active = new();
    private int _nextClient, _nextOperation, _nextListener;
    public LlmBindings(JsBindingContext context) : base(context) { }

    [JsBinding(Scoped = true, Description = "Creates a local LLM client using caller-supplied endpoint, model and headers.")]
    public int Create(string plugin, string settingsJson)
    {
        if (settingsJson.Length > 1048576) throw new ArgumentException("llm: settings are too large.");
        if (For(plugin).Count >= 128) throw new InvalidOperationException("llm: too many clients.");
        var settings = NetworkJson.Read<LlmClient.Settings>(settingsJson) ?? throw new ArgumentException("llm: settings must be an object.");
        var id = ++_nextClient;
        For(plugin)[id] = new Client { Id = id, Owner = plugin, Native = new LlmClient(Context.Web, plugin, settings) };
        return id;
    }

    [JsBinding(Scoped = true, Description = "Starts a completion; callback(error, resultJson) runs on the host thread.")]
    public int Chat(string plugin, int client, string requestJson, JsCallback done)
    {
        var target = Require(plugin, client, "llm client");
        if (target.Closed) throw new InvalidOperationException("llm: client is closed.");
        if (_active.Count >= 64 || _active.Count(value => value.Client.Owner == plugin) >= 8) throw new InvalidOperationException("llm: too many pending operations.");
        if (requestJson.Length > 1048576) throw new ArgumentException("llm: request is too large.");
        var request = NetworkJson.Read<LlmClient.ChatRequest>(requestJson) ?? throw new ArgumentException("llm: request must be an object.");
        var operation = new Operation { Id = ++_nextOperation, Client = target, Done = done };
        target.Operations.Add(operation.Id, operation);
        _active.Add(operation);
        var token = operation.Cancellation.Token;
        _ = Task.Run(async () =>
        {
            LlmClient.Result? result = null;
            string? error = null;
            try
            {
                result = await target.Native.ChatAsync(request, request.stream == true ? async (text, cancellation) =>
                {
                    await operation.Slots.WaitAsync(cancellation).ConfigureAwait(false);
                    _events.Enqueue(() =>
                    {
                        try { if (target.Active && !operation.Cancelled) Emit(operation, "text", text, false); }
                        finally { operation.Slots.Release(); }
                    });
                } : null, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { error = "llm: request timed out or was cancelled."; }
            catch (Exception exception) { error = "llm: " + exception.Message; }
            lock (operation.Gate) { operation.Finished = true; operation.Cancellation.Dispose(); }
            var json = result == null ? null : NetworkJson.Write(result);
            _events.Enqueue(() =>
            {
                target.Operations.Remove(operation.Id);
                _active.Remove(operation);
                if (!target.Active) return;
                if (target.Closed && target.Operations.Count == 0) Remove(target.Owner, target.Id, out _);
                var failure = operation.Cancelled ? "llm: request was cancelled." : error;
                var reply = failure == null ? json : null;
                Emit(operation, failure == null ? "complete" : "error", failure ?? reply!, failure == null);
                operation.Done.Invoke(failure, reply);
            });
        });
        return operation.Id;
    }

    [JsBinding(Scoped = true, Description = "Subscribes to text, complete or error events for an operation.")]
    public int On(string plugin, int client, int operation, string eventName, JsCallback callback)
    {
        if (eventName != "text" && eventName != "complete" && eventName != "error") throw new ArgumentException("llm: unsupported event.");
        var target = Require(plugin, client, "llm client");
        if (target.Closed) throw new InvalidOperationException("llm: client is closed.");
        if (!target.Operations.TryGetValue(operation, out var pending)) throw new InvalidOperationException("llm: operation is not active.");
        if (pending.Listeners.Count >= 64) throw new InvalidOperationException("llm: too many listeners.");
        var id = ++_nextListener;
        pending.Listeners.Add(id, (eventName, callback));
        return id;
    }

    [JsBinding(Scoped = true, Description = "Removes an operation listener.")]
    public void Off(string plugin, int client, int operation, int listener)
    {
        if (TryGet(plugin, client, out var target) && target.Operations.TryGetValue(operation, out var pending)) pending.Listeners.Remove(listener);
    }
    [JsBinding(Scoped = true, Description = "Cancels one completion.")]
    public bool Cancel(string plugin, int client, int operation)
    {
        if (!TryGet(plugin, client, out var target) || !target.Operations.TryGetValue(operation, out var pending)) return false;
        lock (pending.Gate)
        {
            if (pending.Cancelled) return false;
            pending.Cancelled = true;
            if (!pending.Finished) pending.Cancellation.Cancel();
            return true;
        }
    }
    [JsBinding(Scoped = true, Description = "Closes a client and cancels its operations.")]
    public void Close(string plugin, int client)
    {
        if (!TryGet(plugin, client, out var target) || target.Closed) return;
        target.Closed = true;
        foreach (var pending in target.Operations.Values)
        {
            pending.Listeners.Clear();
            lock (pending.Gate) { pending.Cancelled = true; if (!pending.Finished) pending.Cancellation.Cancel(); }
        }
        if (target.Operations.Count == 0) Remove(plugin, client, out _);
    }
    public override void Pump()
    {
        for (var i = 0; i < 32 && _events.TryDequeue(out var action); i++)
            try { action(); } catch (Exception exception) { Context.Log("warn", "llm callback failed: " + exception.Message); }
    }
    private void Emit(Operation pending, string eventName, string value, bool json)
    {
        foreach (var listener in pending.Listeners.Values.Where(item => item.Event == eventName).ToArray())
            try { listener.Callback.Invoke(json ? listener.Callback.Parse(value) : value); }
            catch (Exception error) { Context.Log("warn", "llm listener failed: " + error.Message); }
    }
    protected override void OnRelease(Client target)
    {
        target.Active = false;
        foreach (var pending in target.Operations.Values)
        {
            _active.Remove(pending);
            lock (pending.Gate) if (!pending.Finished) { pending.Cancelled = true; pending.Cancellation.Cancel(); }
            pending.Listeners.Clear();
        }
        target.Operations.Clear();
    }
}
