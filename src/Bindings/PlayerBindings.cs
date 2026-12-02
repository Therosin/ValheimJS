using System;
using System.Collections.Generic;
using Jint.Native;
using UnityEngine;
using ValheimJS.Core;
using ValheimJS.Scripting.Binding;
using ValheimJS.Scripting.Types;

namespace ValheimJS.Bindings;

/// <summary>
/// Player surface. The native <see cref="Player"/> type is registered once; methods return
/// per-plugin JS instances from the type registry. `online` exists only on the dedicated server,
/// `local` only on a client; `get` resolves a single known player anywhere.
/// </summary>
[JsBinder("players", Phase = JsBindPhase.Gameplay, Order = 140,
    Description = "Players: local identity, lookups and the authoritative online roster.")]
internal sealed class PlayerBindings : JsBindings
{
    private JsNativeType? _playerType;

    public PlayerBindings(JsBindingContext context) : base(context)
    {
    }

    public override void Install(JsTypeRegistry types) =>
        _playerType = types.Register<ValheimJS.Entities.Player>();

    [JsBinding(ReturnKind = JsReturnKind.Native, Returns = "ValheimPlayer | null",
        Availability = JsAvailability.Client,
        Description = "This process's local player, or null on a dedicated server.")]
    public JsValue Local() => ToScript(ValheimJS.Entities.PlayerDirectory.Local());

    [JsBinding(ReturnKind = JsReturnKind.Native, Returns = "ValheimPlayer | null",
        Description = "One connected player by routed uid or platform id, or null.")]
    public JsValue Get(string id) => ToScript(ValheimJS.Entities.PlayerDirectory.Get(id));

    [JsBinding(ReturnKind = JsReturnKind.Native, Returns = "ValheimPlayer[]",
        Availability = JsAvailability.Server,
        Description = "Connected players with a spawned character; live authority only.")]
    public JsValue Online()
    {
        var values = new List<JsValue>();
        foreach (var player in ValheimJS.Entities.PlayerDirectory.Online())
        {
            values.Add(ToScript(player));
        }

        return JsPayload.Array(Engine, values);
    }

    [JsBinding(Description = "True once the player's client reports its world is actually playable.")]
    public bool Ready(string id) => ValheimJS.Entities.PlayerDirectory.Get(id)?.Ready == true;

    [JsBinding(Description = "Heals a player by relaying the vanilla owner-executed heal RPC. Fire-and-forget; authority only.")]
    public void Heal(string id, double amount)
    {
        var zdo = ResolveForMutation(id, "heal");
        if (!float.IsFinite((float)amount) || amount <= 0 || amount > MaxHeal)
        {
            throw new ArgumentException($"players.heal: amount must be between 0 and {MaxHeal}");
        }

        Routed(zdo, "RPC_Heal", (float)amount, true);
    }

    [JsBinding(Description = "Teleports a player through the vanilla teleport RPC. Fire-and-forget; authority only.")]
    public void Teleport(string id, double x, double y, double z)
    {
        var player = ValheimJS.Entities.PlayerDirectory.Get(id)
            ?? throw new ArgumentException($"players.teleport: player '{id}' was not found");
        if (!GameEnvironment.IsServer())
        {
            throw new InvalidOperationException(NoAuthority);
        }

        var position = new Vector3((float)x, (float)y, (float)z);
        if (!Check(position))
        {
            throw new ArgumentException("players.teleport: position must be finite");
        }

        var routed = ZRoutedRpc.instance
            ?? throw new InvalidOperationException("players.teleport: world is not ready");
        routed.InvokeRoutedRPC(player.UidValue, "RPC_TeleportPlayer", position, Quaternion.identity, true);
    }

    [JsBinding(Description = "Applies a status effect by its prefab name (e.g. 'Rested'). Fire-and-forget; authority only.")]
    public void ApplyStatus(string id, string statusName)
    {
        var zdo = ResolveForMutation(id, "applyStatus");
        if (string.IsNullOrWhiteSpace(statusName))
        {
            throw new ArgumentException("players.applyStatus: statusName is required");
        }

        var hash = 0;
        var effects = ObjectDB.instance != null ? ObjectDB.instance.m_StatusEffects : null;
        foreach (var effect in effects ?? new List<global::StatusEffect>())
        {
            if (!string.Equals(effect.name, statusName, StringComparison.Ordinal)) continue;
            hash = effect.NameHash();
            break;
        }

        if (hash == 0)
        {
            throw new ArgumentException($"players.applyStatus: no status effect named '{statusName}' in ObjectDB");
        }

        Routed(zdo, "RPC_AddStatusEffect", hash, false, 0, 0f, 0);
    }

    [JsNullable]
    [JsBinding(Description = "Drops an item stack at a player's position (vanilla clients pick it up). Authority only.")]
    public string? DropItem(string id, string prefabName, int count, int quality = 1)
    {
        var player = ValheimJS.Entities.PlayerDirectory.Get(id)
            ?? throw new ArgumentException($"players.dropItem: player '{id}' was not found");
        if (!GameEnvironment.IsServer())
        {
            throw new InvalidOperationException(NoAuthority);
        }

        if (string.IsNullOrWhiteSpace(prefabName) || count < 1)
        {
            throw new ArgumentException("players.dropItem: prefab name and a count of at least 1 are required");
        }

        var zdo = player.CharacterZdo ?? throw new InvalidOperationException("players.dropItem: the player has no spawned character");
        var prefab = ObjectDB.instance?.GetItemPrefab(prefabName)
            ?? throw new ArgumentException($"players.dropItem: item prefab '{prefabName}' was not found");
        var scene = ZNetScene.instance ?? throw new InvalidOperationException("players.dropItem: world is not ready");
        if (!scene.IsAreaReady(zdo.GetPosition()))
        {
            Plugin.Logger.LogWarning($"players.dropItem: area not ready at {zdo.GetPosition()}");
            return null;
        }

        var position = zdo.GetPosition() + Vector3.up * 1.5f;
        var instance = UnityEngine.Object.Instantiate(prefab, position, Quaternion.identity);
        var drop = instance.GetComponent<ItemDrop>();
        if (drop == null)
        {
            UnityEngine.Object.Destroy(instance);
            Plugin.Logger.LogWarning($"players.dropItem: '{prefabName}' has no ItemDrop component");
            return null;
        }

        drop.m_itemData.m_quality = Mathf.Max(1, quality);
        drop.SetStack(count);
        return instance.GetComponent<ZNetView>().GetZDO()?.m_uid.ToString();
    }

    private ZDO ResolveForMutation(string id, string op)
    {
        var player = ValheimJS.Entities.PlayerDirectory.Get(id)
            ?? throw new ArgumentException($"players.{op}: player '{id}' was not found");
        if (!GameEnvironment.IsServer())
        {
            throw new InvalidOperationException(NoAuthority);
        }

        var zdo = player.CharacterZdo;
        if (zdo == null || !zdo.IsValid())
        {
            throw new InvalidOperationException($"players.{op}: the player has no spawned character");
        }

        return zdo;
    }

    private static void Routed(ZDO zdo, string method, params object[] parameters)
    {
        var routed = ZRoutedRpc.instance
            ?? throw new InvalidOperationException($"players: world is not ready ('{method}' needs the routed RPC bus)");
        routed.InvokeRoutedRPC(zdo.GetOwner(), zdo.m_uid, method, parameters);
    }

    private static bool Check(Vector3 position) =>
        float.IsFinite(position.x) && float.IsFinite(position.y) && float.IsFinite(position.z);

    private const string NoAuthority = "players: this process does not have live world authority";
    private const float MaxHeal = 1000f;

    private JsValue ToScript(ValheimJS.Entities.Player? player)
    {
        if (player == null || _playerType == null)
        {
            return JsValue.Null;
        }

        return Context.Types.Instance(_playerType, player);
    }
}
