using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using ValheimJS.Networking;
using Network = ValheimJS.Core.Networking;
using ValheimJS.Scripting;

internal static class InventoryProbe
{
    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception(message);
        }
    }

    internal static int Run()
    {
        var queue = new ConcurrentQueue<Action>();
        var transport = new FakeTransport();
        var serverNetwork = new Network(transport, _ => { });
        var clientNetwork = new Network(transport, _ => { });
        ServerNetwork = serverNetwork;
        ClientNetwork = clientNetwork;
        using var server = new PlayerInventoryService(serverNetwork,
            id => id == "42" ? 42 : null);
        using var client = new PlayerInventoryService(clientNetwork,
            _ => null);
        // The "client" side answers with a canned responder; the probe plays the owning player.
        client.InstallClientResponder(
            read => "{\"ok\":true,\"items\":[{\"prefab\":\"Wood\",\"count\":10,\"quality\":1,\"variant\":0}]}",
            grant => "{\"ok\":true,\"dropped\":false,\"count\":3}",
            take => "{\"ok\":true,\"count\":2}");

        var reads = 0;
        server.Request("probe", "42", "inv:read", "{}", (error, reply) =>
        {
            reads++;
            Assert(error == null, "read request failed: " + error);
            Assert(reply != null && reply.Contains("\"Wood\""), "read reply missing items: " + reply);
        });
        Drain(queue, () => reads == 1, PumpAll);

        var grants = 0;
        server.Request("probe", "42", "inv:grant", "{\"prefab\":\"Amber\",\"count\":3,\"quality\":1,\"variant\":0}", (error, reply) =>
        {
            grants++;
            Assert(error == null, "grant request failed: " + error);
            Assert(reply != null && reply.Contains("\"dropped\":false"), "grant reply wrong: " + reply);
        });
        Drain(queue, () => grants == 1, PumpAll);

        var takes = 0;
        server.Request("probe", "42", "inv:take", "{\"prefab\":\"Wood\",\"count\":2,\"quality\":-1}", (error, reply) =>
        {
            takes++;
            Assert(error == null, "take request failed: " + error);
            Assert(reply != null && reply.Contains("\"ok\":true"), "take reply wrong: " + reply);
        });
        Drain(queue, () => takes == 1, PumpAll);

        // Unknown player resolves to no peer and fails fast with an error, not a timeout.
        string? unknownError = null;
        server.Request("probe", "nobody", "inv:read", "{}", (error, _) => unknownError = error);
        Drain(queue, () => unknownError != null, PumpAll);
        Assert(unknownError != null && unknownError.Contains("not connected"), "unknown player error lost: " + unknownError);

        // Timeout path: a client that never answers fails with a cancellation error.
        transport.DelayRequests = true;
        var timedOut = false;
        server.Request("probe", "42", "inv:read", "{}", (error, _) => timedOut = error != null, timeoutMs: 50);
        Drain(queue, () => timedOut, pump: PumpAll);
        Assert(timedOut, "timeout did not surface as an error");

        // Player host: ServerPeer is 0 there, and local delivery carries the host's own uid —
        // the authority's own id must be accepted by the responder's sender check.
        transport.DelayRequests = false;
        var hostNetwork = new Network(transport, _ => { });
        HostNetwork = hostNetwork;
        using var host = new PlayerInventoryService(hostNetwork, id => id == "me" ? 42 : null, ownPeerId: () => 42);
        var hostReplies = 0;
        host.Request("host", "me", "inv:read", "{}", (error, reply) =>
        {
            hostReplies++;
            Assert(error == null, "player-host local request failed: " + error);
            Assert(reply != null && reply.Contains("\"Wood\""), "player-host read lost payload: " + reply);
        });
        Drain(queue, () => hostReplies == 1, PumpAll);
        Assert(hostReplies == 1, "player-host local request did not complete");

        // Plugin unload: releasing the owner cancels pending callbacks; a later late reply
        // (or timeout) must not invoke the released callback.
        transport.DelayRequests = true;
        var releasedCallbackRan = false;
        var releasedBeforeSettle = new[] { false };
        server.Request("probe", "42", "inv:read", "{}", (error, _) =>
        {
            if (releasedBeforeSettle[0]) releasedCallbackRan = true;
        }, timeoutMs: 30000);
        server.Release("probe");
        releasedBeforeSettle[0] = true;
        transport.DelayRequests = false;
        Thread.Sleep(150);
        PumpAll();
        Assert(!releasedCallbackRan, "released plugin's inventory callback still ran");

        Console.WriteLine("PASS: inventory transport read/grant/take round-trips, unknown players, timeouts, player-host local delivery and owner release");
        return 0;
    }

    private static void PumpAll()
    {
        // Completions are posted to the owning Network's queue, not the probe's.
        ServerNetwork?.Pump();
        ClientNetwork?.Pump();
        HostNetwork?.Pump();
    }

    private static Network? ServerNetwork;
    private static Network? ClientNetwork;
    private static Network? HostNetwork;

    private static void Drain(ConcurrentQueue<Action> queue, Func<bool> until, Action? pump = null)
    {
        pump ??= PumpAll;
        var timeout = DateTime.UtcNow.AddSeconds(2);
        do
        {
            while (queue.TryDequeue(out var action))
            {
                action();
            }

            pump?.Invoke();
            if (until())
            {
                return;
            }

            Thread.Sleep(5);
        } while (DateTime.UtcNow < timeout);
        throw new Exception("inventory probe condition timed out");
    }

    private sealed class FakeTransport : IRpcTransport
    {
        private readonly Dictionary<(string, string), List<(bool Responds, Func<NetworkMessage, byte[], byte[]> Handler)>> _handlers = new();
        internal bool DelayRequests;
        public bool Available => true;
        public long Everybody => 0;
        public long ServerPeer => 42;
        public IDisposable Subscribe(string channel, string eventName, bool responds, Func<NetworkMessage, byte[], byte[]> handler)
        {
            var key = (channel, eventName);
            if (!_handlers.TryGetValue(key, out var list)) _handlers[key] = list = new();
            list.Add((responds, handler));
            return new Registration(() => list.Remove((responds, handler)));
        }
        public void Notify(long peer, string channel, string eventName, byte[] payload) => Deliver(channel, eventName, payload, false);
        public Task<byte[]> Request(long peer, string channel, string eventName, byte[] payload, TimeSpan timeout, CancellationToken cancellationToken)
        {
            if (DelayRequests)
            {
                var pending = new TaskCompletionSource<byte[]>();
                cancellationToken.Register(() => pending.TrySetCanceled());
                _ = Task.Delay(timeout).ContinueWith(_ => pending.TrySetCanceled());
                return pending.Task;
            }
            try { return Task.FromResult(Deliver(channel, eventName, payload, true)); }
            catch (Exception exception) { return Task.FromException<byte[]>(exception); }
        }
        private byte[] Deliver(string channel, string eventName, byte[] payload, bool response) =>
            DeliverInner(channel, eventName, payload, response);

        private byte[] DeliverInner(string channel, string eventName, byte[] payload, bool response)
        {
            if (_handlers.TryGetValue((channel, eventName), out var list))
                foreach (var item in list.ToArray())
                    if (item.Responds == response)
                    {
                        return item.Handler(new NetworkMessage(42, channel, eventName), payload) ?? Array.Empty<byte>();
                    }
            throw new Exception("no handler for " + channel + "/" + eventName);
        }
        private sealed class Registration : IDisposable
        {
            private Action? _dispose;
            public Registration(Action dispose) => _dispose = dispose;
            public void Dispose() => Interlocked.Exchange(ref _dispose, null)?.Invoke();
        }
    }
}
