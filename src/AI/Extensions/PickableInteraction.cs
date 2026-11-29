using UnityEngine;
using ValheimJS.World;

namespace ValheimJS.AI.Extensions;

/// <summary>Executes a validated pick on the current authority for a scripted NPC.</summary>
internal static class PickableInteraction
{
    private const float PickRange = 3.5f;
    private static readonly int PickedKey = "picked".GetStableHashCode();
    private static readonly int EnabledKey = "enabled".GetStableHashCode();

    internal static bool Pick(WorldObject obj, string handle, out string? reason, string requester)
    {
        var success = PickCore(obj, handle, out reason, requester);
        if (!success && reason != "ownership-pending")
            NpcOwnership.ReleaseTarget(handle, requester);
        return success;
    }

    private static bool PickCore(WorldObject obj, string handle, out string? reason, string requester)
    {
        reason = null;
        if (!WorldManager.TryParseHandle(handle, out var id))
        {
            reason = "invalid-target";
            return false;
        }

        var scene = ZNetScene.instance;
        var instance = scene?.FindInstance(id);
        var pickable = instance?.GetComponent<Pickable>();
        if (pickable == null)
        {
            reason = "target-missing";
            return false;
        }

        if (obj.Character == null || obj.Character is not Humanoid humanoid)
        {
            reason = "body-inactive";
            return false;
        }

        if (Vector3.Distance(obj.Character.transform.position, pickable.transform.position) > PickRange)
        {
            reason = "out-of-range";
            return false;
        }

        if (!NpcOwnership.CanAccess(pickable.transform.position))
        {
            reason = "no-access";
            return false;
        }

        var view = instance!.GetComponent<ZNetView>();
        if (!NpcOwnership.TryAcquire(view, requester, out var ownershipReason))
        {
            reason = ownershipReason;
            return false;
        }
        try
        {
            // The state may have changed while the previous owner processed our request.
            var zdo = view.IsValid() ? view.GetZDO() : null;
            if (zdo == null || !view.IsOwner() ||
                !zdo.GetBool(EnabledKey, pickable.GetEnabled != 0) ||
                zdo.GetBool(PickedKey, pickable.GetPicked()))
            {
                reason = zdo == null ? "target-missing" : view.IsOwner() ? "not-ready" : "not-owner";
                return false;
            }

            var itemPrefab = pickable.m_itemPrefab;
            var itemDrop = itemPrefab != null ? itemPrefab.GetComponent<ItemDrop>() : null;
            if (itemDrop == null)
            {
                reason = "invalid-target";
                return false;
            }

            var inventory = humanoid.GetInventory();
            if (inventory == null || !inventory.CanAddItem(itemDrop.m_itemData, 1))
            {
                reason = inventory == null ? "no-inventory" : "no-room";
                return false;
            }

            var count = pickable.m_dontScale
                ? pickable.m_amount
                : Mathf.Max(pickable.m_minAmountScaled, Game.instance.ScaleDrops(itemPrefab, pickable.m_amount));
            var position = pickable.transform.position +
                           (pickable.m_spawnOffsetLocalTransform ? pickable.transform.up : Vector3.up) * pickable.m_spawnOffset;
            var rotation = Quaternion.identity;
            var pickedPrimary = false;

            for (var index = 0; index < count; index++)
            {
                var data = itemDrop.m_itemData.Clone();
                data.m_dropPrefab = itemPrefab;
                data.m_stack = 1;
                var dropped = ItemDrop.DropItem(data, 1, position, rotation);
                if (dropped != null)
                {
                    pickedPrimary |= humanoid.Pickup(dropped.gameObject, autoequip: false, autoPickupDelay: false);
                }
            }

            if (pickable.m_extraDrops != null && !pickable.m_extraDrops.IsEmpty())
            {
                foreach (var extra in pickable.m_extraDrops.GetDropListItems())
                {
                    if (extra?.m_dropPrefab == null) continue;
                    var dropped = ItemDrop.DropItem(extra, Mathf.Max(1, extra.m_stack), position, rotation);
                    if (dropped != null)
                    {
                        humanoid.Pickup(dropped.gameObject, autoequip: false, autoPickupDelay: false);
                    }
                }
            }

            if (pickable.m_pickEffector != null)
            {
                var effectPosition = pickable.m_pickEffectAtSpawnPoint ? position : pickable.transform.position;
                pickable.m_pickEffector.Create(effectPosition, rotation, null, 1f, -1, humanoid.GetZDOID());
            }

            view.InvokeRPC(ZNetView.Everybody, "RPC_SetPicked", true);
            if (pickable.m_aggravateRange > 0f)
            {
                BaseAI.AggravateAllInArea(pickable.transform.position, pickable.m_aggravateRange, BaseAI.AggravatedReason.Theif);
            }

            if (!pickedPrimary)
            {
                // Leave any uncollected drops in the world and report failure; RPC delivery or
                // spawning alone must not be mistaken for an item reaching the NPC inventory.
                reason = count == 0 ? "no-drops" : "pickup-failed";
                return false;
            }
            return true;
        }
        finally
        {
            // One-shot pickables can destroy their own ZNetView during RPC_SetPicked.
            NpcOwnership.ReleaseTarget(handle, requester);
        }
    }
}
