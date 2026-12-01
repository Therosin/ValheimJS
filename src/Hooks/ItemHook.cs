using HarmonyLib;
using UnityEngine;
using ValheimJS.Core;

namespace ValheimJS.Hooks;

/// <summary>
/// Item and container events on the process that owns the interaction (the local player's
/// client, including a player host). A dedicated server never sees them — vanilla does not
/// replicate player inventories or remote UI state, so there is no authority-side funnel.
/// </summary>
internal static class ItemHooks
{
    /// <summary>Manual pickup and auto-pickup both funnel through <c>Humanoid.Pickup</c>.</summary>
    [ValheimJS.Scripting.Shared]
    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.Pickup))]
    internal static class PlayerPickupHook
    {
        private static void Postfix(Humanoid __instance, GameObject go, bool __result)
        {
            if (!__result || Player.m_localPlayer == null || __instance != Player.m_localPlayer)
            {
                return;
            }

            var drop = go != null ? go.GetComponent<ItemDrop>() : null;
            if (drop == null)
            {
                return;
            }

            ValheimBridge.RaisePlayerPickup(
                drop.m_itemData.m_shared.m_name,
                drop.m_itemData.m_dropPrefab != null ? drop.m_itemData.m_dropPrefab.name : null,
                drop.m_itemData.m_stack);
        }
    }

    /// <summary>
    /// The name-based <c>Inventory.AddItem</c> overload is the crafted/granted path; the pickup
    /// path uses the ItemData overload above. Local-player inventories only.
    /// </summary>
    [ValheimJS.Scripting.Shared]
    [HarmonyPatch(typeof(Inventory), nameof(Inventory.AddItem), new[]
    {
        typeof(string), typeof(int), typeof(int), typeof(int), typeof(long), typeof(string),
        typeof(Vector2i), typeof(bool), typeof(bool), typeof(bool)
    })]
    internal static class ItemAddedHook
    {
        private static void Postfix(
            Inventory __instance, string name, int stack, int quality,
            long crafterID, string crafterName, ItemDrop.ItemData __result)
        {
            if (__result == null || Player.m_localPlayer == null ||
                __instance != Player.m_localPlayer.GetInventory())
            {
                return;
            }

            ValheimBridge.RaiseItemAdded(
                __result.m_shared.m_name,
                __result.m_dropPrefab != null ? __result.m_dropPrefab.name : name,
                stack, quality, crafterID, crafterName);
        }
    }

    /// <summary>
    /// The actual container-open moment on the opener's client (Show is also used for the
    /// crafting panel with a null container). NPC inventory panels are plugin-driven UI, not
    /// world containers, and are excluded.
    /// </summary>
    [ValheimJS.Scripting.Shared]
    [HarmonyPatch(typeof(InventoryGui), nameof(InventoryGui.Show))]
    internal static class ContainerOpenedHook
    {
        private static void Postfix(Container container)
        {
            if (container == null || Player.m_localPlayer == null ||
                container.GetComponent<ValheimJS.World.NpcInventoryUi>() != null)
            {
                return;
            }

            const string CloneSuffix = "(Clone)";
            var prefab = container.name.Replace(CloneSuffix, string.Empty);
            var position = container.transform.position;
            ValheimBridge.RaiseContainerOpened(
                container.GetHoverName(), prefab, position.x, position.y, position.z);
        }
    }
}
