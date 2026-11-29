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
        CheckTechnicalOwnershipSeparationAndNpcWardPolicy();
        CheckWorldContainerWriteTransactions();
        CheckFailedContainerLoadReleasesWriteLease();
        CheckExpiryRevisionAndStaleObserve();
        CheckDisconnectedPeerRetirementAndReplyCacheRetirement();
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
        using var owner = new ZdoOwnership(network, scope);

        Assert(!ZdoOwnership.TryAcquire(view, "world:action1", out var reason) && reason == "ownership-pending", "handover should wait");
        Assert(!ZdoOwnership.TryAcquire(view, "world:action2", out reason) && reason == "ownership-busy", "competing action must not share grant");
        ZdoOwnership.ReleaseTarget("7:9", "world:action1");
        // Cancellation before reply cannot forget a grant which is already in flight.
        zdo.Owner = 1;
        ZdoOwnership.BeginVanillaRelease();
        Assert(!ZdoOwnership.AllowVanillaOwnerChange(zdo, 2), "late transfer was not fenced before acknowledgement");
        ZdoOwnership.EndVanillaRelease();
        transport.Reply(0, "{\"Status\":\"granted\",\"Revision\":5}");
        PumpFor(network);
        // The grant describes revision 5; do not mutate or release while local state is revision 4.
        owner.Tick();
        Assert(!ZdoOwnership.TryAcquire(view, "world:action2", out reason), "cancelled transfer reused before state arrived");
        Assert(!ZdoOwnership.CanRebalanceTo(zdo, 2), "stale state was handed back");
        zdo.DataRevision = 5;
        owner.Tick();
        Assert(!ZdoOwnership.CanRebalanceTo(zdo, 2), "unobserved final revision handed back");
        WaitForCalls(transport, 2);
        transport.Reply(1, "{\"Status\":\"observed\",\"Revision\":4}");
        PumpFor(network);
        UnityEngine.Time.realtimeSinceStartup = 3;
        Assert(!ZdoOwnership.CanRebalanceTo(zdo, 2), "stale observer acknowledgement accepted");
        WaitForCalls(transport, 3);
        transport.Reply(2, "{\"Status\":\"observed\",\"Revision\":5}");
        PumpFor(network);
        Assert(ZdoOwnership.CanRebalanceTo(zdo, 2), "matching revision not released");

        // Unanswered requests retain an explicit tombstone rather than silently allowing a
        // late transfer; destruction is allowed to clean the bounded state.
        zdo.Owner = 2;
        Assert(!ZdoOwnership.TryAcquire(view, "world:action3", out reason), "new request unexpectedly acquired");
        ZdoOwnership.ReleaseTarget("7:9", "world:action3");
        zdo.Owner = 1;
        UnityEngine.Time.realtimeSinceStartup = 20;
        owner.Tick();
        ZdoOwnership.BeginVanillaRelease();
        Assert(!ZdoOwnership.AllowVanillaOwnerChange(zdo, 2), "lost reply silently removed fence");
        ZdoOwnership.EndVanillaRelease();
        ZDOMan.instance.Objects.Remove("7:9");
        owner.Tick();
        Assert(ZdoOwnership.CanRebalanceTo(zdo, 2), "destroyed target was not cleaned up");
    }

    private static void CheckTechnicalOwnershipSeparationAndNpcWardPolicy()
    {
        UnityEngine.Time.realtimeSinceStartup = 0;
        PrivateArea.Clear();
        ZDOMan.instance = new ZDOMan();
        ZNetScene.instance = new ZNetScene();
        WorldManager.Instance = new WorldManager { Authority = false };
        var zdo = new ZDO { m_uid = new ZDOID(3, 8), Owner = 1, DataRevision = 11 };
        ZDOMan.instance.Objects["3:8"] = zdo;
        var go = new UnityEngine.GameObject();
        var view = new ZNetView { Data = zdo };
        var container = new Container { View = view };
        go.Add(view);
        go.Add(container);
        ZNetScene.instance.Objects["3:8"] = go;

        // Also test an override child container where ZNetView sits on root and Container sits on a child object.
        var overrideZdo = new ZDO { m_uid = new ZDOID(3, 9), Owner = 1, DataRevision = 7 };
        ZDOMan.instance.Objects["3:9"] = overrideZdo;
        var overrideRoot = new UnityEngine.GameObject();
        var overrideView = new ZNetView { Data = overrideZdo };
        overrideRoot.Add(overrideView);
        var overrideChild = new UnityEngine.GameObject();
        var childContainer = new Container { m_rootObjectOverride = overrideView };
        overrideChild.Add(childContainer);
        overrideRoot.Children.Add(overrideChild);
        ZNetScene.instance.Objects["3:9"] = overrideRoot;

        var transport = new FakeTransport { ServerPeer = 9 };
        using var network = new Networking(transport);
        using var scope = network.OpenScope();
        using var owner = new ZdoOwnership(network, scope);
        var body = "{\"Target\":\"3:8\",\"Token\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\"}";
        Assert(transport.Deliver(4, "request", body)["Status"]!.Value<string>() == "not-owner" && zdo.Owner == 1, "non-server can request ownership");
        Assert(transport.Deliver(9, "request", body)["Status"]!.Value<string>() == "granted" && zdo.Owner == 9, "server request rejected");
        zdo.Owner = 1; // A duplicate must return its decision without performing another transfer.
        Assert(transport.Deliver(9, "request", body)["Status"]!.Value<string>() == "granted" && zdo.Owner == 1, "duplicate transferred twice");

        var overrideBody = "{\"Target\":\"3:9\",\"Token\":\"dddddddddddddddddddddddddddddddd\"}";
        Assert(transport.Deliver(9, "request", overrideBody)["Status"]!.Value<string>() == "granted" && overrideZdo.Owner == 9,
            "override child container handover must succeed");

        // Technical in-use check stays enforced on ZdoOwnership even for non-NPC requests and override containers.
        overrideZdo.Owner = 1;
        childContainer.InUse = true;
        var overrideInUseBody = "{\"Target\":\"3:9\",\"Token\":\"eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee\"}";
        Assert(transport.Deliver(9, "request", overrideInUseBody)["Status"]!.Value<string>() == "in-use" && overrideZdo.Owner == 1,
            "override child in-use container must refuse");
        childContainer.InUse = false;

        container.InUse = true;
        var inUseBody = "{\"Target\":\"3:8\",\"Token\":\"cccccccccccccccccccccccccccccccc\"}";
        Assert(transport.Deliver(9, "request", inUseBody)["Status"]!.Value<string>() == "in-use" && zdo.Owner == 1, "in-use container transferred");
        container.InUse = false;

        // ZdoOwnership itself stays free of NPC ward policy: a warded container still grants technical handover,
        // while NpcOwnership enforces ward access policy on the NPC side.
        PrivateArea.SetWard();
        Assert(!NpcOwnership.CanAccess(default), "ward must fail safe without an NPC identity");
        var wardBody = "{\"Target\":\"3:8\",\"Token\":\"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb\"}";
        Assert(transport.Deliver(9, "request", wardBody)["Status"]!.Value<string>() == "granted" && zdo.Owner == 9, "technical handover blocked by NPC ward");

        WorldManager.Instance.Authority = true;
        zdo.Owner = 1;
        Assert(!NpcOwnership.TryAcquire(view, "npc:1:store", out var npcReason) && npcReason == "no-access", "NPC must respect ward policy");
        Assert(ZdoOwnership.TryAcquire(view, "world:plugin", out var worldReason) && worldReason == "", "generic storage must ignore NPC ward policy");
        ZdoOwnership.Release(view, "world:plugin");
        PrivateArea.Clear();
    }

    private static void CheckWorldContainerWriteTransactions()
    {
        UnityEngine.Time.realtimeSinceStartup = 0;
        PrivateArea.Clear();
        ZDOMan.instance = new ZDOMan();
        ZNetScene.instance = new ZNetScene();
        WorldManager.Instance = new WorldManager { Authority = false };
        var transport = new FakeTransport();
        using var network = new Networking(transport);
        using var scope = network.OpenScope();
        using var owner = new ZdoOwnership(network, scope);

        var zdo = new ZDO { m_uid = new ZDOID(5, 12), Owner = 1, DataRevision = 3 };
        ZDOMan.instance.Objects["5:12"] = zdo;
        var view = new ZNetView { Data = zdo };
        var wagon = new Vagon();
        var container = new Container { View = view, m_wagon = wagon };

        Assert(!WorldContainer.TryBeginWrite(container, "world:demo", out _, out var reason) && reason == "not-authority",
            "write must require server authority");

        WorldManager.Instance.Authority = true;
        Assert(!WorldContainer.TryBeginWrite(null, "world:demo", out _, out reason) && reason == "not-loaded",
            "null container must report not-loaded");

        container.InUse = true;
        Assert(!WorldContainer.TryBeginWrite(container, "world:demo", out _, out reason) && reason == "in-use",
            "container.InUse must refuse write");
        container.InUse = false;

        zdo.InUse = 1;
        Assert(!WorldContainer.TryBeginWrite(container, "world:demo", out _, out reason) && reason == "in-use",
            "ZDO s_inUse must refuse write");
        zdo.InUse = 0;

        wagon.IsInUse = true;
        Assert(!WorldContainer.TryBeginWrite(container, "world:demo", out _, out reason) && reason == "in-use",
            "wagon.InUse must refuse write");
        wagon.IsInUse = false;

        zdo.Owner = 2;
        Assert(!WorldContainer.TryBeginWrite(container, "world:demo", out _, out reason) && reason == "ownership-pending",
            "remote owner must trigger handover wait");
        ZdoOwnership.ReleaseTarget("5:12", "world:demo");

        // Local or claimable ownership on a fresh ZDO succeeds even inside a ward, loads before mutation, saves after, and fences release.
        var claimZdo = new ZDO { m_uid = new ZDOID(5, 13), Owner = 0, DataRevision = 3 };
        ZDOMan.instance.Objects["5:13"] = claimZdo;
        var claimView = new ZNetView { Data = claimZdo };
        var claimContainer = new Container { View = claimView };

        PrivateArea.SetWard();
        Assert(WorldContainer.TryBeginWrite(claimContainer, "world:demo", out var activeView, out reason) && reason == null,
            "claimable container write should succeed regardless of ward");
        Assert(ReferenceEquals(activeView, claimView) && claimZdo.IsOwner(), "ownership should be claimed on authority");
        Assert(claimContainer.LoadCount == 1, "Load must run before mutating container");
        Assert(WorldContainer.Save(claimContainer), "Save must succeed");
        Assert(claimContainer.SaveCount == 1 && claimZdo.DataRevision == 4, "Save must persist and advance revision");
        WorldContainer.EndWrite(activeView, "world:demo");

        // Verify EndWrite actually released the lease: at time zero, CanRebalanceTo must send an observe for revision 4,
        // and once acknowledged for revision 4, rebalance succeeds.
        Assert(!ZdoOwnership.CanRebalanceTo(claimZdo, 2), "EndWrite must fence rebalance until peer observes revision");
        WaitForCalls(transport, 2);
        var observePayload = JObject.Parse(transport.RequestJsons[1]);
        Assert(observePayload["Target"]!.Value<string>() == "5:13" && observePayload["Revision"]!.Value<uint>() == 4,
            "EndWrite must trigger observe for revision 4");
        transport.Reply(1, "{\"Status\":\"observed\",\"Revision\":4}");
        PumpFor(network);
        Assert(ZdoOwnership.CanRebalanceTo(claimZdo, 2), "Rebalance must succeed after revision 4 is observed");
        PrivateArea.Clear();
    }

    private static void CheckFailedContainerLoadReleasesWriteLease()
    {
        UnityEngine.Time.realtimeSinceStartup = 0;
        ZDOMan.instance = new ZDOMan();
        WorldManager.Instance = new WorldManager { Authority = true };
        using var network = new Networking(new FakeTransport());
        using var scope = network.OpenScope();
        using var ownership = new ZdoOwnership(network, scope);

        var zdo = new ZDO { m_uid = new ZDOID(5, 14), Owner = 1, DataRevision = 3 };
        ZDOMan.instance.Objects[zdo.m_uid.ToString()] = zdo;
        var view = new ZNetView { Data = zdo };
        var container = new Container { m_rootObjectOverride = view, ThrowOnLoad = true };

        Assert(!WorldContainer.TryBeginWrite(container, "world:first", out var activeView, out var reason),
            "a failed Load must refuse the write");
        Assert(activeView == null && reason == "not-loaded" && container.LoadCount == 1,
            "a failed Load must clear the active view and report not-loaded");
        Assert(container.SaveCount == 0 && zdo.DataRevision == 3,
            "a failed Load must leave the stored revision unchanged");

        container.ThrowOnLoad = false;
        Assert(WorldContainer.TryBeginWrite(container, "world:second", out activeView, out reason),
            "a different requester must be able to retry without waiting for the failed write lease");
        Assert(ReferenceEquals(activeView, view) && reason == null && container.LoadCount == 2,
            "the retry must load through the root view override");
        WorldContainer.EndWrite(activeView, "world:second");
    }

    private static void CheckExpiryRevisionAndStaleObserve()
    {
        UnityEngine.Time.realtimeSinceStartup = 0;
        ZDOMan.instance = new ZDOMan();
        WorldManager.Instance = new WorldManager { Authority = true };
        var zdo = new ZDO { m_uid = new ZDOID(8, 1), Owner = 2, DataRevision = 4 };
        ZDOMan.instance.Objects["8:1"] = zdo;
        var view = new ZNetView { Data = zdo };
        var transport = new FakeTransport();
        using var network = new Networking(transport);
        using var scope = network.OpenScope();
        using var owner = new ZdoOwnership(network, scope);

        Assert(!ZdoOwnership.TryAcquire(view, "world:exp", out var reason) && reason == "ownership-pending", "handover wait");
        zdo.Owner = 1;
        transport.Reply(0, "{\"Status\":\"granted\",\"Revision\":6}");
        PumpFor(network);

        // Lease expires while local ZDO is still at revision 4 (< grant revision 6).
        // Must cancel without lowering the fenced revision to 4.
        UnityEngine.Time.realtimeSinceStartup = 10;
        Assert(!ZdoOwnership.CanRebalanceTo(zdo, 2), "expired grant below revision 6 must not rebalance");
        Assert(transport.Requests.Count == 1, "expired grant below revision 6 must not quarantine/observe at revision 4");

        // Once revision 6 arrives, Tick quarantines at 6, then observe for 6 proceeds.
        zdo.DataRevision = 6;
        owner.Tick();
        Assert(!ZdoOwnership.CanRebalanceTo(zdo, 2), "quarantined revision 6 must await observe");
        WaitForCalls(transport, 2);
        Assert(JObject.Parse(transport.RequestJsons[1])["Revision"]!.Value<uint>() == 6, "observe must request revision 6");

        // Bump ZDO revision so an older observe completion (rev 6) arrives after Quarantine moved to rev 7.
        zdo.DataRevision = 7;
        UnityEngine.Time.realtimeSinceStartup = 15;
        Assert(!ZdoOwnership.CanRebalanceTo(zdo, 2), "revision 7 must emit new observe");
        WaitForCalls(transport, 3);
        Assert(JObject.Parse(transport.RequestJsons[2])["Revision"]!.Value<uint>() == 7, "new observe must request revision 7");

        // Complete the old rev-6 observe after rev-7 is already in-flight; rev-7's InFlight marker must stay intact.
        transport.Reply(1, "{\"Status\":\"observed\",\"Revision\":6}");
        PumpFor(network);
        UnityEngine.Time.realtimeSinceStartup = 20;
        Assert(!ZdoOwnership.CanRebalanceTo(zdo, 2), "stale rev-6 completion must not allow rebalance");
        Assert(transport.Requests.Count == 3, "stale rev-6 completion must not clear rev-7 InFlight marker");

        transport.Reply(2, "{\"Status\":\"observed\",\"Revision\":7}");
        PumpFor(network);
        Assert(ZdoOwnership.CanRebalanceTo(zdo, 2), "matching rev-7 completion must allow rebalance");
    }

    private static void CheckDisconnectedPeerRetirementAndReplyCacheRetirement()
    {
        UnityEngine.Time.realtimeSinceStartup = 0;
        ZDOMan.instance = new ZDOMan();
        ZNetScene.instance = new ZNetScene();
        WorldManager.Instance = new WorldManager { Authority = true };

        var connectedPeers = new HashSet<long> { 2 };
        var zdo = new ZDO { m_uid = new ZDOID(9, 1), Owner = 2, DataRevision = 3 };
        ZDOMan.instance.Objects["9:1"] = zdo;
        var view = new ZNetView { Data = zdo };
        var transport = new FakeTransport();
        using var network = new Networking(transport);
        using var scope = network.OpenScope();
        using var owner = new ZdoOwnership(network, scope, peer => connectedPeers.Contains(peer));

        Assert(!ZdoOwnership.TryAcquire(view, "world:a", out var reason) && reason == "ownership-pending", "pending against peer 2");
        ZdoOwnership.ReleaseTarget("9:1", "world:a");

        // Peer 2 disconnects without replying; server now owns ZDO.
        connectedPeers.Remove(2);
        zdo.Owner = 1;
        owner.Tick();
        Assert(transport.Requests.Count == 1, "Tick must not re-dispatch to disconnected peer");
        Assert(ZdoOwnership.TryAcquire(view, "world:b", out reason) && reason == "",
            "disconnected peer cancelled handover must unblock intact ZDO acquisition");
        ZdoOwnership.Release(view, "world:b");

        // Verify reply cache retirement across > 1024 completed handovers on the client coordinator.
        WorldManager.Instance.Authority = false;
        var clientTransport = new FakeTransport { ServerPeer = 9 };
        using var clientNet = new Networking(clientTransport);
        using var clientScope = clientNet.OpenScope();
        using var clientOwner = new ZdoOwnership(clientNet, clientScope);

        var targetZdo = new ZDO { m_uid = new ZDOID(9, 2), Owner = 1, DataRevision = 1 };
        ZDOMan.instance.Objects["9:2"] = targetZdo;
        var go = new UnityEngine.GameObject();
        var targetView = new ZNetView { Data = targetZdo };
        go.Add(targetView);
        go.Add(new Container { View = targetView });
        ZNetScene.instance.Objects["9:2"] = go;

        for (var i = 0; i < 1100; i++)
        {
            targetZdo.Owner = 1;
            var token = i.ToString("x32");
            var payload = $"{{\"Target\":\"9:2\",\"Token\":\"{token}\"}}";
            var reply = clientTransport.Deliver(9, "request", payload);
            Assert(reply["Status"]!.Value<string>() == "granted", $"handover #{i} must not hit reply cache limit");
            clientTransport.DeliverNotification(9, "retire", payload);
        }
    }

    private sealed class FakeTransport : IRpcTransport
    {
        private readonly Dictionary<string, Func<NetworkMessage, byte[], byte[]?>> _handlers = new();
        internal readonly List<TaskCompletionSource<byte[]>> Requests = new();
        internal readonly List<string> RequestJsons = new();
        internal readonly List<(long Peer, string Name, string Json)> Notifications = new();
        public bool Available => true;
        public long Everybody => -1;
        public long ServerPeer { get; set; }
        public IDisposable Subscribe(string channel, string name, bool responds, Func<NetworkMessage, byte[], byte[]?> handler)
        { _handlers[name] = handler; return new Subscription(); }
        public void Notify(long peer, string channel, string name, byte[] payload)
        { Notifications.Add((peer, name, Encoding.UTF8.GetString(payload))); }
        public Task<byte[]> Request(long peer, string channel, string name, byte[] payload, TimeSpan timeout, CancellationToken token)
        {
            RequestJsons.Add(Encoding.UTF8.GetString(payload));
            var task = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            Requests.Add(task);
            return task.Task;
        }
        public void Reply(int index, string json) => Requests[index].SetResult(Encoding.UTF8.GetBytes(json));
        public JObject Deliver(long sender, string name, string json) => JObject.Parse(Encoding.UTF8.GetString(_handlers[name](new NetworkMessage(sender, "test", name), Encoding.UTF8.GetBytes(json))!));
        public void DeliverNotification(long sender, string name, string json) => _handlers[name](new NetworkMessage(sender, "test", name), Encoding.UTF8.GetBytes(json));
        private sealed class Subscription : IDisposable { public void Dispose() { } }
    }
    private static void PumpFor(Networking network)
    {
        for (var i = 0; i < 100; i++) { network.Pump(); Thread.Sleep(1); }
    }
    private static void WaitForCalls(FakeTransport transport, int count)
    { if (!SpinWait.SpinUntil(() => transport.Requests.Count >= count, 1000)) throw new InvalidOperationException("expected network request missing"); }
    private static void Assert(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
}
