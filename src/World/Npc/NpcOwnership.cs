using System.Collections;
using System.Reflection;
using UnityEngine;

namespace ValheimJS.World;

/// <summary>
/// NPC gameplay policy over ZDO access (ward permissions) delegating technical ownership
/// handovers and revision fencing to <see cref="ZdoOwnership"/>.
/// </summary>
internal static class NpcOwnership
{
    private static readonly FieldInfo? Areas = typeof(PrivateArea).GetField("m_allAreas", BindingFlags.Static | BindingFlags.NonPublic);
    private static readonly MethodInfo? AreaEnabled = typeof(PrivateArea).GetMethod("IsEnabled", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly MethodInfo? AreaContains = typeof(PrivateArea).GetMethod("IsInside", BindingFlags.Instance | BindingFlags.NonPublic);

    internal static bool TryAcquire(ZNetView? view, string requester, out string reason)
    {
        if (view != null && view.IsValid() && !CanAccess(view.transform.position))
        {
            reason = "no-access";
            return false;
        }

        return ZdoOwnership.TryAcquire(view, requester, out reason);
    }

    // NPCs currently have no player identity to evaluate ward permissions against. Never
    // substitute the connected client's identity, and never dereference a missing headless player.
    internal static bool CanAccess(Vector3 position)
    {
        if (Areas == null || AreaEnabled == null || AreaContains == null) return false;
        try
        {
            if (Areas.GetValue(null) is not IEnumerable areas) return false;
            foreach (var area in areas)
                if (area != null && AreaEnabled.Invoke(area, null) is true &&
                    AreaContains.Invoke(area, new object[] { position, 0f }) is true) return false;
            return true;
        }
        catch { return false; }
    }

    internal static void Release(ZNetView? view, string requester) =>
        ZdoOwnership.Release(view, requester);

    internal static void ReleaseTarget(string handle, string requester) =>
        ZdoOwnership.ReleaseTarget(handle, requester);

    internal static void BeginVanillaRelease() => ZdoOwnership.BeginVanillaRelease();

    internal static void EndVanillaRelease() => ZdoOwnership.EndVanillaRelease();

    internal static bool AllowVanillaOwnerChange(ZDO zdo, long owner) =>
        ZdoOwnership.AllowVanillaOwnerChange(zdo, owner);

    internal static bool CanRebalanceTo(ZDO zdo, long peer) =>
        ZdoOwnership.CanRebalanceTo(zdo, peer);
}
