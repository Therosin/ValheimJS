using System;
using System.Collections.Generic;

namespace ValheimJS.Core;

/// <summary>
/// Bridge between game-side capture points (Harmony patches) and the JS host.
/// Patches call <see cref="Emit"/>; the plugin subscribes to <see cref="Emit"/> and
/// dispatches the matching JS hook. Kept static so patches need no plugin instance.
/// </summary>
public static class ValheimBridge
{
    /// <summary>(hookName, payloadJson) → delivered to every loaded JS plugin.</summary>
    public static Action<string, string>? Emit { get; set; }

    /// <summary>Provides the JSON world snapshot for <c>host.world()</c>.</summary>
    public static Func<string>? WorldSnapshot { get; set; }

    public static void RaiseChat(string channel, long senderId, string text)
    {
        Emit?.Invoke("onChat", $"{{\"channel\":{Quote(channel)},\"senderId\":{senderId},\"text\":{Quote(text)}}}");
    }

    public static void RaisePlayerJoin(long uid, string name)
    {
        Emit?.Invoke("onPlayerJoin", $"{{\"uid\":{uid},\"name\":{Quote(name)}}}");
    }

    public static void RaisePlayerSpawned(long uid, string name)
    {
        Emit?.Invoke("onPlayerSpawned", $"{{\"uid\":{uid},\"name\":{Quote(name)}}}");
    }

    public static void RaisePlayerDespawned(long uid, string name)
    {
        Emit?.Invoke("onPlayerDespawned", $"{{\"uid\":{uid},\"name\":{Quote(name)}}}");
    }

    public static void RaisePlayerReady(long uid, string name)
    {
        Emit?.Invoke("onPlayerReady", $"{{\"uid\":{uid},\"name\":{Quote(name)}}}");
    }

    public static void RaisePlayerUnready(long uid, string name)
    {
        Emit?.Invoke("onPlayerUnready", $"{{\"uid\":{uid},\"name\":{Quote(name)}}}");
    }

    public static void RaisePlayerLeave(long uid, string name)
    {
        Emit?.Invoke("onPlayerLeave", $"{{\"uid\":{uid},\"name\":{Quote(name)}}}");
    }

    public static void RaisePlayerDied(long uid, string name)
    {
        Emit?.Invoke("onPlayerDied", $"{{\"uid\":{uid},\"name\":{Quote(name)}}}");
    }

    public static void RaisePlayerRespawned(long uid, string name)
    {
        Emit?.Invoke("onPlayerRespawned", $"{{\"uid\":{uid},\"name\":{Quote(name)}}}");
    }

    public static void RaisePlayerPickup(string item, string? prefab, int count)
    {
        Emit?.Invoke("onPlayerPickup",
            $"{{\"item\":{Quote(item)},\"prefab\":{(prefab == null ? "null" : Quote(prefab))},\"count\":{count}}}");
    }

    public static void RaiseContainerOpened(string name, string prefab, double x, double y, double z)
    {
        Emit?.Invoke("onContainerOpened",
            $"{{\"name\":{Quote(name)},\"prefab\":{Quote(prefab)},\"x\":{x.ToString(System.Globalization.CultureInfo.InvariantCulture)}," +
            $"\"y\":{y.ToString(System.Globalization.CultureInfo.InvariantCulture)},\"z\":{z.ToString(System.Globalization.CultureInfo.InvariantCulture)}}}");
    }

    /// <summary>
    /// Publishes a vanilla creature death through the event relay: the authority emits it to
    /// plugins (dedup by ZDOID), a client relays it to the authority. Exactly one process owns
    /// the occurrence, so exactly one path runs.
    /// </summary>
    public static void RaiseCharacterDied(
        string zdoId, string name, string prefab, bool isPlayer, bool isBoss, double x, double y, double z)
    {
        var json =
            $"{{\"zdoId\":{Quote(zdoId)},\"name\":{Quote(name)},\"prefab\":{Quote(prefab)},\"isPlayer\":{(isPlayer ? "true" : "false")}," +
            $"\"isBoss\":{(isBoss ? "true" : "false")}," +
            $"\"x\":{x.ToString(System.Globalization.CultureInfo.InvariantCulture)}," +
            $"\"y\":{y.ToString(System.Globalization.CultureInfo.InvariantCulture)}," +
            $"\"z\":{z.ToString(System.Globalization.CultureInfo.InvariantCulture)}}}";
        var relay = Plugin.RelayOrNull;
        if (relay != null)
        {
            relay.Publish("onCharacterDied", zdoId, json);
        }
        else
        {
            Emit?.Invoke("onCharacterDied", json);
        }
    }

    public static void RaiseCharacterSpawned(string name, string prefab, bool isBoss, double x, double y, double z)
    {
        Emit?.Invoke("onCharacterSpawned",
            $"{{\"name\":{Quote(name)},\"prefab\":{Quote(prefab)},\"isBoss\":{(isBoss ? "true" : "false")}," +
            $"\"x\":{x.ToString(System.Globalization.CultureInfo.InvariantCulture)}," +
            $"\"y\":{y.ToString(System.Globalization.CultureInfo.InvariantCulture)}," +
            $"\"z\":{z.ToString(System.Globalization.CultureInfo.InvariantCulture)}}}");
    }

    public static void RaiseItemAdded(
        string item, string? prefab, int count, int quality, long crafterId, string crafterName)
    {
        Emit?.Invoke("onItemAdded",
            $"{{\"item\":{Quote(item)},\"prefab\":{(prefab == null ? "null" : Quote(prefab))},\"count\":{count}," +
            $"\"quality\":{quality},\"crafterId\":{crafterId},\"crafterName\":{Quote(crafterName ?? string.Empty)}}}");
    }

    public static void RaiseDamage(
        string target,
        bool targetIsPlayer,
        string attacker,
        bool attackerIsPlayer,
        float damage,
        float targetHealth,
        float targetMaxHealth,
        string hitType)
    {
        var json = "{" +
                   $"\"target\":{Quote(target)}," +
                   $"\"targetIsPlayer\":{(targetIsPlayer ? "true" : "false")}," +
                   $"\"attacker\":{Quote(attacker)}," +
                   $"\"attackerIsPlayer\":{(attackerIsPlayer ? "true" : "false")}," +
                   $"\"damage\":{F(damage)}," +
                   $"\"targetHealth\":{F(targetHealth)}," +
                   $"\"targetMaxHealth\":{F(targetMaxHealth)}," +
                   $"\"hitType\":{Quote(hitType)}" +
                   "}";
        Emit?.Invoke("onDamage", json);
    }

    public static void RaiseServerTick()
    {
        Emit?.Invoke("onServerTick", WorldSnapshot?.Invoke() ?? "{}");
    }

    private static string F(float value) => value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    internal static string Quote(string? value) => ValheimJS.Utils.Json.Quote(value);
}
