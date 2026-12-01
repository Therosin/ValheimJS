using System;
using System.Collections.Generic;
using Network = ValheimJS.Core.Networking;
using System.Threading;
using ValheimJS.Networking;

internal static class RelayProbe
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
        var transport = new FakeTransport();
        var clock = new MutableClock();
        var emitted = new List<string>();
        var authority = new EventRelay(new Network(transport, _ => { }),
            (eventName, json) => emitted.Add(eventName + ":" + json),
            isAuthority: () => true, clock: clock.Now);
        var client = new EventRelay(new Network(transport, _ => { }));

        // Client-observed death: relayed to the authority and emitted.
        client.Publish("onCharacterDied", "42:1", "{\"zdoId\":\"42:1\",\"prefab\":\"Boar\"}");
        Wait.Until(() => emitted.Count == 1);
        Assert(emitted[0].Contains("\"prefab\":\"Boar\""), "relay lost payload: " + emitted[0]);

        // Authority-observed same occurrence (ownership race): duplicate key is dropped.
        authority.Publish("onCharacterDied", "42:1", "{\"zdoId\":\"42:1\",\"prefab\":\"Boar\"}");
        Assert(emitted.Count == 1, "duplicate key was re-emitted");

        // A different occurrence emits normally.
        authority.Publish("onCharacterDied", "42:2", "{\"zdoId\":\"42:2\",\"prefab\":\"Deer\"}");
        Wait.Until(() => emitted.Count == 2);
        Assert(emitted[1].Contains("\"prefab\":\"Deer\""), "second death lost: " + emitted[1]);

        // After the duplicate window a repeated key emits again (fresh occurrence semantics).
        clock.Seconds = EventRelay.DuplicateWindowSeconds + 1;
        client.Publish("onCharacterDied", "42:1", "{\"zdoId\":\"42:1\",\"prefab\":\"Boar\"}");
        Wait.Until(() => emitted.Count == 3);

        // Unknown event names are never relayed or emitted.
        client.Publish("onChat", "key", "{}");
        Assert(emitted.Count == 3, "non-relayable event leaked");

        Console.WriteLine("PASS: relay first-report-wins dedup, window expiry and event allowlist");
        return 0;
    }

    private sealed class MutableClock
    {
        internal double Seconds;

        internal double Now() => Seconds;
    }

    private static class Wait
    {
        internal static void Until(Func<bool> condition)
        {
            var deadline = DateTime.UtcNow.AddSeconds(2);
            while (!condition() && DateTime.UtcNow < deadline)
            {
                Thread.Sleep(5);
            }

            if (!condition())
            {
                throw new Exception("relay probe condition timed out");
            }
        }
    }

    private sealed class FakeTransport : IRpcTransport
    {
        private readonly Dictionary<(string, string), List<(bool Responds, Func<NetworkMessage, byte[], byte[]> Handler)>> _handlers = new();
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
            => Task.FromResult(Deliver(channel, eventName, payload, true));
        private byte[] Deliver(string channel, string eventName, byte[] payload, bool response)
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
