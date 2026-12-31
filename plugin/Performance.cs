using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering.HighDefinition;
using UnityEngine.XR;

namespace HotdVrPlus
{
    /// <summary>How much of the game's lighting and effects the headset picture gets.</summary>
    public enum VrDetail { Full, Fast, Fastest }

    /// <summary>
    /// What the headset camera draws, and leaving out work that nobody sees so the game keeps up with a fast headset.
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
        // Smearing and glare that never suit a headset, at any detail.
        private static readonly FrameSettingsField[] Never = { FrameSettingsField.Bloom, FrameSettingsField.MotionBlur };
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

        // The menus' colours are final; the scene's colour grading is not for them.
        private static readonly FrameSettingsField[] Grading = { FrameSettingsField.Postprocess, FrameSettingsField.CustomPass };

        /// <summary>The tests turn all of this off to compare.</summary>
        public static bool Enabled = true;
        private static Camera done;
        private static VrDetail doneDetail;
        private static float next;
        private static int cameras;

        /// <summary>Called every frame; cameras come and go with the level, and menus reset the limits.</summary>
        public static void Update()
        {
            if (!Enabled || VrRig.Instance == null || !HandInput.Headset()) return;
            // The headset sets the pace. Waiting for the monitor as well would hold a 120 Hz headset to 60.
            if (QualitySettings.vSyncCount != 0) QualitySettings.vSyncCount = 0;
            if (Application.targetFrameRate != -1) Application.targetFrameRate = -1;
            TakeTurns(Plugin.Detail.Value != VrDetail.Full);
            var cam = VrRig.Instance.Head;
            CopyView(cam, VrRig.Instance.Game);
            if (Time.unscaledTime < next && doneDetail == Plugin.Detail.Value && done == cam && cameras == Camera.allCamerasCount) return;
            next = Time.unscaledTime + 1;

            if (!Mathf.Approximately(XRSettings.eyeTextureResolutionScale, Plugin.Sharpness.Value))
                XRSettings.eyeTextureResolutionScale = Plugin.Sharpness.Value;
            if (cam == null) return;
            Apply(cam, Plugin.Detail.Value);
            done = cam;
            doneDetail = Plugin.Detail.Value;
            cameras = Camera.allCamerasCount;
            foreach (var other in Camera.allCameras) if (other != cam) { Hide(other, cam.isActiveAndEnabled); Lighten(other); }
        }

        private static HDAdditionalCameraData menu, ammo;

        /// <summary>The menu and the bullet icons each redraw every other frame, keeping their last picture in between.</summary>
        public static void TakeTurns(bool on)
        {
            bool odd = (Time.frameCount & 1) == 1;
            if (menu != null) menu.fullscreenPassthrough = on && odd;
            if (ammo != null) ammo.fullscreenPassthrough = on && !odd;
        }

        /// <summary>Sees what the game's own camera sees, which changes between levels, cutscenes and menus.</summary>
        private static void CopyView(Camera cam, Camera game)
        {
            if (game == null) return;
            // Guns are on the first layer. Everything else the game hides, such as the player's stand-in body, stays hidden.
            cam.cullingMask = game.cullingMask | 1 | (VrPanel.Instance != null ? VrPanel.Instance.WorldLayers : 0);
            cam.farClipPlane = Mathf.Max(game.farClipPlane, 100);
            if (!game.TryGetComponent<HDAdditionalCameraData>(out var from)) return;
            var to = Data(cam);
            to.clearColorMode = from.clearColorMode;
            to.backgroundColorHDR = from.backgroundColorHDR;
            to.volumeLayerMask = VrOverlay.Join(from.volumeLayerMask);
            to.volumeAnchorOverride = from.volumeAnchorOverride != null ? from.volumeAnchorOverride : game.transform;
            to.probeLayerMask = from.probeLayerMask;
        }

        /// <summary>
        /// HDRP draws every camera without a target texture into both eyes, whatever its size or stereo setting. The headset
        /// camera then draws over all of it, so without this the whole scene is drawn twice.
        /// </summary>
        public static void Hide(Camera cam, bool hide)
        {
            if (cam.targetTexture != null) return;
            if (hide || cam.TryGetComponent<HDAdditionalCameraData>(out _)) Data(cam).fullscreenPassthrough = hide;
        }

        /// <summary>The game's other cameras, which keep drawing in VR.</summary>
        public static void Lighten(Camera cam)
        {
            if (cam.name == "VrMenuCamera" || cam.name == "cam_Ammo")
            {
                TurnOff(cam, Extras);
                TurnOff(cam, Scene);
                if (cam.name == "VrMenuCamera") { menu = Data(cam); TurnOff(cam, Grading); } else ammo = Data(cam);
            }
        }

        public static void Apply(Camera cam, VrDetail detail)
        {
            var data = Data(cam);
            data.customRenderingSettings = false;
            data.renderingPathCustomFrameSettingsOverrideMask.mask = default;
            TurnOff(cam, Never);
            if (detail != VrDetail.Full) TurnOff(cam, Extras);
            if (detail == VrDetail.Fastest) TurnOff(cam, Looks);
            if (VrOverlay.Works) Turn(cam, FrameSettingsField.CustomPass, true);
        }

        public static void TurnOff(Camera cam, FrameSettingsField[] effects)
        {
            foreach (var f in effects) Turn(cam, f, false);
        }

        private static void Turn(Camera cam, FrameSettingsField effect, bool on)
        {
            var data = Data(cam);
            data.customRenderingSettings = true;
            data.renderingPathCustomFrameSettingsOverrideMask.mask[(uint)effect] = true;
            data.renderingPathCustomFrameSettings.SetEnabled(effect, on);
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
    }
}
