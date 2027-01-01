using System;
using System.Reflection;
using HarmonyLib;
using MegaPixel.ParticlePlayer;
using UnityEngine;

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

        // Replaces the gamepad while playing, so every button can be chosen freely. Menus, cutscenes and the
        // continue screen keep the game's own handling, and so does playing without VR controllers.
        [HarmonyPatch(typeof(HD_InputManager), "handleSendingInput"), HarmonyPrefix]
        private static bool PlayerInputPrefix(HD_InputManager __instance, HD_Player _player, PlayerType _playerType)
        {
            // The game ignores this screen until it has seen a real gamepad, so answer it here.
            if (_playerType == PlayerType.Player1 && VrPad.Active && _player.CanBeRevived() && FramesToSkip() <= 0 && !HD_Cutscene.IsCutsceneActive && HD_ReadyCheckPanel.PlayersReady)
            {
                if (HD_InputManager.GetButtonDown(_playerType, 88)) _player.BuyContinuationToken();
                if (HD_InputManager.GetButtonDown(_playerType, 87)) { _player.RevivePlayer(); HD_InputManager.BlockAutoFire(_playerType); }
                return false;
            }
            if (_playerType != PlayerType.Player1 || WeaponRig.Instance == null || !WeaponRig.InPlay || FramesToSkip() > 0
                || !HandInput.Present()) return true;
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
            try { BrightMenu.Apply(options); }
            catch (Exception e) { Plugin.Log.LogError("Could not brighten the options: " + e); }
        }

        [HarmonyPatch(typeof(MP_TabButtonsHighlighter), "setHighlightedButton"), HarmonyPrefix]
        private static bool HighlightPrefix(MP_TabButtonsHighlighter __instance, int _buttonID)
        {
            if (!__instance.TryGetComponent<TabStrip>(out var strip)) return true;
            strip.Show(_buttonID);
            Traverse.Create(__instance).Method("displayTopLabel", _buttonID).GetValue();
            return false;
        }

        [HarmonyPatch(typeof(HD_Weapon), "Fire"), HarmonyPrefix]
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
            MuzzleDistance(__instance) = 0.25f;
            firing = true;
            return true;
        }

        [HarmonyPatch(typeof(HD_Weapon), "Fire"), HarmonyPostfix]
        private static void FirePostfix(HD_Weapon __instance, bool __result)
        {
            firing = false;
            if (!IsMine(__instance)) return;
            if (__result) WeaponRig.Instance.OnFired(__instance);
            else if (__instance.Ammo <= 0) WeaponRig.Instance.OnDryFire();
        }

        // Our guns have their own flash, on the muzzle itself.
        private static bool firing;

        [HarmonyPatch(typeof(MP_ParticlePlayer), "Play", typeof(ParticleType), typeof(Transform), typeof(Vector3)), HarmonyPrefix]
        private static bool GameFlashPrefix(ParticleType _type) =>
            !firing || _type != ParticleType.ShotMuzzle || Plugin.MuzzleFlash.Value && !WeaponRig.Instance.Effects.Replaces(WeaponRig.Instance.Shown);

        [HarmonyPatch(typeof(HD_FlashlightController), "getRayToCrosshair"), HarmonyPrefix]
        private static bool FlashlightPrefix(ref Ray __result)
        {
            if (WeaponRig.Instance == null) return true;
            __result = WeaponRig.Instance.AimRay;
            return false;
        }

        // The flat game's crosshair does not follow the gun. The game has its own switch for it, which it sets in these two places.
        [HarmonyPatch(typeof(HD_Crosshair), "Awake"), HarmonyPostfix]
        private static void CrosshairPostfix(HD_Crosshair __instance, Canvas ___crosshairCanvas) { crosshairs.RemoveAll(c => c == null); crosshairs.Add(__instance); HideCrosshair(__instance, ___crosshairCanvas); }

        [HarmonyPatch(typeof(HD_Crosshair), "onSettingsChanged"), HarmonyPostfix]
        private static void CrosshairSettingsPostfix(HD_Crosshair __instance, Canvas ___crosshairCanvas) => HideCrosshair(__instance, ___crosshairCanvas);

        private static readonly System.Collections.Generic.List<HD_Crosshair> crosshairs = new System.Collections.Generic.List<HD_Crosshair>();
        private static readonly AccessTools.FieldRef<HD_Crosshair, Canvas> CrosshairCanvas = AccessTools.FieldRefAccess<HD_Crosshair, Canvas>("crosshairCanvas");

        private static void HideCrosshair(HD_Crosshair crosshair, Canvas canvas)
        {
            if (WeaponRig.Instance != null && canvas != null) canvas.enabled = Plugin.Laser.Value == LaserMode.Normal && crosshair.OwnedByPlayer == PlayerType.Player1;
        }

        /// <summary>Shows the game's crosshair where the gun points, or hides it.</summary>
        public static void MoveCrosshair(bool show, Vector3 target)
        {
            foreach (var c in crosshairs)
            {
                if (c == null) continue;
                var canvas = CrosshairCanvas(c);
                bool on = show && c.OwnedByPlayer == PlayerType.Player1;
                Vector3 eye = VrRig.Instance.Head.transform.position;
                Vector2 pixel = default;
                on = on && VrPanel.Instance.Hit(new Ray(eye, target - eye), out pixel, out _);
                if (canvas.enabled != on) canvas.enabled = on;
                if (on) c.transform.position = VrPanel.Instance.Camera.ScreenToWorldPoint(new Vector3(pixel.x, pixel.y, canvas.rootCanvas.planeDistance));
            }
        }

        // Steady camera: the game's own shaking makes you ill in a headset.
        private static bool Moves => VrRig.Instance == null || !Plugin.SteadyCamera.Value;
        [HarmonyPatch(typeof(HD_CameraShake), "startShake"), HarmonyPrefix]
        private static bool ShakePrefix() => Moves;
        [HarmonyPatch(typeof(HD_CameraWeaponRecoil), "apply"), HarmonyPrefix]
        private static bool GunKickPrefix() => Moves;
        [HarmonyPatch(typeof(HD_HitRecoilController), "applyRecoil"), HarmonyPrefix]
        private static bool HitKickPrefix() => Moves;

        // The stick would otherwise drag an invisible crosshair around, which can turn shots into reloads.
        [HarmonyPatch(typeof(HD_Player), "HandleAiming"), HarmonyPrefix]
        private static bool HandleAimingPrefix(HD_Player __instance) =>
            WeaponRig.Instance == null || !HandInput.Present() || __instance.ThisPlayer != PlayerType.Player1;
    }
}
