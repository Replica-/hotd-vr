using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering.HighDefinition;
using UnityEngine.XR;
using UnityVR_Bepinex.cam;

namespace HotdVrPlus
{
    /// <summary>How much of the game's lighting and effects the headset picture gets.</summary>
    public enum VrDetail { Full, Fast, Fastest }

    /// <summary>
    /// Lets the game keep up with a fast headset. The processor is what limits it, so this mostly removes work nobody sees.
    /// </summary>
    public static class Performance
    {
        // Costly, and either hard to see or unpleasant in a headset.
        private static readonly FrameSettingsField[] Extras =
        {
            FrameSettingsField.SSR, FrameSettingsField.TransparentSSR, FrameSettingsField.SSAO, FrameSettingsField.ContactShadows,
            FrameSettingsField.MotionVectors, FrameSettingsField.ObjectMotionVectors, FrameSettingsField.MotionBlur, FrameSettingsField.DepthOfField,
            FrameSettingsField.ChromaticAberration, FrameSettingsField.LensDistortion, FrameSettingsField.FilmGrain, FrameSettingsField.PaniniProjection,
        };
        // These change the look.
        private static readonly FrameSettingsField[] Looks =
        {
            FrameSettingsField.ShadowMaps, FrameSettingsField.Volumetrics, FrameSettingsField.SubsurfaceScattering, FrameSettingsField.Transmission,
        };
        // Scene lighting that means nothing to a camera that only draws menus or bullet icons.
        private static readonly FrameSettingsField[] Scene =
        {
            FrameSettingsField.ShadowMaps, FrameSettingsField.Volumetrics, FrameSettingsField.Decals, FrameSettingsField.SubsurfaceScattering,
            FrameSettingsField.Transmission, FrameSettingsField.PlanarProbe,
        };

        private static Camera done;
        private static VrDetail doneDetail;
        private static float next;

        /// <summary>Called every frame; cameras come and go with the level, and menus reset the limits.</summary>
        public static void Update()
        {
            if (!HandInput.Headset()) return;
            // The headset sets the pace. Waiting for the monitor as well would hold a 120 Hz headset to 60.
            if (QualitySettings.vSyncCount != 0) QualitySettings.vSyncCount = 0;
            if (Application.targetFrameRate != -1) Application.targetFrameRate = -1;
            TakeTurns(Plugin.Detail.Value != VrDetail.Full);
            var cam = VRHandler.vrCamera;
            if (Time.unscaledTime < next && doneDetail == Plugin.Detail.Value && done == cam) return;
            next = Time.unscaledTime + 1;

            if (!Mathf.Approximately(XRSettings.eyeTextureResolutionScale, Plugin.Sharpness.Value))
                XRSettings.eyeTextureResolutionScale = Plugin.Sharpness.Value;
            if (cam == null) return;
            Apply(cam, Plugin.Detail.Value);
            done = cam;
            doneDetail = Plugin.Detail.Value;
            foreach (var other in Camera.allCameras) if (other != cam) Lighten(other);
        }

        private static HDAdditionalCameraData menu, ammo;

        /// <summary>The menu and the bullet icons each redraw every other frame, keeping their last picture in between.</summary>
        public static void TakeTurns(bool on)
        {
            bool odd = (Time.frameCount & 1) == 1;
            if (menu != null) menu.fullscreenPassthrough = on && odd;
            if (ammo != null) ammo.fullscreenPassthrough = on && !odd;
        }

        /// <summary>The game's other cameras, which keep drawing in VR.</summary>
        public static void Lighten(Camera cam)
        {
            var player = HD_PlayerCamera.GetCamera();
            // Its picture is replaced by the headset's; the VR mod only leaves it a hidden corner of the window.
            if (cam == player) { bool hidden = cam.pixelWidth <= 16; if (hidden || cam.TryGetComponent<HDAdditionalCameraData>(out _)) Data(cam).fullscreenPassthrough = hidden; }
            else if (cam.name == "UICamRoot" || cam.name == "cam_Ammo")
            {
                TurnOff(cam, Extras);
                TurnOff(cam, Scene);
                if (cam.name == "UICamRoot") menu = Data(cam); else ammo = Data(cam);
            }
        }

        public static void Apply(Camera cam, VrDetail detail)
        {
            if (detail == VrDetail.Full && !cam.TryGetComponent<HDAdditionalCameraData>(out _)) return;
            var data = Data(cam);
            data.customRenderingSettings = false;
            data.renderingPathCustomFrameSettingsOverrideMask.mask = default;
            if (detail != VrDetail.Full) TurnOff(cam, Extras);
            if (detail == VrDetail.Fastest) TurnOff(cam, Looks);
        }

        public static void TurnOff(Camera cam, FrameSettingsField[] effects)
        {
            var data = Data(cam);
            data.customRenderingSettings = true;
            foreach (var f in effects)
            {
                data.renderingPathCustomFrameSettingsOverrideMask.mask[(uint)f] = true;
                data.renderingPathCustomFrameSettings.SetEnabled(f, false);
            }
        }

        /// <summary>The camera's HDRP settings. A camera without them is drawn by its plain settings, so carry those over.</summary>
        private static HDAdditionalCameraData Data(Camera cam)
        {
            if (cam.TryGetComponent<HDAdditionalCameraData>(out var data)) return data;
            data = cam.gameObject.AddComponent<HDAdditionalCameraData>();
            data.clearColorMode = cam.clearFlags == CameraClearFlags.Skybox ? HDAdditionalCameraData.ClearColorMode.Sky
                : cam.clearFlags == CameraClearFlags.SolidColor ? HDAdditionalCameraData.ClearColorMode.Color
                : HDAdditionalCameraData.ClearColorMode.None;
            data.clearDepth = cam.clearFlags != CameraClearFlags.Nothing;
            data.backgroundColorHDR = cam.backgroundColor;
            return data;
        }

        // The VR mod looks through every object in the scene for this, every frame. Once a second is plenty.
        private static float nextLook;
        private static Camera found;

        [HarmonyPatch(typeof(VRCamFix), "CheckCinemachineBrainCam"), HarmonyPrefix]
        private static bool LookPrefix(ref Camera __result)
        {
            if (Time.unscaledTime >= nextLook || found == null && Time.unscaledTime >= nextLook - 0.8f) { nextLook = Time.unscaledTime + 1; return true; }
            __result = found;
            return false;
        }

        [HarmonyPatch(typeof(VRCamFix), "CheckCinemachineBrainCam"), HarmonyPostfix]
        private static void LookPostfix(Camera __result) => found = __result;
    }
}
