using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using ValheimJS.Utils;

namespace ValheimJS.Networking;

/// <summary>
/// Unity-side application of inventory requests for <see cref="PlayerInventoryService"/>:
/// the local player's inventory, mutated through vanilla code paths. Runs on the owning
/// client (a ValheimJS client process or player host); the dedicated server has no local
/// player and never installs this.
/// </summary>
internal static class PlayerInventoryClient
{
    internal static void Install(PlayerInventoryService service) =>
        service.InstallClientResponder(Read, Grant, Take);

    private static Inventory RequireInventory()
    {
        var inventory = global::Player.m_localPlayer != null
            ? global::Player.m_localPlayer.GetInventory()
            : null;
        return inventory ?? throw new InvalidOperationException("inventory: no local player on this process");
    }

    /// <summary>The shared-name key the vanilla count/remove helpers match on.</summary>
    private static string SharedNameFor(string prefab)
    {
        var item = ObjectDB.instance?.GetItemPrefab(prefab)?.GetComponent<ItemDrop>();
        if (item == null)
        {
            throw new ArgumentException($"inventory: unknown item prefab '{prefab}'");
        }

        return item.m_itemData.m_shared.m_name;
    }

    private static string PrefabName(ItemDrop.ItemData item) =>
        item.m_dropPrefab != null
            ? item.m_dropPrefab.name
            : item.m_shared.m_name;

    private static string Read(string requestJson)
    {
        var inventory = RequireInventory();
        var items = new List<string>();
        foreach (var item in inventory.GetAllItems())
        {
            items.Add(
                "{\"prefab\":" + Json.Quote(PrefabName(item)) +
                ",\"count\":" + item.m_stack +
                ",\"quality\":" + item.m_quality +
                ",\"variant\":" + item.m_variant + "}");
        }

        return "{\"ok\":true,\"items\":[" + string.Join(",", items) + "]}";
    }

    private static string Grant(string requestJson)
    {
        var request = NetworkJson.Read<GrantRequest>(requestJson);
        if (string.IsNullOrWhiteSpace(request.Prefab) || request.Count < 1)
        {
            throw new ArgumentException("inventory: prefab and a count of at least 1 are required");
        }

        var inventory = RequireInventory();
        var quality = Math.Max(1, request.Quality);
        var added = inventory.AddItem(request.Prefab, request.Count, quality, request.Variant,
            crafterID: 0L, crafterName: "ValheimJS", new Vector2i(-1, -1), cheated: false);
        if (added != null)
        {
            return "{\"ok\":true,\"dropped\":false,\"count\":" + request.Count + "}";
        }

        // Inventory full: vanilla behaviour for grants is a drop at the player's feet.
        var dropPrefab = ObjectDB.instance?.GetItemPrefab(request.Prefab)
            ?? throw new ArgumentException($"inventory: unknown item prefab '{request.Prefab}'");
        var position = global::Player.m_localPlayer.transform.position +
                       global::Player.m_localPlayer.transform.forward * 1.5f + Vector3.up;
        var instance = UnityEngine.Object.Instantiate(dropPrefab, position, Quaternion.identity);
        var drop = instance.GetComponent<ItemDrop>();
        drop.m_itemData.m_quality = quality;
        drop.SetStack(request.Count);
        return "{\"ok\":true,\"dropped\":true,\"count\":" + request.Count + "}";
    }

    private static string Take(string requestJson)
    {
        var request = NetworkJson.Read<TakeRequest>(requestJson);
        if (string.IsNullOrWhiteSpace(request.Prefab) || request.Count < 1)
        {
            throw new ArgumentException("inventory: prefab and a count of at least 1 are required");
        }

        var inventory = RequireInventory();
        var sharedName = SharedNameFor(request.Prefab);
        var held = inventory.CountItems(sharedName, request.Quality, matchWorldLevel: false);
        if (held < request.Count)
        {
            return "{\"ok\":false,\"reason\":\"missing\",\"held\":" + held + "}";
        }

        inventory.RemoveItem(sharedName, request.Count, request.Quality, worldLevelBased: false);
        return "{\"ok\":true,\"count\":" + request.Count + "}";
    }

    private sealed class GrantRequest
    {
        [Newtonsoft.Json.JsonProperty("prefab")] public string Prefab { get; set; } = "";
        [Newtonsoft.Json.JsonProperty("count")] public int Count { get; set; }
        [Newtonsoft.Json.JsonProperty("quality")] public int Quality { get; set; } = 1;
        [Newtonsoft.Json.JsonProperty("variant")] public int Variant { get; set; }
    }

    private sealed class TakeRequest
    {
        [Newtonsoft.Json.JsonProperty("prefab")] public string Prefab { get; set; } = "";
        [Newtonsoft.Json.JsonProperty("count")] public int Count { get; set; }
        [Newtonsoft.Json.JsonProperty("quality")] public int Quality { get; set; } = -1;
    }
}
