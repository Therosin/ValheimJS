using HarmonyLib;
using UnityEngine;
using ValheimJS.Core;

namespace ValheimJS.Hooks;

/// <summary>
/// Vanilla creature deaths, published through the event relay with the character's ZDOID as the
/// stable occurrence key. The ZDOID is captured in a prefix: by postfix time the death may have
/// swapped the body to a ragdoll and torn down the ZNetView, leaving <c>GetZDOID()</c> as None.
/// Players are skipped: their deaths surface as <c>onPlayerDied</c> / <c>onPlayerRespawned</c>
/// with a stable peer id, which the poll tracks across respawn.
/// </summary>
[ValheimJS.Scripting.Shared]
[HarmonyPatch(typeof(Character), nameof(Character.OnDeath))]
internal static class CharacterDeathHook
{
    private static ZDOID _zdoId;
    private static Vector3 _position;
    private static string _prefab = "";
    private static bool _isBoss;

    private static void Prefix(Character __instance)
    {
        // Captured before any death teardown; the death is published in the postfix.
        _zdoId = __instance.GetZDOID();
        _position = __instance.transform.position;
        _prefab = __instance.gameObject.name.Replace("(Clone)", string.Empty);
        _isBoss = __instance.IsBoss();
    }

    private static void Postfix(Character __instance)
    {
        if (__instance == null || __instance.IsPlayer())
        {
            return;
        }

        ValheimBridge.RaiseCharacterDied(
            _zdoId.ToString(),
            __instance.m_name,
            _prefab,
            isPlayer: false,
            isBoss: _isBoss,
            _position.x, _position.y, _position.z);
    }
}
