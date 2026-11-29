using System.Text;
using Newtonsoft.Json.Linq;
using ValheimJS.Core;
using ValheimJS.Networking;
using ValheimJS.World;

internal static class NpcOwnershipProbe
{
    internal static void Run()
    {
        CheckCancelledLateGrantAndRevisionFence();
        CheckAuthorisationAndDeduplication();
    }

    private static void CheckCancelledLateGrantAndRevisionFence()
    {
        UnityEngine.Time.realtimeSinceStartup = 0;
        ZDOMan.instance = new ZDOMan();
        WorldManager.Instance = new WorldManager { Authority = true };
        var zdo = new ZDO { m_uid = new ZDOID(7, 9), Owner = 2, DataRevision = 4 };
        ZDOMan.instance.Objects[zdo.m_uid.ToString()] = zdo;
        var view = new ZNetView { Data = zdo };
        var transport = new FakeTransport();
        using var network = new Networking(transport);
        using var scope = network.OpenScope();
        using var owner = new NpcOwnership(network, scope);

        Assert(!NpcOwnership.TryAcquire(view, "npc:action1", out var reason) && reason == "ownership-pending", "handover should wait");
        Assert(!NpcOwnership.TryAcquire(view, "npc:action2", out reason) && reason == "ownership-busy", "competing action must not share grant");
        NpcOwnership.ReleaseTarget("7:9", "npc:action1");
        // Cancellation before reply cannot forget a grant which is already in flight.
        zdo.Owner = 1;
        NpcOwnership.BeginVanillaRelease();
        Assert(!NpcOwnership.AllowVanillaOwnerChange(zdo, 2), "late transfer was not fenced before acknowledgement");
        NpcOwnership.EndVanillaRelease();
        transport.Reply(0, "{\"Status\":\"granted\",\"Revision\":5}");
        PumpFor(network);
        // The grant describes revision 5; do not mutate or release while local state is revision 4.
        owner.Tick();
        Assert(!NpcOwnership.TryAcquire(view, "npc:action2", out reason), "cancelled transfer reused before state arrived");
        Assert(!NpcOwnership.CanRebalanceTo(zdo, 2), "stale state was handed back");
        zdo.DataRevision = 5;
        owner.Tick();
        Assert(!NpcOwnership.CanRebalanceTo(zdo, 2), "unobserved final revision handed back");
        WaitForCalls(transport, 2);
        transport.Reply(1, "{\"Status\":\"observed\",\"Revision\":4}");
        PumpFor(network);
        UnityEngine.Time.realtimeSinceStartup = 3;
        Assert(!NpcOwnership.CanRebalanceTo(zdo, 2), "stale observer acknowledgement accepted");
        WaitForCalls(transport, 3);
        transport.Reply(2, "{\"Status\":\"observed\",\"Revision\":5}");
        PumpFor(network);
        Assert(NpcOwnership.CanRebalanceTo(zdo, 2), "matching revision not released");

        // Unanswered requests retain an explicit tombstone rather than silently allowing a
        // late transfer; destruction is allowed to clean the bounded state.
        zdo.Owner = 2;
        Assert(!NpcOwnership.TryAcquire(view, "npc:action3", out reason), "new request unexpectedly acquired");
        NpcOwnership.ReleaseTarget("7:9", "npc:action3");
        zdo.Owner = 1;
        UnityEngine.Time.realtimeSinceStartup = 20;
        owner.Tick();
        NpcOwnership.BeginVanillaRelease();
        Assert(!NpcOwnership.AllowVanillaOwnerChange(zdo, 2), "lost reply silently removed fence");
        NpcOwnership.EndVanillaRelease();
        ZDOMan.instance.Objects.Remove("7:9");
        owner.Tick();
        Assert(NpcOwnership.CanRebalanceTo(zdo, 2), "destroyed target was not cleaned up");
    }

    private static void CheckAuthorisationAndDeduplication()
    {
        UnityEngine.Time.realtimeSinceStartup = 0;
        PrivateArea.Clear();
        ZDOMan.instance = new ZDOMan();
        ZNetScene.instance = new ZNetScene();
        WorldManager.Instance = new WorldManager { Authority = false };
        var zdo = new ZDO { m_uid = new ZDOID(3, 8), Owner = 1, DataRevision = 11 };
        ZDOMan.instance.Objects["3:8"] = zdo;
        var go = new UnityEngine.GameObject();
        go.Add(new ZNetView { Data = zdo });
        go.Add(new Pickable());
        ZNetScene.instance.Objects["3:8"] = go;
        var transport = new FakeTransport { ServerPeer = 9 };
        using var network = new Networking(transport);
        using var scope = network.OpenScope();
        using var owner = new NpcOwnership(network, scope);
        var body = "{\"Target\":\"3:8\",\"Token\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\"}";
        Assert(transport.Deliver(4, "request", body)["Status"]!.Value<string>() == "not-owner" && zdo.Owner == 1, "non-server can request ownership");
        Assert(transport.Deliver(9, "request", body)["Status"]!.Value<string>() == "granted" && zdo.Owner == 9, "server request rejected");
        zdo.Owner = 1; // A duplicate must return its decision without performing another transfer.
        Assert(transport.Deliver(9, "request", body)["Status"]!.Value<string>() == "granted" && zdo.Owner == 1, "duplicate transferred twice");
        PrivateArea.SetWard();
        Assert(!NpcOwnership.CanAccess(default), "ward must fail safe without an NPC identity");
        var wardBody = "{\"Target\":\"3:8\",\"Token\":\"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb\"}";
        Assert(transport.Deliver(9, "request", wardBody)["Status"]!.Value<string>() == "no-access" && zdo.Owner == 1, "warded transfer was granted");
        PrivateArea.Clear();
    }

    private sealed class FakeTransport : IRpcTransport
    {
        private readonly Dictionary<string, Func<NetworkMessage, byte[], byte[]>> _handlers = new();
        internal readonly List<TaskCompletionSource<byte[]>> Requests = new();
        public bool Available => true;
        public long Everybody => -1;
        public long ServerPeer { get; set; }
        public IDisposable Subscribe(string channel, string name, bool responds, Func<NetworkMessage, byte[], byte[]> handler)
        { _handlers[name] = handler; return new Subscription(); }
        public void Notify(long peer, string channel, string name, byte[] payload) { }
        public Task<byte[]> Request(long peer, string channel, string name, byte[] payload, TimeSpan timeout, CancellationToken token)
        { var task = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously); Requests.Add(task); return task.Task; }
        public void Reply(int index, string json) => Requests[index].SetResult(Encoding.UTF8.GetBytes(json));
        public JObject Deliver(long sender, string name, string json) => JObject.Parse(Encoding.UTF8.GetString(_handlers[name](new NetworkMessage(sender, "test", name), Encoding.UTF8.GetBytes(json))));
        private sealed class Subscription : IDisposable { public void Dispose() { } }
    }
    private static void PumpFor(Networking network)
    {
        for (var i = 0; i < 100; i++) { network.Pump(); Thread.Sleep(1); }
    }
    private static void PumpUntil(Networking network, Func<bool> check)
    {
        for (var i = 0; i < 100; i++) { network.Pump(); if (check()) return; Thread.Sleep(1); }
        throw new InvalidOperationException("network callback did not complete");
    }
    private static void WaitForCalls(FakeTransport transport, int count)
    { if (!SpinWait.SpinUntil(() => transport.Requests.Count >= count, 1000)) throw new InvalidOperationException("expected network request missing"); }
    private static void Assert(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
}
