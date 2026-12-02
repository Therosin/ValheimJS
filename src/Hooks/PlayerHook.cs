using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using ValheimJS.Core;

namespace ValheimJS.Hooks;

/// <summary>
/// Join/leave detection.
/// <para>
/// Peer fields are not populated when the player list is first rewritten: the server's own entry
/// shows up as uid 0 with an empty name, and a connecting peer only gets its name after the
/// handshake finishes. So entries are filtered to "fully known peers" and the comparison is run
/// both on list rewrites and on the ~1 Hz heartbeat — a peer joins when it becomes known, not
/// when the socket opens.
/// </para>
/// </summary>
internal static class PlayerWatcher
{
    private static readonly Dictionary<long, string> Known = new();
    private static readonly Dictionary<long, string> Spawned = new();
    private static readonly Dictionary<long, string> Ready = new();
    private static readonly Dictionary<long, string> Dead = new();

    internal static void Poll()
    {
        Plugin.RefreshAccounts();
        var peers = ZNet.instance?.GetPeers();
        if (peers == null)
        {
            return;
        }

        var current = new Dictionary<long, string>();
        foreach (var peer in peers)
        {
            if (peer == null || peer.m_server || peer.m_uid == 0L || string.IsNullOrEmpty(peer.m_playerName))
            {
                continue;
            }

            current[peer.m_uid] = peer.m_playerName;
        }

        foreach (var (uid, name) in current)
        {
            if (!Known.ContainsKey(uid))
            {
                ValheimBridge.RaisePlayerJoin(uid, name);
            }
        }

        foreach (var (uid, name) in Known)
        {
            if (!current.ContainsKey(uid))
            {
                ValheimBridge.RaisePlayerLeave(uid, name);
            }
        }

        Known.Clear();
        foreach (var (uid, name) in current)
        {
            Known[uid] = name;
        }

        if (!GameEnvironment.IsServer()) return;
        var readyNow = new Dictionary<long, string>();
        foreach (var (uid, name) in current)
        {
            if (World.WorldManager.Instance?.PeerReady(uid) != true) continue;
            readyNow[uid] = name;
            if (!Ready.ContainsKey(uid))
            {
                ValheimBridge.RaisePlayerReady(uid, name);
            }
        }

        foreach (var (uid, name) in Ready)
        {
            if (!readyNow.ContainsKey(uid))
            {
                ValheimBridge.RaisePlayerUnready(uid, name);
            }
        }

        Ready.Clear();
        foreach (var (uid, name) in readyNow)
        {
            Ready[uid] = name;
        }
    }

    /// <summary>
    /// Character phase: a peer connects seconds before its character exists, and `player.*` only
    /// works once it does. Polled from the heartbeat so plugins get a reliable "can I touch it" event.
    /// </summary>
    internal static void PollSpawned()
    {
        var current = new Dictionary<long, string>();
        var dead = new HashSet<long>();
        foreach (var (uid, name, _, isDead) in PlayerLookup.Spawned())
        {
            current[uid] = name;
            if (isDead)
            {
                dead.Add(uid);
            }
        }

        foreach (var (uid, name) in current)
        {
            if (!Spawned.ContainsKey(uid))
            {
                ValheimBridge.RaisePlayerSpawned(uid, name);
            }
        }

        foreach (var (uid, name) in Spawned)
        {
            if (!current.ContainsKey(uid))
            {
                ValheimBridge.RaisePlayerDespawned(uid, name);
            }
        }

        foreach (var (uid, name) in current)
        {
            if (dead.Contains(uid) && !Dead.ContainsKey(uid))
            {
                ValheimBridge.RaisePlayerDied(uid, name);
            }
            else if (!dead.Contains(uid) && Dead.Remove(uid))
            {
                ValheimBridge.RaisePlayerRespawned(uid, name);
            }
        }

        Spawned.Clear();
        foreach (var (uid, name) in current)
        {
            Spawned[uid] = name;
        }

        Dead.Clear();
        foreach (var uid in dead)
        {
            Dead[uid] = current[uid];
        }
    }

    internal static void Reset()
    {
        Known.Clear();
        Spawned.Clear();
        Ready.Clear();
        Dead.Clear();
    }

    internal static IReadOnlyList<(long Uid, string Name)> Snapshot() =>
        Known.Select(entry => (entry.Key, entry.Value)).ToList();
}

/// <summary>Prompt poll whenever the game republishes the player list.</summary>
[ValheimJS.Scripting.Shared]
[HarmonyPatch(typeof(ZNet), "SendPlayerList")]
internal static class PlayerListHook
{
    [HarmonyPostfix]
    private static void Postfix()
    {
        try
        {
            PlayerWatcher.Poll();
        }
        catch (Exception exception)
        {
            Plugin.Logger.LogWarning("[PlayerHook] " + exception.Message);
        }
    }
}
