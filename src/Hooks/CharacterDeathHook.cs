using HarmonyLib;
using ValheimJS.Core;

namespace ValheimJS.Hooks;

/// <summary>
/// Vanilla creature deaths, observed on the simulating process (the world authority for mobs).
/// Players are skipped: their deaths already surface as <c>onPlayerDied</c> / <c>onPlayerRespawned</c>
/// with a stable peer id, which the poll tracks across respawn.
/// </summary>
[ValheimJS.Scripting.Shared]
[HarmonyPatch(typeof(Character), nameof(Character.OnDeath))]
internal static class CharacterDeathHook
{
    private static void Postfix(Character __instance)
    {
        if (__instance == null || __instance.IsPlayer())
        {
            return;
        }

        var position = __instance.transform.position;
        ValheimBridge.RaiseCharacterDied(
            __instance.GetZDOID().ToString(),
            __instance.m_name,
            __instance.gameObject.name.Replace("(Clone)", string.Empty),
            isPlayer: false,
            isBoss: __instance.IsBoss(),
            position.x, position.y, position.z);
    }
}
