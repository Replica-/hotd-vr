using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using UnityEngine;

namespace HotdVrPlus
{
    /// <summary>Every control on the two controllers. "Gun" is the hand holding the gun, whichever side that is.</summary>
    public enum VrButton
    {
        None,
        GunTrigger, GunGrip, GunLowerButton, GunUpperButton, GunStickClick, GunStickUp, GunStickDown, GunStickLeft, GunStickRight,
        OtherTrigger, OtherGrip, OtherLowerButton, OtherUpperButton, OtherStickClick, OtherStickUp, OtherStickDown, OtherStickLeft, OtherStickRight
    }

    public enum VrAction
    {
        Fire, Reload, ReleaseSlide, Grab, NextWeapon, PreviousWeapon, NextVersion, Flashlight, Pause, VrOptions,
        SelectPistol, SelectAssaultRifle, SelectCrossbow, SelectGrenadeLauncher, SelectStakeGun
    }

    /// <summary>Which button does what, and what is pressed this frame.</summary>
    public static class Bindings
    {
        public static readonly VrButton[] AllButtons = (VrButton[])Enum.GetValues(typeof(VrButton));
        public static readonly VrAction[] AllActions = (VrAction[])Enum.GetValues(typeof(VrAction));

        private static readonly Dictionary<VrAction, ConfigEntry<VrButton>> map = new Dictionary<VrAction, ConfigEntry<VrButton>>();
        private static readonly bool[] raw = new bool[AllButtons.Length];
        private static readonly bool[] stale = new bool[AllButtons.Length];
        private static readonly bool[] held = new bool[AllButtons.Length];
        private static readonly bool[] before = new bool[AllButtons.Length];
        private static int frame = -1;

        public static void Bind(ConfigFile config)
        {
            void Add(VrAction action, VrButton button, string help) => map[action] = config.Bind("Controls", action.ToString(), button, help);
            Add(VrAction.Fire, VrButton.GunTrigger, "Shoot.");
            Add(VrAction.Reload, VrButton.GunLowerButton, "Arcade reload: press while the gun points off screen. Realistic reload: ejects the clip. May share the Fire button.");
            Add(VrAction.ReleaseSlide, VrButton.OtherStickClick, "Realistic reload: cocks the gun without pulling the slide by hand.");
            Add(VrAction.Grab, VrButton.OtherGrip, "Other hand: hold the foregrip, take a clip from the waist, or pull the slide. The other trigger does the same while it has no job of its own.");
            Add(VrAction.NextWeapon, VrButton.GunStickRight, "Next weapon.");
            Add(VrAction.PreviousWeapon, VrButton.GunStickLeft, "Previous weapon.");
            Add(VrAction.NextVersion, VrButton.GunStickUp, "Next version of the gun in your hand.");
            Add(VrAction.Flashlight, VrButton.OtherLowerButton, "Flashlight on or off.");
            Add(VrAction.Pause, VrButton.GunUpperButton, "Pause and open the options.");
            Add(VrAction.VrOptions, VrButton.OtherUpperButton, "Pause and open the VR options.");
            // Until 0.4 this button cocked the gun, and the settings file still says so.
            if (Get(VrAction.ReleaseSlide) == VrButton.OtherUpperButton && Get(VrAction.VrOptions) == VrButton.OtherUpperButton)
                map[VrAction.ReleaseSlide].Value = VrButton.OtherStickClick;
            foreach (var a in AllActions)
                if (!map.ContainsKey(a)) Add(a, VrButton.None, "Switch straight to this weapon.");
        }

        public static VrButton Get(VrAction action) => map[action].Value;

        /// <summary>Assigns a button. If another action had it, that one gets this action's old button.</summary>
        public static void Set(VrAction action, VrButton button)
        {
            var old = Get(action);
            if (button == old) return;
            if (button != VrButton.None)
                foreach (var other in AllActions)
                    if (other != action && Get(other) == button && !MayShare(action, other)) map[other].Value = old;
            map[action].Value = button;
        }

        // Pointing off screen and pulling the trigger is how the arcade cabinet reloads.
        private static bool MayShare(VrAction a, VrAction b) =>
            (a == VrAction.Fire && b == VrAction.Reload) || (a == VrAction.Reload && b == VrAction.Fire);

        public static void ResetAll()
        {
            foreach (var entry in map.Values) entry.Value = (VrButton)entry.DefaultValue;
        }

        public static bool Held(VrAction action) { Sample(); return held[(int)Get(action)]; }
        public static bool Down(VrAction action) { Sample(); int b = (int)Get(action); return held[b] && !before[b]; }

        /// <summary>The other hand closes on something: with its own button, or with the trigger while that has no other job.</summary>
        public static bool Grabbing { get { Sample(); return Grabs(held); } }
        public static bool GrabDown { get { Sample(); return Grabs(held) && !Grabs(before); } }
        private static bool Grabs(bool[] frame) => frame[(int)Get(VrAction.Grab)] || frame[(int)VrButton.OtherTrigger] && TriggerIsFree();
        private static bool TriggerIsFree()
        {
            foreach (var a in AllActions) if (Get(a) == VrButton.OtherTrigger) return false;
            return true;
        }

        /// <summary>Reads the controllers once per frame, whoever asks first.</summary>
        public static void Sample()
        {
            if (frame == Time.frameCount) return;
            frame = Time.frameCount;
            bool left = HandInput.GunIsLeft, inPlay = WeaponRig.InPlay;
            Read(HandInput.Read(left), (int)VrButton.GunTrigger);
            Read(HandInput.Read(!left), (int)VrButton.OtherTrigger);
            for (int i = 1; i < raw.Length; i++)
            {
                // A button still held from a menu does nothing until it is let go.
                stale[i] = raw[i] && (stale[i] || !inPlay);
                before[i] = held[i];
                held[i] = raw[i] && !stale[i];
            }
        }

        private static void Read(HandState s, int first)
        {
            Analog(first, s.Trigger);
            Analog(first + 1, s.Grip);
            raw[first + 2] = s.Lower;
            raw[first + 3] = s.Upper;
            raw[first + 4] = s.StickClick;
            bool vertical = Mathf.Abs(s.Stick.y) > Mathf.Abs(s.Stick.x);
            Stick(first + 5, vertical ? s.Stick.y : 0);
            Stick(first + 6, vertical ? -s.Stick.y : 0);
            Stick(first + 7, vertical ? 0 : -s.Stick.x);
            Stick(first + 8, vertical ? 0 : s.Stick.x);
        }

        private static void Analog(int i, float value) => raw[i] = value > (raw[i] ? 0.35f : 0.55f);
        private static void Stick(int i, float value) => raw[i] = value > (raw[i] ? 0.4f : 0.7f);
    }
}
