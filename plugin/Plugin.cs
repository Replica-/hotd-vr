using System.Collections;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace HotdVrPlus
{
    public enum LaserMode { Off, Dot, Beam, Normal }

    /// <summary>Plays THE HOUSE OF THE DEAD: Remake in VR.</summary>
    [BepInPlugin(Id, "House of the Dead VR Plus", "0.4.0")]
    [BepInIncompatibility("TheHouseOfTheDead_VR")]   // two VR mods would both start the headset
    public class Plugin : BaseUnityPlugin
    {
        public const string Id = "HotdVrPlus";

        public static ManualLogSource Log;
        public static string ModelDir;

        public static ConfigEntry<bool> LeftHanded, EitherHand, TwoHanded, SightAim, HapticsOn, MuzzleFlash, SteadyCamera;
        public static readonly System.Collections.Generic.Dictionary<WeaponType, ConfigEntry<string>> Version =
            new System.Collections.Generic.Dictionary<WeaponType, ConfigEntry<string>>();
        public static ConfigEntry<float> GripAngle, Smoothing, OffScreenAngle, WaistDrop, RecoilAmount;
        public static ConfigEntry<LaserMode> Laser;
        public static ConfigEntry<ReloadMode> Reloading;
        public static ConfigEntry<VrDetail> Detail;
        public static ConfigEntry<float> Sharpness, DisplayDistance;
        public static ConfigEntry<int> DisplayLines;

        private void Awake()
        {
            Log = Logger;
            ModelDir = Path.Combine(Path.GetDirectoryName(Info.Location), "weapons");

            LeftHanded = Config.Bind("Aiming", "LeftHanded", false, "Hold the gun in your left hand.");
            EitherHand = Config.Bind("Aiming", "EitherHand", false, "The gun changes to the hand that pulls the trigger, unless that hand is taking hold of something.");
            foreach (var pair in WeaponRig.Versions)
                Version[pair.Key] = Config.Bind("Models", pair.Key + "Model", pair.Value[0], new ConfigDescription(
                    "Which version of this gun to use.", new AcceptableValueList<string>(pair.Value)));
            GripAngle = Config.Bind("Aiming", "GripAngle", 0f, new ConfigDescription(
                "Tilts the gun up (+) or down (-) in your hand, in degrees. Adjust if it does not point where you do.",
                new AcceptableValueRange<float>(-60f, 60f)));
            Smoothing = Config.Bind("Aiming", "Smoothing", 0.4f, new ConfigDescription(
                "Steadies small hand shake. 0 is raw tracking, 1 is heaviest. Fast movements are never slowed.",
                new AcceptableValueRange<float>(0f, 1f)));
            TwoHanded = Config.Bind("Aiming", "TwoHanded", true, "Grab the foregrip with the other hand to steady the gun with both hands.");
            SightAim = Config.Bind("Aiming", "AimDownSights", true,
                "Raise the gun to your eye and shots land exactly where the sights point. The laser hides and the gun is steadier.");
            Laser = Config.Bind("Aiming", "Laser", LaserMode.Dot, "Off, Dot (a red dot where the shot will land), Beam, or Normal (the game's own crosshair, moved to where the gun points).");
            Reloading = Config.Bind("Reload", "Style", ReloadMode.Arcade,
                "Arcade: point the gun off screen and press the reload button. "
                + "Realistic: eject the clip, take a new one from your waist, push it in, and cock the gun if it ran dry. Guns without a clip always use Arcade.");
            OffScreenAngle = Config.Bind("Reload", "OffScreenAngle", 40f, new ConfigDescription(
                "Arcade: how far away from where you look the gun must point, in degrees.", new AcceptableValueRange<float>(20f, 90f)));
            WaistDrop = Config.Bind("Reload", "WaistDrop", 0.6f, new ConfigDescription(
                "Realistic: how far below your head the clips are, in metres. Lower it when playing seated.", new AcceptableValueRange<float>(0.3f, 1f)));
            Bindings.Bind(Config);
            Detail = Config.Bind("Speed", "Detail", VrDetail.Fastest,
                "Effects in the headset. Fast leaves out the ones that are hard to see. Fastest also leaves out shadows and light in the fog, which changes the look.");
            Sharpness = Config.Bind("Speed", "Sharpness", 1f, new ConfigDescription(
                "Size of the headset picture, on top of the SteamVR setting. Lower is faster.", new AcceptableValueRange<float>(0.5f, 1.5f)));
            DisplayDistance = Config.Bind("Display", "Distance", 1f, new ConfigDescription(
                "How far away score, ammo and subtitles float while playing, in metres. They keep the same size to the eye.", new AcceptableValueRange<float>(1f, 12f)));
            DisplayLines = Config.Bind("Display", "Lines", 0, new ConfigDescription(
                "Sharpness of menus and display: 1080 or 1440 lines, or 0 for the resolution chosen in the game.", new AcceptableValueList<int>(0, 1080, 1440)));
            SteadyCamera = Config.Bind("Feel", "SteadyCamera", true, "Takes out the shaking when you are hit, the kick of the game's camera and the bounce of every step, and softens sudden turns.");
            MuzzleFlash = Config.Bind("Feel", "MuzzleFlash", true, "Flash at the muzzle with every shot.");
            HapticsOn = Config.Bind("Feel", "WeaponHaptics", true, "Different vibration for each weapon.");
            RecoilAmount = Config.Bind("Feel", "Recoil", 1f, new ConfigDescription(
                "Visible kick of the gun. It never moves your aim.", new AcceptableValueRange<float>(0f, 2f)));

            new Harmony(Id).PatchAll(typeof(Patches));
            new Harmony(Id).PatchAll(typeof(Performance));
            new Harmony(Id).PatchAll(typeof(VrPanel.Patches));
            new Harmony(Id).PatchAll(typeof(VrPad.Patches));
            new Harmony(Id).PatchAll(typeof(VrPointer.Patches));
            new Harmony(Id).PatchAll(typeof(SteadyMenu));
            new Harmony(Id).PatchAll(typeof(SkipButton));
            StartCoroutine(Begin());
        }

        /// <summary>Starts the headset. The tests play without one.</summary>
        public static System.Func<bool> StartHeadset = Headset.Start;

        private IEnumerator Begin()
        {
            // The game and its graphics have to be running first.
            yield return null;
            yield return new WaitForSecondsRealtime(2);
            if (!StartHeadset()) yield break;
            Application.runInBackground = true;   // the window is often not the active one in VR
            VrPanel.UseLines();
            VrRig.Create();
            VrPanel.Create(VrRig.Instance.transform);
            VrPointer.Create(VrRig.Instance.transform);
            WeaponRig.Create(HandInput.Hand(HandInput.GunIsLeft));
        }

        private void OnApplicationQuit() => Headset.Stop();

        private void Update()
        {
            Performance.Update();
        }
    }
}
