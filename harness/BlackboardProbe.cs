using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using ValheimJS.Bindings;
using ValheimJS.Scripting;
using ValheimJS.Utils;

internal static class BlackboardProbe
{
    internal static int Run()
    {
        try
        {
            var board = new Blackboard();
            var changes = new List<BlackboardChange>();
            var signals = new List<BlackboardSignal>();
            board.Changed += changes.Add;
            board.Signaled += signals.Add;

            board.Set("health", 10);
            board.Set("health", 10);
            board.Set("health", 5);
            board.Emit("hit", 9);

            if (changes.Count != 2 || changes[1].OldValue?.ToString() != "10" || changes[1].GetValue<int>() != 5)
                throw new InvalidOperationException("change semantics drifted");
            if (signals.Count != 1 || signals[0].Name != "hit" || signals[0].GetData<int>() != 9)
                throw new InvalidOperationException("signal semantics drifted");

            var channel = board.Channels.Get("npc-1");
            channel.Set("alert", true);
            if (!channel.Contains("alert") || board.Contains("alert"))
                throw new InvalidOperationException("channel state leaked");
            if (channel.Snapshot().Count != 1)
                throw new InvalidOperationException("snapshot drifted");

            var rootSeen = 0;
            using (board.Use(ctx => rootSeen++))
            {
                channel.Set("alert", false);
                if (rootSeen != 1) throw new InvalidOperationException("root middleware missed channel operation");
            }

            board.UseInterceptor(ctx =>
            {
                if (ctx.IsChange("blocked")) ctx.Cancel();
                if (ctx.IsChange("clamped")) ctx.Replace(100);
            });
            board.Set("blocked", true);
            board.Set("clamped", 200);
            if (board.Contains("blocked") || board.GetOrDefault("clamped", 0) != 100)
                throw new InvalidOperationException("interceptor semantics drifted");

            if (!board.Channels.TryGet("npc-1", out var same) || !ReferenceEquals(same, channel))
                throw new InvalidOperationException("channel identity drifted");

            // Queued writes must see the value committed by the immediately preceding queued write.
            var queuedBoard = new Blackboard();
            var observedOldValues = new List<object?>();
            queuedBoard.Set("count", 0);
            using (queuedBoard.Use(ctx =>
            {
                if (ctx.IsChange("count"))
                {
                    observedOldValues.Add(ctx.OldValue);
                }
            }))
            using (queuedBoard.Use(ctx =>
            {
                if (ctx.IsEvent("bump"))
                {
                    ctx.Set("count", 1);
                    ctx.Set("count", 2);
                }
            }))
            {
                queuedBoard.Emit("bump");
            }
            if (observedOldValues.Count != 2 ||
                !Equals(observedOldValues[0], 0) ||
                !Equals(observedOldValues[1], 1))
                throw new InvalidOperationException("queued write oldValue was stale");

            RunBindingProbe();

            Console.WriteLine("PASS: reactive blackboard state, signals, channels, middleware, interceptors and board binding");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("FAIL: blackboard probe: " + exception);
            return 1;
        }
    }

    private static void RunBindingProbe()
    {
        var root = Path.Combine(Path.GetTempPath(), "valheimjs-board-" + Guid.NewGuid().ToString("N"));
        var directory = Path.Combine(root, "plugins", "probe");
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "manifest.ini"), "name=probe\napiVersion=1\n");
            File.WriteAllText(Path.Combine(directory, "shared.js"), """
                (function () {
                    var ctx = globalThis.__vjs_context;
                    var api = ctx.host.api.board;

                    globalThis.__vjs_plugin = { __vjsPlugin: 'object', value: {
                        setup: function () {},
                        boardSet: function (_ctx, value) {
                            api.set("probe-key", value, null);
                            return api.get("probe-key", null);
                        },
                        boardSnapshot: function () {
                            api.set("snap-a", 1, "@local/probe:snap");
                            api.set("snap-b", "ok", "@local/probe:snap");
                            var snap = api.snapshot("@local/probe:snap");
                            api.drop("@local/probe:snap");
                            return snap;
                        },
                        boardChange: function () {
                            var seen = [];
                            var id = api.onChange("", function (key, value, oldValue, channel) {
                                seen.push(key + ":" + value + ":" + oldValue + ":" + channel);
                            }, null);
                            api.set("watched", 3, null);
                            api.off(id);
                            return seen;
                        },
                        boardSignal: function () {
                            var seen = [];
                            var id = api.onSignal("", function (name, data, channel) {
                                seen.push(name + ":" + data + ":" + channel);
                            }, null);
                            api.emit("ping", 7, null);
                            api.off(id);
                            return seen;
                        },
                        boardScopes: function () {
                            var local = "@local/probe:scope";
                            var shared = "@shared/probe:village";
                            api.set("scope-only", 5, local);
                            api.set("scope-only", 9, shared);
                            return {
                                local: api.get("scope-only", local),
                                shared: api.get("scope-only", shared),
                                root: api.get("scope-only", null),
                                localHas: api.has("scope-only", local),
                                sharedHas: api.has("scope-only", shared),
                                dropped: api.drop(local),
                                afterDrop: api.get("scope-only", local),
                                sharedKept: api.drop(shared) === false
                            };
                        },
                        watchShared: function () {
                            api.set("value", "private", "@local/probe:isolation");
                            return api.onChange("value", function (key, value, oldValue, channel) {
                                api.set("lastShared", [value, oldValue, channel], null);
                            }, "@shared/probe:isolation");
                        },
                        readSharedChange: function () {
                            return api.get("lastShared", null);
                        },
                        readLocal: function () {
                            return api.get("value", "@local/probe:isolation");
                        },
                        unwatchShared: function (_ctx, id) {
                            return api.off(id);
                        },
                        boardMiddleware: function () {
                            var channel = "@local/probe:middleware";
                            var changes = [];
                            var watch = api.onChange("", function (key, value) {
                                changes.push(key + ":" + value);
                            }, channel);
                            var guard = api.use(function (op) {
                                if (op.isChange("blocked")) op.cancel();
                                if (op.isChange("clamped")) op.replace(100);
                                if (op.isChange("observed")) op.set("derived", op.value + 1);
                            }, channel, true);
                            var post = api.use(function (op) {
                                if (op.isChange("derived")) op.set("seen", true);
                            }, channel, false);
                            api.set("blocked", true, channel);
                            api.set("clamped", 200, channel);
                            api.set("observed", 5, channel);
                            var out = {
                                blocked: api.has("blocked", channel),
                                clamped: api.get("clamped", channel),
                                derived: api.get("derived", channel),
                                seen: api.get("seen", channel),
                                changes: changes
                            };
                            api.off(watch);
                            api.off(guard);
                            api.off(post);
                            api.drop(channel);
                            return out;
                        }
                    }};
                })();
                """);

            var peer = Path.Combine(root, "plugins", "peer");
            Directory.CreateDirectory(peer);
            File.WriteAllText(Path.Combine(peer, "manifest.ini"), "name=peer\napiVersion=1\n");
            File.WriteAllText(Path.Combine(peer, "shared.js"), """
                (function () {
                    var api = globalThis.__vjs_context.host.api.board;
                    globalThis.__vjs_plugin = { __vjsPlugin: 'object', value: {
                        setup: function () {},
                        tryForeignOff: function (_ctx, id) { return api.off(id); },
                        hasLocal: function () { return api.has("value", "@local/probe:isolation"); },
                        writeShared: function (_ctx, value) {
                            api.set("value", value, "@shared/probe:isolation");
                            return api.get("value", "@shared/probe:isolation");
                        }
                    }};
                })();
                """);

            var log = new ProbeLog();
            var host = new JsHost(root, ProcessSide.Client, log, bindingFilter: type => type == typeof(BoardBindings));
            try
            {
                host.Load();
                Assert(!host.HasErrors, string.Join(" | ", host.Errors));
                Assert(host.BindingNamespaces.Contains("board"), "board binding missing: " + string.Join(",", host.BindingNamespaces));

                var boardValue = host.DispatchTo("probe", "boardSet", "42") ?? "null";
                Assert(boardValue == "42", "board set/get: " + boardValue);
                var boardSnapshot = host.DispatchTo("probe", "boardSnapshot", "{}") ?? "null";
                Assert(boardSnapshot.Contains("\"snap-a\":1") && boardSnapshot.Contains("\"snap-b\":\"ok\""),
                    "board snapshot: " + boardSnapshot);
                var boardChange = host.DispatchTo("probe", "boardChange", "{}") ?? "null";
                Assert(boardChange.Contains("watched:3:null"), "board change: " + boardChange);
                var boardSignal = host.DispatchTo("probe", "boardSignal", "{}") ?? "null";
                Assert(boardSignal.Contains("ping:7:null"), "board signal: " + boardSignal);

                var boardScopes = host.DispatchTo("probe", "boardScopes", "{}") ?? "null";
                Assert(boardScopes.Contains("\"local\":5") && boardScopes.Contains("\"shared\":9") &&
                       boardScopes.Contains("\"root\":null") && boardScopes.Contains("\"dropped\":true") &&
                       boardScopes.Contains("\"afterDrop\":null") && boardScopes.Contains("\"sharedKept\":true"),
                    "board scopes: " + boardScopes);

                var subscription = host.DispatchTo("probe", "watchShared", "{}");
                Assert(int.TryParse(subscription, out var subscriptionId) && subscriptionId > 0, "shared subscription missing");
                Assert(host.DispatchTo("probe", "readLocal", "{}") == "\"private\"", "owner could not read its local state");
                Assert(host.DispatchTo("peer", "hasLocal", "{}") == "false", "peer could see another plugin's local state");
                Assert(host.DispatchTo("peer", "tryForeignOff", subscription) == "false", "peer removed another plugin's subscription");
                Assert(host.DispatchTo("peer", "writeShared", "17") == "17", "peer could not write shared state");
                var deliveredChange = host.DispatchTo("probe", "readSharedChange", "{}") ?? "null";
                Assert(JToken.DeepEquals(JToken.Parse(deliveredChange), new JArray(17, JValue.CreateNull(), "probe:isolation")),
                    "shared callback did not receive the value, old value and channel: " + deliveredChange);
                Assert(host.DispatchTo("probe", "unwatchShared", subscription) == "true", "owner could not remove shared subscription");
                Assert(host.DispatchTo("peer", "writeShared", "18") == "18", "shared state was lost when the subscriber left");
                Assert(host.DispatchTo("probe", "readSharedChange", "{}") == deliveredChange,
                    "shared callback ran after the owner unsubscribed");

                var boardMiddleware = host.DispatchTo("probe", "boardMiddleware", "{}") ?? "null";
                var middlewareJson = JObject.Parse(boardMiddleware);
                var middlewareChanges = middlewareJson["changes"]!.Values<string>().ToList();
                Assert(middlewareJson["blocked"]!.Value<bool>() == false &&
                       middlewareJson["clamped"]!.Value<int>() == 100 &&
                       middlewareJson["derived"]!.Value<int>() == 6 &&
                       middlewareJson["seen"]!.Value<bool>() == true &&
                       middlewareChanges.Contains("clamped:100") &&
                       middlewareChanges.Contains("derived:6") &&
                       !middlewareChanges.Any(entry => entry!.StartsWith("blocked:")),
                    "board middleware: " + boardMiddleware);
            }
            finally
            {
                host.Dispose();
                Blackboard.Global.Channels.Remove("probe:isolation");
            }
        }
        finally
        {
            if (Path.GetFullPath(root).StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) &&
                Path.GetFileName(root).StartsWith("valheimjs-board-", StringComparison.Ordinal))
            {
                Directory.Delete(root, true);
            }
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException("assertion failed: " + message);
        }
    }

    private sealed class ProbeLog : IJsLog
    {
        public void Write(string level, string plugin, string message)
        {
        }
    }
}
