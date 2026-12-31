using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.XR;
using UnityEngine.XR.Management;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features;
using UnityEngine.XR.OpenXR.Features.Interactions;

namespace HotdVrPlus
{
    /// <summary>Starts the headset through Unity's OpenXR plugin. The game was made without VR, so its settings are created here.</summary>
    public static class Headset
    {
        private static XRManagerSettings manager;

        /// <summary>False when there is no headset or no VR software; the game then stays a normal flat game.</summary>
        public static bool Start()
        {
            try
            {
                var settings = OpenXRSettings.Instance;
                // Each eye is drawn on its own: the game's shaders cannot draw both at once.
                settings.renderMode = OpenXRSettings.RenderMode.MultiPass;
                settings.depthSubmissionMode = OpenXRSettings.DepthSubmissionMode.None;
                if (settings.GetFeatures().Length == 0)
                    Traverse.Create(settings).Field("features").SetValue(new[]
                    {
                        Controller<ValveIndexControllerProfile>(), Controller<HTCViveControllerProfile>(), Controller<OculusTouchControllerProfile>(),
                        Controller<MicrosoftMotionControllerProfile>(), Controller<KHRSimpleControllerProfile>(),
                    });

                var general = ScriptableObject.CreateInstance<XRGeneralSettings>();
                manager = ScriptableObject.CreateInstance<XRManagerSettings>();
                general.Manager = manager;
                UnityEngine.Object.DontDestroyOnLoad(general);
                UnityEngine.Object.DontDestroyOnLoad(manager);
                // Not TryAddLoader: that only takes loaders the game was built with.
#pragma warning disable CS0618
                manager.loaders.Add(ScriptableObject.CreateInstance<OpenXRLoader>());
#pragma warning restore CS0618
                // Unity's usage statistics. They fail in a game that was not built for VR, and would take the start down with them.
                new Harmony(Plugin.Id).Patch(AccessTools.Method(AccessTools.TypeByName("UnityEngine.XR.OpenXR.OpenXRAnalytics"), "SendInitializeEvent"),
                    new HarmonyMethod(typeof(Headset), nameof(Skip)));
                manager.InitializeLoaderSync();
                if (manager.activeLoader == null) { Plugin.Log.LogWarning("No headset found, so the game stays on the monitor. Start SteamVR first, then the game."); return false; }
                manager.StartSubsystems();
                SeatedOrigin();
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("The headset could not be started: " + e);
                return false;
            }
        }

        private static bool Skip() => false;

        private static OpenXRFeature Controller<T>() where T : OpenXRFeature
        {
            var profile = ScriptableObject.CreateInstance<T>();
            profile.enabled = true;
            return profile;
        }

        private static void SeatedOrigin()
        {
            var inputs = new List<XRInputSubsystem>();
            SubsystemManager.GetInstances(inputs);
            foreach (var input in inputs) if (input.running) input.TrySetTrackingOriginMode(TrackingOriginModeFlags.Device);
        }

        public static void Stop()
        {
            if (manager == null || manager.activeLoader == null) return;
            manager.StopSubsystems();
            manager.DeinitializeLoader();
        }
    }
}
