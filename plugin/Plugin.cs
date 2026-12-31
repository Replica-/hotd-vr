using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityVRPlugin.patches;

namespace HotdVrPlus
{
    public enum LaserMode { Off, Dot, Beam }

    /// <summary>Add-on for TheHouseOfTheDead_VR: better weapon handling and new weapon models.</summary>
    [BepInPlugin(Id, "House of the Dead VR Plus", "0.1.0")]
    [BepInDependency("TheHouseOfTheDead_VR")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Id = "HotdVrPlus";

        public static ManualLogSource Log;
        public static string ModelDir;

        public static ConfigEntry<bool> CustomModels, TiltReload, HandReload, StickSwitch, TwoHanded, HapticsOn;
        public static ConfigEntry<bool> SightAim, StickVersion;
        public static readonly System.Collections.Generic.Dictionary<WeaponType, ConfigEntry<string>> Version =
            new System.Collections.Generic.Dictionary<WeaponType, ConfigEntry<string>>();
        public static ConfigEntry<float> GripAngle, Smoothing, TiltAngle, RecoilAmount, MuzzleFlashDistance;
        public static ConfigEntry<LaserMode> Laser;

        private void Awake()
        {
            Log = Logger;
            ModelDir = Path.Combine(Path.GetDirectoryName(Info.Location), "weapons");

            CustomModels = Config.Bind("Models", "CustomModels", true, "Use the new weapon models. Off keeps the original mod's guns.");
            foreach (var pair in WeaponRig.Versions)
                Version[pair.Key] = Config.Bind("Models", pair.Key + "Version", "standard", new ConfigDescription(
                    "Which version of this gun to use.", new AcceptableValueList<string>(pair.Value)));
            GripAngle = Config.Bind("Aiming", "GripAngle", 0f, new ConfigDescription(
                "Tilts the gun up (+) or down (-) in your hand, in degrees. Adjust if it does not point where you do.",
                new AcceptableValueRange<float>(-60f, 60f)));
            Smoothing = Config.Bind("Aiming", "Smoothing", 0.4f, new ConfigDescription(
                "Steadies small hand shake. 0 is raw tracking, 1 is heaviest. Fast movements are never slowed.",
                new AcceptableValueRange<float>(0f, 1f)));
            TwoHanded = Config.Bind("Aiming", "TwoHanded", true, "Squeeze the other hand's grip button at the foregrip to steady the gun with both hands.");
            SightAim = Config.Bind("Aiming", "AimDownSights", true,
                "Raise the gun to your eye and shots land exactly where the sights point. The laser hides and the gun is steadier.");
            Laser = Config.Bind("Aiming", "Laser", LaserMode.Dot, "Off, Dot (a red dot where the shot will land) or Beam.");
            TiltReload = Config.Bind("Reload", "TiltDown", true, "Point the gun at the floor to reload.");
            TiltAngle = Config.Bind("Reload", "TiltDownAngle", 60f, new ConfigDescription(
                "How far below level the gun must point to reload, in degrees.", new AcceptableValueRange<float>(35f, 85f)));
            HandReload = Config.Bind("Reload", "HandToMagazine", true, "Bring the other hand to the magazine and squeeze its grip button to reload.");
            StickSwitch = Config.Bind("Controls", "StickSwitchesWeapon", true, "Flick the gun hand's stick left or right to change weapon.");
            StickVersion = Config.Bind("Controls", "StickChangesVersion", true, "Flick the gun hand's stick up or down to change the version of the gun you hold.");
            HapticsOn = Config.Bind("Feel", "WeaponHaptics", true, "Different vibration for each weapon.");
            RecoilAmount = Config.Bind("Feel", "Recoil", 1f, new ConfigDescription(
                "Visible kick of the gun. It never moves your aim.", new AcceptableValueRange<float>(0f, 2f)));
            MuzzleFlashDistance = Config.Bind("Feel", "MuzzleFlashDistance", 0.25f, new ConfigDescription(
                "How far in front of the muzzle the flash appears, in metres.", new AcceptableValueRange<float>(0f, 2f)));

            new Harmony(Id).PatchAll(typeof(Patches));
            Log.LogInfo("Loaded. Waiting for the VR mod to create its weapons.");
        }

        private void Update()
        {
            // The VR mod creates weaponHolder once VR has started; it also rebuilds the guns on request.
            if (WeaponRig.Instance == null && GamePatches.weaponHolder != null)
                WeaponRig.Create(GamePatches.weaponHolder.transform);
        }
    }
}
