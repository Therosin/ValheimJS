using System;
using HarmonyLib;

namespace ValheimJS.World;

/// <summary>
/// Keeps simulated NPCs server-owned while nearby world objects follow vanilla ownership: after
/// the release pass, interactive ZDOs near a player belong to that player so their interaction
/// RPCs execute where a local player exists.
/// </summary>
[ValheimJS.Scripting.Shared]
[HarmonyPatch(typeof(ZDOMan), "ReleaseZDOS")]
internal static class WorldOwnership
{
    [HarmonyPrefix]
    private static void Prefix() => ZdoOwnership.BeginVanillaRelease();

    [HarmonyPostfix]
    private static void Postfix()
    {
        ZdoOwnership.EndVanillaRelease();
        WorldManager.Instance?.RebalanceOwnership();
    }

    [HarmonyFinalizer]
    private static Exception? Finalizer(Exception? __exception)
    {
        ZdoOwnership.EndVanillaRelease();
        return __exception;
    }
}

/// <summary>Filter only automatic release, and only while a ZDO handover is fenced.</summary>
[ValheimJS.Scripting.Shared]
[HarmonyPatch(typeof(ZDO), "SetOwner")]
internal static class WorldOwnershipFence
{
    [HarmonyPrefix]
    private static bool Prefix(ZDO __instance, long uid) => ZdoOwnership.AllowVanillaOwnerChange(__instance, uid);
}
