using HarmonyLib;
using UnityEngine;
using UnityVRPlugin.patches;

namespace HotdVrPlus
{
    public static class Patches
    {
        private static readonly AccessTools.FieldRef<HD_Weapon, float> MuzzleDistance =
            AccessTools.FieldRefAccess<HD_Weapon, float>("muzzleDistance");

        private static bool IsMine(HD_Weapon w) =>
            WeaponRig.Instance != null && w.Owner != null && w.Owner.ThisPlayer == PlayerType.Player1;

        // Runs after the VR mod's own prefix, which aims from the wrist.
        [HarmonyPatch(typeof(HD_Weapon), "Fire"), HarmonyPrefix, HarmonyPriority(Priority.Last)]
        private static void FirePrefix(HD_Weapon __instance, ref Ray _aim)
        {
            if (!IsMine(__instance)) return;
            _aim = WeaponRig.Instance.ShotRay(__instance);
            MuzzleDistance(__instance) = Plugin.MuzzleFlashDistance.Value;
        }

        // Runs after the VR mod's postfix, so our vibration replaces its one-size-fits-all pulse.
        [HarmonyPatch(typeof(HD_Weapon), "Fire"), HarmonyPostfix, HarmonyPriority(Priority.Last)]
        private static void FirePostfix(HD_Weapon __instance, bool __result)
        {
            if (!IsMine(__instance)) return;
            if (__result) WeaponRig.Instance.OnFired(__instance);
            else if (__instance.Ammo <= 0) WeaponRig.Instance.OnDryFire();
        }

        [HarmonyPatch(typeof(HD_FlashlightController), "getRayToCrosshair"), HarmonyPostfix, HarmonyPriority(Priority.Last)]
        private static void FlashlightPostfix(ref Ray __result)
        {
            if (WeaponRig.Instance != null) __result = WeaponRig.Instance.AimRay;
        }

        // The stick would otherwise drag an invisible crosshair around, which can turn shots into reloads.
        [HarmonyPatch(typeof(HD_Player), "HandleAiming"), HarmonyPrefix]
        private static bool HandleAimingPrefix(HD_Player __instance) =>
            WeaponRig.Instance == null || !Plugin.StickSwitch.Value || __instance.ThisPlayer != PlayerType.Player1;

        [HarmonyPatch(typeof(GamePatches), "SpawnGuns"), HarmonyPostfix]
        private static void SpawnGunsPostfix() => WeaponRig.Instance?.HideReplacedModels();
    }
}
