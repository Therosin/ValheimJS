using HarmonyLib;
using ValheimJS.Core;

namespace ValheimJS.Hooks;

/// <summary>
/// Vanilla creature bodies becoming active, observed on the simulating process (the world
/// authority for mobs; clients also see bodies instantiate in their area). Fires on
/// reactivation after body unload too — this is "body is here", not "first spawn in the world".
/// Players are skipped: their presence is tracked as <c>onPlayerSpawned</c> with a stable peer id.
/// </summary>
[ValheimJS.Scripting.Shared]
[HarmonyPatch(typeof(Character), "Awake")]
internal static class CharacterSpawnHook
{
    private static void Postfix(Character __instance)
    {
        if (__instance == null || __instance.IsPlayer())
        {
            return;
        }

        var position = __instance.transform.position;
        ValheimBridge.RaiseCharacterSpawned(
            __instance.m_name,
            __instance.gameObject.name.Replace("(Clone)", string.Empty),
            __instance.IsBoss(),
            position.x, position.y, position.z);
    }
}
