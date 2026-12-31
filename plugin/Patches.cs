using System;
using System.Reflection;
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

        private static readonly AccessTools.FieldRef<int> FramesToSkip =
            AccessTools.StaticFieldRefAccess<int>(AccessTools.Field(typeof(HD_InputManager), "firstPlayerFrameCountToSkip"));
        private static readonly MethodInfo AutoReload = AccessTools.Method(typeof(HD_InputManager), "handlePlayerAutoReload");

        // Replaces the emulated gamepad while playing, so every button can be chosen freely. Menus, cutscenes and the
        // continue screen keep the game's own handling, and so does playing without VR controllers.
        [HarmonyPatch(typeof(HD_InputManager), "handleSendingInput"), HarmonyPrefix]
        private static bool PlayerInputPrefix(HD_InputManager __instance, HD_Player _player, PlayerType _playerType)
        {
            if (_playerType != PlayerType.Player1 || WeaponRig.Instance == null || !WeaponRig.InPlay || FramesToSkip() > 0
                || _player.CanBeRevived() || !HandInput.Present()) return true;
            WeaponRig.Instance.HandleButtons(_player, () => (bool)AutoReload.Invoke(__instance, new object[] { _player, _playerType }));
            return false;
        }

        // Realistic reload: the clip decides when there is ammo, not the game's reload button or automatic reload.
        // Silent reloads are the game refilling the guns, after a cutscene or when you continue. It also does so
        // whenever you are hit, which would undo a reload halfway, so not that one.
        private static bool beingHit;

        [HarmonyPatch(typeof(HD_PlayerHealth), "TakeDamage", typeof(HD_Attack), typeof(int), typeof(bool)), HarmonyPrefix]
        private static void HitPrefix() => beingHit = true;

        [HarmonyPatch(typeof(HD_PlayerHealth), "TakeDamage", typeof(HD_Attack), typeof(int), typeof(bool)), HarmonyFinalizer]
        private static void HitFinalizer() => beingHit = false;

        [HarmonyPatch(typeof(HD_Weapon), "Reload"), HarmonyPrefix]
        private static bool ReloadPrefix(HD_Weapon __instance, bool _instant, bool _withSound, ref bool __result)
        {
            if (!IsMine(__instance) || !WeaponRig.Instance.Clips.Handles(__instance)) return true;
            if (!beingHit && (_instant || !_withSound)) { WeaponRig.Instance.Clips.Reset(__instance.WeaponType); return true; }
            return __result = false;
        }

        [HarmonyPatch(typeof(MP_Menu), "Awake"), HarmonyPostfix]
        private static void MenuPostfix(MP_Menu __instance)
        {
            if (!(__instance is HD_OptionsMenu options)) return;
            try { VrMenu.AddTo(options); }
            catch (Exception e) { Plugin.Log.LogError("Could not add the VR tab to the options: " + e); }
        }

        [HarmonyPatch(typeof(MP_TabButtonsHighlighter), "setHighlightedButton"), HarmonyPrefix]
        private static bool HighlightPrefix(MP_TabButtonsHighlighter __instance, int _buttonID)
        {
            if (!__instance.TryGetComponent<TabStrip>(out var strip)) return true;
            strip.Show(_buttonID);
            Traverse.Create(__instance).Method("displayTopLabel", _buttonID).GetValue();
            return false;
        }

        // Runs after the VR mod's own prefix, which aims from the wrist.
        [HarmonyPatch(typeof(HD_Weapon), "Fire"), HarmonyPrefix, HarmonyPriority(Priority.Last)]
        private static bool FirePrefix(HD_Weapon __instance, ref Ray _aim, ref bool __result)
        {
            if (!IsMine(__instance)) return true;
            if (WeaponRig.Instance.Clips.Blocks(__instance))
            {
                WeaponSound.Dry(__instance);
                WeaponRig.Instance.OnDryFire();
                return __result = false;
            }
            _aim = WeaponRig.Instance.ShotRay(__instance);
            MuzzleDistance(__instance) = Plugin.MuzzleFlashDistance.Value;
            return true;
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
            WeaponRig.Instance == null || !HandInput.Present() || __instance.ThisPlayer != PlayerType.Player1;

        [HarmonyPatch(typeof(GamePatches), "SpawnGuns"), HarmonyPostfix]
        private static void SpawnGunsPostfix() => WeaponRig.Instance?.HideReplacedModels();
    }
}
