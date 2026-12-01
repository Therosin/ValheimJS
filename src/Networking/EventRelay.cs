using System;
using System.Collections.Generic;
using System.Linq;
using ValheimJS.Core;
using Network = ValheimJS.Core.Networking;

namespace ValheimJS.Networking;

/// <summary>
/// Publishes one-time world events to plugins with at-most-once delivery, no matter which
/// process observed them. Vanilla moves mob ZDO ownership to the engaging player, so mob deaths
/// execute on that player's client; the relay carries them to the authority, which re-emits them
/// exactly like authority-observed events.
/// <para>
/// <b>Agreement model:</b> every report of the same occurrence carries the same stable key
/// (e.g. the character's ZDOID). The authority publishes the first report of a key it has not
/// seen within <see cref="DuplicateWindowSeconds"/> and silently drops later reports — races
/// where two processes observe the same death during an ownership transfer collapse into one
/// plugin event. First-report-wins, not quorum: with a stable identity there is nothing to
/// agree on, and no observer is privileged.
/// </para>
/// <para>
/// Relay content is observational (no authority decisions ride it) and the routed sender id is
/// a client assertion, per the networking contract — event visibility, not anti-cheat.
/// </para>
/// </summary>
public sealed class EventRelay : IDisposable
{
    internal const string Channel = "valheimjs:relay";
    internal const double DuplicateWindowSeconds = 30;
    /// <summary>Event names the authority accepts for publication, keyed by capture point.</summary>
    internal static readonly string[] RelayableEvents = { "onCharacterDied" };

    private readonly Network _network;
    private readonly Func<bool> _isAuthority;
    private readonly Action<string, string>? _publishLocal;
    private readonly Func<double> _clock;
    private readonly double _windowSeconds;
    private readonly NetworkScope? _scope;
    private readonly Dictionary<string, double> _seen = new(StringComparer.Ordinal);
    private double _lastPrune;

    /// <summary>
    /// Authority side: local emissions go through <see cref="Publish"/>; relayed reports arrive
    /// here and re-emit through the same dedup. Non-authority side: pass no callback; hooks use
    /// <see cref="ForwardToAuthority"/>. Authority, clock and window are injectable for probes.
    /// </summary>
    public EventRelay(Network network, Action<string, string>? publishLocal = null,
        Func<bool>? isAuthority = null, Func<double>? clock = null, double windowSeconds = DuplicateWindowSeconds)
    {
        _network = network ?? throw new ArgumentNullException(nameof(network));
        _isAuthority = isAuthority ?? (() => false);
        _publishLocal = publishLocal;
        _clock = clock ?? DefaultClock;
        _windowSeconds = windowSeconds > 0 ? windowSeconds : DuplicateWindowSeconds;
        _scope = network.OpenScope();
        foreach (var eventName in RelayableEvents)
        {
            _scope.Channel(Channel).OnJson(eventName, Receive);
        }
    }

    /// <summary>
    /// Publishes a locally-observed occurrence to plugins. On the authority this emits (unless a
    /// duplicate); on a client it forwards to the authority instead. Exactly one process owns an
    /// occurrence, so exactly one publish path is taken.
    /// </summary>
    public void Publish(string eventName, string key, string json)
    {
        if (!IsRelayable(eventName) || string.IsNullOrEmpty(key))
        {
            return;
        }

        if (_isAuthority())
        {
            if (MarkSeen(key))
            {
                _publishLocal?.Invoke(eventName, json);
            }

            return;
        }

        // Client observation: hand it to the authority; the authority's dedup decides.
        ForwardToAuthority(eventName, key, json);
    }

    /// <summary>Client side: forwards a locally-observed occurrence (with its stable key) to the authority.</summary>
    public void ForwardToAuthority(string eventName, string key, string json)
    {
        if (_isAuthority() || _scope == null)
        {
            return;
        }

        var server = _network.ServerPeer;
        if (server == 0 || !IsRelayable(eventName) || string.IsNullOrEmpty(key))
        {
            return;
        }

        var payload = NetworkJson.Write(new Envelope { Key = key, Payload = json });
        _scope.Channel(Channel).EmitJson(server, eventName, payload);
    }

    private void Receive(NetworkMessage message, string json)
    {
        if (!_isAuthority() || message.Sender <= 0)
        {
            return;
        }

        try
        {
            var envelope = NetworkJson.Read<Envelope>(json);
            if (MarkSeen(envelope.Key ?? ""))
            {
                _publishLocal!(message.Event, envelope.Payload ?? "");
            }
        }
        catch (Exception exception)
        {
            Plugin.Logger.LogWarning("[EventRelay] relay failed: " + exception.Message);
        }
    }

    /// <summary>True when this key has not been published within the duplicate window; records it either way.</summary>
    private bool MarkSeen(string key)
    {
        var now = _clock();
        if (_lastPrune == 0 || now - _lastPrune > _windowSeconds)
        {
            _lastPrune = now;
            foreach (var expired in _seen.Where(pair => now - pair.Value > _windowSeconds).ToList())
            {
                _seen.Remove(expired.Key);
            }
        }

        if (_seen.TryGetValue(key, out var seenAt) && now - seenAt <= _windowSeconds)
        {
            return false;
        }

        _seen[key] = now;
        return true;
    }

    private static bool IsRelayable(string eventName) => Array.IndexOf(RelayableEvents, eventName) >= 0;

    private static double DefaultClock() => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;

    public void Dispose() => _scope?.Dispose();

    private sealed class Envelope
    {
        [Newtonsoft.Json.JsonProperty("key")] public string? Key { get; set; }
        [Newtonsoft.Json.JsonProperty("payload")] public string? Payload { get; set; }
    }
}
