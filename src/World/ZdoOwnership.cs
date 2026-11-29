using System;
using System.Collections.Generic;
using UnityEngine;
using ValheimJS.Core;
using ValheimJS.Networking;

namespace ValheimJS.World;

/// <summary>
/// Technical ZDO ownership coordinator: short cooperative handovers, leases, and revision fencing
/// across peers without introducing gameplay policy.
/// </summary>
internal sealed class ZdoOwnership : IDisposable
{
    private const float RequestSeconds = 5f;
    private const float LeaseSeconds = 2f;
    private const int MaxRequests = 128;

    private sealed class Request
    {
        internal string Requester = "";
        internal string Token = "";
        internal long Peer;
        internal float Deadline;
        internal bool Granted;
        internal bool Released;
        internal bool Cancelled;
        internal bool HandoverInFlight;
        internal float HandoverRetryAt;
        internal uint Revision;
        internal string? Failure;
        internal readonly Dictionary<long, uint> Confirmed = new();
        internal readonly Dictionary<long, float> RetryAt = new();
        internal readonly HashSet<long> InFlight = new();
    }

    private sealed class Payload
    {
        public string Target { get; set; } = "";
        public string Token { get; set; } = "";
        public uint Revision { get; set; }
    }

    private sealed class Reply
    {
        public string Status { get; set; } = "not-owner";
        public uint Revision { get; set; }
    }

    private static ZdoOwnership? _instance;
    private readonly Core.Networking _network;
    private readonly NetworkChannel _channel;
    private readonly Func<long, bool>? _isPeerConnected;
    private readonly Dictionary<string, Request> _requests = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Reply> _handoverReplies = new(StringComparer.Ordinal);
    [ThreadStatic] private static bool _inVanillaRelease;
    private bool _disposed;

    internal ZdoOwnership(Core.Networking network, NetworkScope scope, Func<long, bool>? isPeerConnected = null)
    {
        _network = network;
        _isPeerConnected = isPeerConnected;
        _channel = scope.Channel("valheimjs.world.ownership.v1", "world-ownership");
        _channel.Handle<Payload, Reply>("request", HandleRequest);
        _channel.Handle<Payload, Reply>("observe", HandleObserve);
        _channel.On<Payload>("retire", HandleRetire);
        _instance = this;
    }

    internal static bool TryAcquire(ZNetView? view, string requester, out string reason)
    {
        if (_instance == null)
        {
            reason = "not-owner";
            return false;
        }

        return _instance.Acquire(view, requester, out reason);
    }

    internal static void Release(ZNetView? view, string requester)
    {
        var zdo = view != null && view.IsValid() ? view.GetZDO() : null;
        if (zdo != null)
        {
            ReleaseTarget(zdo.m_uid.ToString(), requester);
        }
    }

    internal static void ReleaseTarget(string handle, string requester)
    {
        if (_instance == null ||
            !_instance._requests.TryGetValue(handle, out var request) ||
            request.Requester != requester)
        {
            return;
        }

        var zdo = WorldManager.Zdo(handle);
        if (request.Granted && zdo != null && zdo.IsOwner() && zdo.DataRevision >= request.Revision)
        {
            _instance.Quarantine(handle, request, zdo);
        }
        else if (request.Granted || request.Peer != 0)
        {
            // Timeout/cancellation is not cancellation of the remote RPC. Keep its token so a
            // late grant is reconciled before this object may be handed to another peer.
            request.Cancelled = true;
            request.Deadline = float.MaxValue;
        }
        else
        {
            _instance._requests.Remove(handle);
        }
    }

    internal static void BeginVanillaRelease() => _inVanillaRelease = true;

    internal static void EndVanillaRelease() => _inVanillaRelease = false;

    internal static bool AllowVanillaOwnerChange(ZDO zdo, long owner)
    {
        if (!_inVanillaRelease || _instance == null || !zdo.IsOwner())
        {
            return true;
        }

        if (!_instance._requests.ContainsKey(zdo.m_uid.ToString()))
        {
            return true;
        }

        return owner != 0 && _instance.MayTransfer(zdo, owner);
    }

    // An owner update can arrive before its acknowledgement. While a request is in flight,
    // protect only a ZDO already owned locally, never claim one merely because it is pending.
    internal static bool CanRebalanceTo(ZDO zdo, long peer)
    {
        if (_instance == null || !zdo.IsOwner())
        {
            return true;
        }

        return _instance.MayTransfer(zdo, peer);
    }

    private void Quarantine(string id, Request request, ZDO zdo)
    {
        request.Released = true;
        request.Revision = zdo.DataRevision;
        request.Confirmed.Clear();
        request.RetryAt.Clear();
        request.InFlight.Clear();
        ZDOMan.instance?.ForceSendZDO(zdo.m_uid);
    }

    private bool TryRetireDisconnectedCancel(string id, Request request, ZDO zdo)
    {
        if (!request.Cancelled || request.Released || request.Granted || request.Peer == 0 ||
            _isPeerConnected == null || _isPeerConnected(request.Peer))
        {
            return false;
        }

        if (zdo.IsOwner())
        {
            // Promote to a locally-owned quarantine so the intact ZDO is usable immediately, while
            // still ensuring any future peer observes the current revision before rebalance.
            Quarantine(id, request, zdo);
        }
        else
        {
            _requests.Remove(id);
        }

        return true;
    }

    // After mutation, retain authority until the specific prospective owner confirms it has
    // the changed revision. A timeout is not permission to hand stale state to another peer.
    private bool MayTransfer(ZDO zdo, long peer)
    {
        var id = zdo.m_uid.ToString();
        if (!_requests.TryGetValue(id, out var request))
        {
            return true;
        }

        if (TryRetireDisconnectedCancel(id, request, zdo))
        {
            if (!_requests.TryGetValue(id, out request))
            {
                return true;
            }
        }

        var now = Time.realtimeSinceStartup;
        if (!request.Released)
        {
            if (request.Cancelled || (now < request.Deadline && request.Failure == null))
            {
                return false;
            }

            if (!request.Granted || zdo.DataRevision < request.Revision)
            {
                request.Cancelled = true;
                request.Deadline = float.MaxValue;
                return false;
            }

            Quarantine(id, request, zdo);
        }

        if (request.Revision != zdo.DataRevision)
        {
            Quarantine(id, request, zdo);
        }

        if (request.Confirmed.TryGetValue(peer, out var observed) && observed == request.Revision)
        {
            _requests.Remove(id);
            return true;
        }

        if (request.InFlight.Contains(peer) || (request.RetryAt.TryGetValue(peer, out var retry) && now < retry))
        {
            return false;
        }

        var revision = request.Revision;
        request.RetryAt[peer] = now + 2f;
        request.InFlight.Add(peer);
        ZDOMan.instance?.ForceSendZDO(peer, zdo.m_uid);
        try
        {
            _channel.RequestJson(peer, "observe", NetworkJson.Write(new Payload { Target = id, Revision = revision }), (error, json) =>
            {
                if (!_requests.TryGetValue(id, out var current) || !ReferenceEquals(current, request))
                {
                    return;
                }

                if (!current.Released || current.Revision != revision)
                {
                    return;
                }

                current.InFlight.Remove(peer);
                if (error != null || json == null)
                {
                    return;
                }

                try
                {
                    var reply = NetworkJson.Read<Reply>(json);
                    if (reply.Status == "observed" && reply.Revision >= revision)
                    {
                        current.Confirmed[peer] = revision;
                    }
                }
                catch
                {
                    // Keep authority until a valid acknowledgement arrives.
                }
            }, 2000);
        }
        catch
        {
            request.InFlight.Remove(peer);
        }

        return false;
    }

    private bool Acquire(ZNetView? view, string requester, out string reason)
    {
        reason = "not-owner";
        if (_disposed || WorldManager.Instance?.Authority != true || view == null || !view.IsValid() ||
            string.IsNullOrEmpty(requester))
        {
            return false;
        }

        var zdo = view.GetZDO();
        if (zdo == null)
        {
            return false;
        }

        var id = zdo.m_uid.ToString();
        var now = Time.realtimeSinceStartup;
        if (_requests.TryGetValue(id, out var existing))
        {
            TryRetireDisconnectedCancel(id, existing, zdo);
        }

        if (_requests.TryGetValue(id, out existing))
        {
            // Locally owned quarantined state may safely be used again; its next release will
            // fence the latest revision before any peer receives ownership.
            if (existing.Released && view.IsOwner())
            {
                existing.Requester = requester;
                existing.Released = false;
                existing.Granted = true;
                existing.Deadline = now + LeaseSeconds;
                existing.Confirmed.Clear();
                reason = "";
                return true;
            }

            if (existing.Cancelled)
            {
                reason = "ownership-busy";
                return false;
            }

            if (now >= existing.Deadline)
            {
                if (existing.Granted && view.IsOwner() && zdo.DataRevision >= existing.Revision)
                {
                    Quarantine(id, existing, zdo);
                }
                else if (existing.Granted || existing.Peer != 0)
                {
                    existing.Cancelled = true;
                    existing.Deadline = float.MaxValue;
                }
                else
                {
                    _requests.Remove(id);
                }

                if (existing.Requester == requester)
                {
                    reason = "ownership-timeout";
                    return false;
                }

                if (existing.Released || existing.Cancelled)
                {
                    reason = "ownership-busy";
                    return false;
                }
            }
            else
            {
                if (existing.Requester != requester)
                {
                    reason = "ownership-busy";
                    return false;
                }

                if (existing.Failure != null)
                {
                    reason = existing.Failure;
                    _requests.Remove(id);
                    return false;
                }

                if (existing.Granted && view.IsOwner() && zdo.DataRevision >= existing.Revision)
                {
                    reason = "";
                    return true;
                }

                reason = "ownership-pending";
                return false;
            }
        }

        // Bound state even when callers abandon a pending request.
        foreach (var pair in new List<KeyValuePair<string, Request>>(_requests))
        {
            if (!pair.Value.Released && !pair.Value.Cancelled && now >= pair.Value.Deadline)
            {
                var prior = WorldManager.Zdo(pair.Key);
                if (pair.Value.Granted && prior != null && prior.IsOwner() && prior.DataRevision >= pair.Value.Revision)
                {
                    Quarantine(pair.Key, pair.Value, prior);
                }
                else if (pair.Value.Granted || pair.Value.Peer != 0)
                {
                    pair.Value.Cancelled = true;
                    pair.Value.Deadline = float.MaxValue;
                }
                else
                {
                    _requests.Remove(pair.Key);
                }
            }
        }

        if (_requests.Count >= MaxRequests)
        {
            Plugin.Logger.LogWarning("zdo ownership: handover capacity exhausted; awaiting peer state acknowledgements");
            reason = "ownership-busy";
            return false;
        }

        if (view.IsOwner())
        {
            _requests[id] = new Request { Requester = requester, Granted = true, Deadline = now + LeaseSeconds };
            reason = "";
            return true;
        }

        if (!view.HasOwner())
        {
            view.ClaimOwnership();
            if (!view.IsOwner())
            {
                return false;
            }

            _requests[id] = new Request { Requester = requester, Granted = true, Deadline = now + LeaseSeconds };
            reason = "";
            return true;
        }

        var owner = zdo.GetOwner();
        if (!_network.Available || owner == 0)
        {
            return false;
        }

        var pending = new Request { Requester = requester, Token = Guid.NewGuid().ToString("N"), Peer = owner, Deadline = now + RequestSeconds };
        _requests.Add(id, pending);
        SendHandover(id, pending);
        reason = "ownership-pending";
        return false;
    }

    private void SendHandover(string id, Request pending)
    {
        if (pending.HandoverInFlight)
        {
            return;
        }

        pending.HandoverInFlight = true;
        pending.HandoverRetryAt = Time.realtimeSinceStartup + 2f;
        try
        {
            _channel.RequestJson(pending.Peer, "request", NetworkJson.Write(new Payload { Target = id, Token = pending.Token }), (error, json) =>
            {
                if (!_requests.TryGetValue(id, out var current) || !ReferenceEquals(current, pending))
                {
                    return;
                }

                current.HandoverInFlight = false;
                if (error != null || json == null)
                {
                    return; // uncertain: retry same idempotent token
                }

                try
                {
                    var reply = NetworkJson.Read<Reply>(json);
                    if (!current.Released)
                    {
                        if (reply.Status != "granted")
                        {
                            if (current.Cancelled)
                            {
                                _requests.Remove(id);
                            }
                            else
                            {
                                current.Failure = reply.Status;
                            }
                        }
                        else
                        {
                            current.Granted = true;
                            current.Revision = reply.Revision;
                            if (!current.Cancelled)
                            {
                                current.Deadline = Time.realtimeSinceStartup + LeaseSeconds;
                            }
                        }
                    }

                    RetireToken(pending.Peer, id, pending.Token);
                }
                catch
                {
                    // unknown result: reconcile with the same token
                }
            }, (int)(RequestSeconds * 1000));
        }
        catch
        {
            pending.HandoverInFlight = false;
        }
    }

    private void RetireToken(long peer, string id, string token)
    {
        if (_disposed || !_network.Available || peer == 0)
        {
            return;
        }

        try
        {
            _channel.Emit(peer, "retire", new Payload { Target = id, Token = token });
        }
        catch
        {
            // Peer may have disconnected; its reply cache is cleared when the session ends.
        }
    }

    internal void Tick()
    {
        if (_disposed)
        {
            return;
        }

        var now = Time.realtimeSinceStartup;
        foreach (var pair in new List<KeyValuePair<string, Request>>(_requests))
        {
            var request = pair.Value;
            var zdo = WorldManager.Zdo(pair.Key);
            if (zdo == null)
            {
                _requests.Remove(pair.Key);
                continue;
            }

            if (!request.Cancelled || request.Released)
            {
                continue;
            }

            if (request.Granted)
            {
                if (zdo.IsOwner() && zdo.DataRevision >= request.Revision)
                {
                    Quarantine(pair.Key, request, zdo);
                }

                continue;
            }

            if (TryRetireDisconnectedCancel(pair.Key, request, zdo))
            {
                continue;
            }

            if (!request.HandoverInFlight && now >= request.HandoverRetryAt && _network.Available)
            {
                SendHandover(pair.Key, request);
            }
        }
    }

    private Reply HandleRequest(NetworkMessage message, Payload payload)
    {
        var result = new Reply();
        // Only the connected authoritative server can request handover from a client.
        if (_disposed || WorldManager.Instance?.Authority != false || _network.ServerPeer == 0 ||
            message.Sender != _network.ServerPeer || payload == null ||
            payload.Token == null || payload.Token.Length != 32 ||
            !WorldManager.TryParseHandle(payload.Target, out var id))
        {
            return result;
        }

        var key = message.Sender + ":" + payload.Token;
        if (_handoverReplies.TryGetValue(key, out var previous))
        {
            return previous;
        }

        if (_handoverReplies.Count >= 1024)
        {
            result.Status = "ownership-busy";
            return result;
        }

        // Cache every decision before replying; retries with this token must never transfer again.
        _handoverReplies[key] = result;
        var zdo = ZDOMan.instance?.GetZDO(id);
        var instance = zdo == null ? null : ZNetScene.instance?.FindInstance(id);
        var view = instance != null ? instance.GetComponent<ZNetView>() : null;
        if (zdo == null || view == null || !view.IsValid() || !view.IsOwner())
        {
            return result;
        }

        var container = WorldContainer.FindForView(instance, view);
        if (container == null && instance!.GetComponent<Pickable>() == null && instance.GetComponent<CookingStation>() == null)
        {
            return result;
        }

        if (container != null && WorldContainer.IsInUse(container, zdo))
        {
            result.Status = "in-use";
            return result;
        }

        ZDOMan.instance!.ForceSendZDO(message.Sender, id);
        result.Revision = zdo.DataRevision;
        zdo.SetOwner(message.Sender);
        result.Status = "granted";
        return result;
    }

    private void HandleRetire(NetworkMessage message, Payload payload)
    {
        if (_disposed || WorldManager.Instance?.Authority != false || _network.ServerPeer == 0 ||
            message.Sender != _network.ServerPeer || payload == null ||
            payload.Token == null || payload.Token.Length != 32)
        {
            return;
        }

        _handoverReplies.Remove(message.Sender + ":" + payload.Token);
    }

    private Reply HandleObserve(NetworkMessage message, Payload payload)
    {
        var result = new Reply();
        if (_disposed || WorldManager.Instance?.Authority != false || _network.ServerPeer == 0 ||
            message.Sender != _network.ServerPeer || payload == null ||
            !WorldManager.TryParseHandle(payload.Target, out var id))
        {
            return result;
        }

        var zdo = ZDOMan.instance?.GetZDO(id);
        if (zdo != null && zdo.DataRevision >= payload.Revision)
        {
            result.Status = "observed";
            result.Revision = zdo.DataRevision;
        }

        return result;
    }

    public void Dispose()
    {
        _disposed = true;
        _requests.Clear();
        _handoverReplies.Clear();
        if (ReferenceEquals(_instance, this))
        {
            _instance = null;
        }
    }
}
