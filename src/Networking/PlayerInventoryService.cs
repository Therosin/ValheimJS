using System;
using ValheimJS.Core;
using Network = ValheimJS.Core.Networking;
using ValheimJS.Utils;

namespace ValheimJS.Networking;

/// <summary>
/// Player inventory transport over the <see cref="Channel"/>. The world authority requests;
/// the owning client (ValheimJS process with a local player) applies the change through vanilla
/// inventory code and answers. Vanilla keeps player inventories client-owned; this is a
/// server-authoritative request / client-applied change / acknowledged contract, not replication.
/// <para>
/// Unity inventory access is injected as delegates so the transport and its validation run
/// everywhere, including the harness. See <see cref="InstallClientResponder"/>.
/// </para>
/// </summary>
public sealed class PlayerInventoryService : IDisposable
{
    internal const string Channel = "valheimjs:player";
    internal const int DefaultTimeoutMs = 10000;
    internal const int MaxTimeoutMs = 60000;
    private readonly Network _network;
    private readonly Func<string, long?> _peerFor;
    private readonly Func<long> _ownPeerId;
    private readonly NetworkScope _scope;

    /// <summary>
    /// <paramref name="ownPeerId"/> returns this process's routed uid when it may act as the
    /// inventory authority for its local player (player host / single player), or 0. Needed
    /// because <c>ServerPeer</c> is 0 on a player host: local delivery carries the host's own id.
    /// </summary>
    public PlayerInventoryService(Network network, Func<string, long?> peerFor, Func<long>? ownPeerId = null)
    {
        _network = network ?? throw new ArgumentNullException(nameof(network));
        _peerFor = peerFor ?? throw new ArgumentNullException(nameof(peerFor));
        _ownPeerId = ownPeerId ?? (() => 0);
        _scope = network.OpenScope();
    }

    /// <summary>
    /// Registers the owning client's responder. The three delegates receive the request JSON and
    /// return the reply JSON; they may throw, which is reported as a request error. They must be
    /// called on the game thread by the transport pump.
    /// </summary>
    public void InstallClientResponder(
        Func<string, string> read,
        Func<string, string> grant,
        Func<string, string> take)
    {
        if (read == null || grant == null || take == null)
        {
            throw new ArgumentNullException(nameof(read), "client responders are required");
        }

        _scope.Channel(Channel).HandleJson("inv:read", EnforceSender(read));
        _scope.Channel(Channel).HandleJson("inv:grant", EnforceSender(grant));
        _scope.Channel(Channel).HandleJson("inv:take", EnforceSender(take));
    }

    /// <summary>Sends an inventory request to the owning peer; done(error, replyJson) runs on the game thread.</summary>
    public void Request(string owner, string playerId, string op, string requestJson,
        Action<string?, string?> done, int timeoutMs = DefaultTimeoutMs)
    {
        if (timeoutMs < 1 || timeoutMs > MaxTimeoutMs)
        {
            throw new ArgumentOutOfRangeException(nameof(timeoutMs), $"inventory: timeoutMs must be 1..{MaxTimeoutMs}");
        }

        var peer = _peerFor(playerId);
        if (peer == null || peer <= 0)
        {
            done?.Invoke($"inventory.{op}: player '{playerId}' is not connected to a ValheimJS client", null);
            return;
        }

        _scope.Request(owner, peer.Value, Channel, op, requestJson, timeoutMs, done);
    }

    /// <summary>Cancels pending requests owned by a plugin and drops its registrations (unload/reload).</summary>
    public void Release(string owner) => _scope.Release(owner);

    private Func<NetworkMessage, string, string?> EnforceSender(Func<string, string> apply)
    {
        return (message, requestJson) =>
        {
            // Sender is a routed peer-id assertion (see the networking contract): acceptable
            // for the same trust level as vanilla, never treated as proof of integrity.
            // On a player host the authority's own requests are delivered locally, carrying the
            // host's own uid (ServerPeer is 0 there), so the authority's own id is accepted too.
            var serverPeer = _network.ServerPeer;
            if (message.Sender <= 0 ||
                (message.Sender != serverPeer && message.Sender != _ownPeerId()))
            {
                return NetworkJson.Write(new Reply(false, "inventory: request did not come from the server"));
            }

            try
            {
                return apply(requestJson);
            }
            catch (Exception exception)
            {
                return NetworkJson.Write(new Reply(false, exception.Message));
            }
        };
    }

    public void Dispose() => _scope.Dispose();

    /// <summary>Wire reply shape for responder errors; ops reply with op-specific JSON.</summary>
    internal readonly struct Reply
    {
        [System.Runtime.Serialization.DataMember(Name = "ok")] public readonly bool Ok;
        [System.Runtime.Serialization.DataMember(Name = "error")] public readonly string? Error;
        public Reply(bool ok, string? error) { Ok = ok; Error = error; }
    }
}
