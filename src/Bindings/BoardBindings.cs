using System;
using System.Collections.Generic;
using System.Linq;
using Jint;
using Jint.Native;
using Jint.Runtime.Interop;
using ValheimJS.Scripting.Binding;
using ValheimJS.Scripting.Types;
using ValheimJS.Utils;

namespace ValheimJS.Bindings;

/// <summary>
/// Plugin-scoped and world-shared reactive blackboard: key/value state, named signals, isolated
/// channels, post-commit middleware and pre-commit interceptors.
/// </summary>
[JsBinder("board", Phase = JsBindPhase.Engine, Order = 35,
    Description = "Reactive blackboard: local plugin scopes, shared world channels, signals and middleware.")]
internal sealed class BoardBindings : JsBindings
{
    private readonly Dictionary<string, Blackboard> _boards = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<int, BoardSubscription>> _boardSubscriptions = new(StringComparer.Ordinal);
    private int _nextBoardSubscription;

    private sealed class BoardSubscription
    {
        internal Action Remove = () => { };
    }

    public BoardBindings(JsBindingContext context) : base(context)
    {
    }

    [JsBinding(Scoped = true, ReturnKind = JsReturnKind.Native, Returns = "unknown",
        Description = "Reads a blackboard scope. Empty channel is this plugin's local root; @local/<name> is a local channel; @shared or @shared/<name> is the world-shared board.")]
    public JsValue Get(string plugin, string key, [JsNullable] string? channel) =>
        Board(plugin, channel).TryGetRaw(key, out var value) ? ToJs(value) : JsValue.Null;

    [JsBinding(Scoped = true,
        Description = "Sets a blackboard scope value. See get for scope syntax.")]
    public void Set(string plugin, string key, JsValue value, [JsNullable] string? channel) =>
        Board(plugin, channel).Set(key, FromJs(value));

    [JsBinding(Scoped = true, Description = "True when the blackboard scope contains the key.")]
    public bool Has(string plugin, string key, [JsNullable] string? channel) =>
        Board(plugin, channel).Contains(key);

    [JsBinding(Scoped = true, ReturnKind = JsReturnKind.Native, Returns = "Record<string, unknown>",
        Description = "Copies all state from a blackboard scope.")]
    public JsValue Snapshot(string plugin, [JsNullable] string? channel) =>
        ToJsMap(Board(plugin, channel).Snapshot());

    [JsBinding(Scoped = true,
        Description = "Emits a named signal on a blackboard scope; only that scope's listeners receive it.")]
    public void Emit(string plugin, string name, JsValue data, [JsNullable] string? channel) =>
        Board(plugin, channel).Emit(name, FromJs(data));

    [JsBinding(Scoped = true,
        Description = "Subscribes to blackboard state changes; empty key means every key. Returns a subscription id.")]
    public int OnChange(string plugin, string key, JsCallback callback, [JsNullable] string? channel)
    {
        var scope = Board(plugin, channel);
        var subscription = new BoardSubscription();
        Action<BlackboardChange> handler = change =>
        {
            if (key.Length > 0 && !string.Equals(change.Key, key, StringComparison.Ordinal)) return;
            InvokeBoard(plugin, callback, "change", change.Key, change.NewValue, change.OldValue, scope.ChannelName);
        };

        scope.Changed += handler;
        subscription.Remove = () => scope.Changed -= handler;
        return RegisterBoardSubscription(plugin, subscription);
    }

    [JsBinding(Scoped = true,
        Description = "Subscribes to blackboard signals; empty name means every signal. Returns a subscription id.")]
    public int OnSignal(string plugin, string name, JsCallback callback, [JsNullable] string? channel)
    {
        var scope = Board(plugin, channel);
        var subscription = new BoardSubscription();
        Action<BlackboardSignal> handler = signal =>
        {
            if (name.Length > 0 && !string.Equals(signal.Name, name, StringComparison.Ordinal)) return;
            InvokeBoard(plugin, callback, "signal", signal.Name, signal.Data, scope.ChannelName);
        };

        scope.Signaled += handler;
        subscription.Remove = () => scope.Signaled -= handler;
        return RegisterBoardSubscription(plugin, subscription);
    }

    [JsBinding(Scoped = true, Description = "Cancels a blackboard change/signal/middleware subscription.")]
    public bool Off(string plugin, int subscription)
    {
        if (!_boardSubscriptions.TryGetValue(plugin, out var subscriptions) ||
            !subscriptions.Remove(subscription, out var entry))
        {
            return false;
        }

        entry.Remove();
        return true;
    }

    [JsBinding(Scoped = true,
        Description = "Registers reactive middleware or a pre-commit interceptor. The callback receives an operation context with get/set/emit/cancel/replace. Returns a subscription id.")]
    public int Use(string plugin, JsCallback callback, [JsNullable] string? channel, bool interceptor)
    {
        var scope = Board(plugin, channel);
        var subscription = new BoardSubscription();
        Action<BlackboardContext> handler = context => InvokeBoardMiddleware(plugin, callback, context);
        var registration = interceptor ? scope.UseInterceptor(handler) : scope.Use(handler);
        subscription.Remove = registration.Dispose;
        return RegisterBoardSubscription(plugin, subscription);
    }

    [JsBinding(Scoped = true, Description = "Drops a local channel created by this plugin. Shared channels cannot be dropped.")]
    public bool Drop(string plugin, [JsNullable] string? channel)
    {
        if (string.IsNullOrWhiteSpace(channel) ||
            string.Equals(channel, LocalScope, StringComparison.Ordinal) ||
            string.Equals(channel, SharedScope, StringComparison.Ordinal) ||
            channel.StartsWith(SharedScopePrefix, StringComparison.Ordinal))
        {
            return false;
        }

        var name = channel.StartsWith(LocalScopePrefix, StringComparison.Ordinal)
            ? channel.Substring(LocalScopePrefix.Length)
            : channel;
        return !string.IsNullOrWhiteSpace(name) && LocalBoard(plugin).Channels.Remove(name);
    }

    private const string SharedScope = "@shared";
    private const string SharedScopePrefix = "@shared/";
    private const string LocalScope = "@local";
    private const string LocalScopePrefix = "@local/";

    private BlackboardScope Board(string plugin, string? channel)
    {
        var local = LocalBoard(plugin);

        if (string.IsNullOrWhiteSpace(channel) || string.Equals(channel, LocalScope, StringComparison.Ordinal))
        {
            return local;
        }

        if (string.Equals(channel, SharedScope, StringComparison.Ordinal))
        {
            return Blackboard.Global;
        }

        if (channel.StartsWith(SharedScopePrefix, StringComparison.Ordinal))
        {
            return Blackboard.Global.Channels.Get(channel.Substring(SharedScopePrefix.Length));
        }

        if (channel.StartsWith(LocalScopePrefix, StringComparison.Ordinal))
        {
            return local.Channels.Get(channel.Substring(LocalScopePrefix.Length));
        }

        return local.Channels.Get(channel);
    }

    private Blackboard LocalBoard(string plugin)
    {
        if (!_boards.TryGetValue(plugin, out var board))
        {
            board = new Blackboard();
            _boards[plugin] = board;
        }

        return board;
    }

    private int RegisterBoardSubscription(string plugin, BoardSubscription subscription)
    {
        if (!_boardSubscriptions.TryGetValue(plugin, out var subscriptions))
        {
            subscriptions = new Dictionary<int, BoardSubscription>();
            _boardSubscriptions[plugin] = subscriptions;
        }

        var id = ++_nextBoardSubscription;
        subscriptions[id] = subscription;
        return id;
    }

    private void InvokeBoard(string plugin, JsCallback callback, string kind, params object?[] values)
    {
        try
        {
            callback.Invoke(values.Select(ToJs).ToArray());
        }
        catch (Exception exception)
        {
            LogWarn($"[{plugin}] board {kind} callback failed: {exception.Message}");
        }
    }

    private void InvokeBoardMiddleware(string plugin, JsCallback callback, BlackboardContext context)
    {
        try
        {
            callback.Invoke(MiddlewareContext(context));
        }
        catch (Exception exception)
        {
            LogWarn($"[{plugin}] board middleware failed on '{context.Key}': {exception.Message}");
        }
    }

    private JsValue MiddlewareContext(BlackboardContext context)
    {
        JsValue ReadKey(JsValue[] args) =>
            args.Length > 0 && args[0].IsString()
                ? JsValue.FromObject(Engine, args[0].AsString())
                : JsValue.Undefined;

        string Key(JsValue[] args) =>
            args.Length > 0 && args[0].IsString()
                ? args[0].AsString()
                : throw new InvalidOperationException("board middleware key must be a string.");

        return JsPayload.Object(Engine)
            .Set("kind", context.Kind == BlackboardOperationKind.Change ? "change" : "signal")
            .Set("key", context.Key)
            .Set("value", ToJs(context.Value))
            .Set("oldValue", ToJs(context.OldValue))
            .Set("channel", context.ChannelName)
            .Set("scope", ReferenceEquals(context.Scope.Owner, Blackboard.Global) ? "shared" : "local")
            .Set("isChange", new ClrFunction(Engine, "isChange", (_, args) =>
            {
                var key = ReadKey(args);
                return key.IsUndefined() ? context.Kind == BlackboardOperationKind.Change : context.IsChange(key.AsString());
            }))
            .Set("isEvent", new ClrFunction(Engine, "isEvent", (_, args) =>
            {
                var name = ReadKey(args);
                return name.IsUndefined() ? context.Kind == BlackboardOperationKind.Signal : context.IsEvent(name.AsString());
            }))
            .Set("get", new ClrFunction(Engine, "get", (_, args) =>
                ToJs(context.GetOrDefault<object?>(Key(args), null))))
            .Set("has", new ClrFunction(Engine, "has", (_, args) =>
                context.Scope.Contains(Key(args))))
            .Set("set", new ClrFunction(Engine, "set", (_, args) =>
            {
                context.Set(Key(args), FromJs(args.Length > 1 ? args[1] : JsValue.Null));
                return JsValue.Undefined;
            }))
            .Set("emit", new ClrFunction(Engine, "emit", (_, args) =>
            {
                context.Emit(Key(args), FromJs(args.Length > 1 ? args[1] : JsValue.Null));
                return JsValue.Undefined;
            }))
            .Set("cancel", new ClrFunction(Engine, "cancel", (_, _) =>
            {
                context.Cancel();
                return JsValue.Undefined;
            }))
            .Set("replace", new ClrFunction(Engine, "replace", (_, args) =>
            {
                context.Replace(FromJs(args.Length > 0 ? args[0] : JsValue.Null));
                return JsValue.Undefined;
            }))
            .Build();
    }

    public override void Release(string plugin)
    {
        if (_boardSubscriptions.Remove(plugin, out var subscriptions))
        {
            foreach (var subscription in subscriptions.Values)
            {
                subscription.Remove();
            }
        }

        _boards.Remove(plugin);
    }

    public override void Dispose()
    {
        foreach (var subscriptions in _boardSubscriptions.Values)
        {
            foreach (var subscription in subscriptions.Values)
            {
                subscription.Remove();
            }
        }

        _boardSubscriptions.Clear();
        _boards.Clear();
        base.Dispose();
    }

    private JsValue ToJsMap(IEnumerable<KeyValuePair<string, object?>> entries)
    {
        var builder = JsPayload.Object(Engine);
        foreach (var pair in entries)
        {
            builder.Set(pair.Key, ToJs(pair.Value));
        }

        return builder.Build();
    }

    private JsValue ToJs(object? value) => JsPlain.ToJs(Engine, value);

    private static object? FromJs(JsValue value) => JsPlain.From(value);
}
