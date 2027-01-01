using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using MegaPixel.Audio;
using UnityEngine;

namespace HotdVrPlus
{
    public enum ReloadMode { Arcade, Realistic }

    /// <summary>
    /// Realistic reload for guns with a clip: eject it, take a new one from the waist, push it in, and cock the gun if it ran dry.
    /// </summary>
    public class ClipReload
    {
        private class State { public bool ClipIn = true, NeedsCocking; }

        // How near the hand has to come, in metres. Generous, because you cannot feel the gun.
        public const float InsertReach = 0.12f, SlideReach = 0.156f;
        private const float SlideTravel = 0.034f;

        private static readonly MethodInfo FinishReload = AccessTools.Method(typeof(HD_Weapon), "handleReloading");
        private readonly WeaponRig rig;
        private readonly Dictionary<WeaponType, State> states = new Dictionary<WeaponType, State>();
        private GameObject inHand;
        private WeaponType inHandType;
        private Vector3 clipCentre;
        private float slideStart;
        private bool pulledFar, wasAtWaist, justLoaded;

        public ClipReload(WeaponRig rig) { this.rig = rig; }

        // Read by the rig and the tests.
        public bool HoldingClip => inHand != null;
        public Transform Carried => inHand != null ? inHand.transform : null;
        public Vector3 ClipSize { get; private set; }
        public bool PullingSlide { get; private set; }
        /// <summary>How far the slide is being pulled back, 0 to 1.</summary>
        public float SlidePull { get; private set; }
        /// <summary>Where the slide is drawn, 0 closed to 1 back. A dry gun's is locked back; taking hold of it lets it ease forward, so there is something to pull.</summary>
        public float SlideShown(HD_Weapon weapon) => !Blocks(weapon) ? SlidePull : !PullingSlide ? 1f : pulledFar ? SlidePull : Mathf.Lerp(0.4f, 1f, SlidePull);
        public bool ClipIn(WeaponType type) => Of(type).ClipIn;
        public bool NeedsCocking(WeaponType type) => Of(type).NeedsCocking;

        private State Of(WeaponType type) => states.TryGetValue(type, out var s) ? s : states[type] = new State();

        /// <summary>True when this weapon has a clip and realistic reloading is on.</summary>
        public bool Handles(HD_Weapon weapon) => weapon != null && Plugin.Reloading.Value == ReloadMode.Realistic && rig.HasPart(weapon.WeaponType, "mag");

        public void Reset(WeaponType type) => states[type] = new State();

        public bool Blocks(HD_Weapon weapon) => Handles(weapon) && weapon.Ammo > 0 && Of(weapon.WeaponType).NeedsCocking;

        public void OnFired(HD_Weapon weapon)
        {
            if (Handles(weapon) && weapon.Ammo <= 0) Of(weapon.WeaponType).NeedsCocking = true;
        }

        // ---------------------------------------------------------------- buttons

        public void Eject(HD_Weapon weapon)
        {
            var state = Of(weapon.WeaponType);
            if (!state.ClipIn || weapon.IsReloading) return;
            state.ClipIn = false;
            var part = rig.Model.Part("mag");
            Drop(Copy(part.gameObject, part.position, part.rotation), -part.up * 1.2f);
            // The round already in the chamber stays, and can still be fired.
            int left = Mathf.Min(weapon.Ammo, 1);
            EmptyDisplay(weapon.Ammo - left);
            weapon.Ammo = left;
            GunSound.Play(weapon, "eject");
            HandInput.Pulse(HandInput.GunIsLeft, 0.4f, 0.04f);
        }

        public void ReleaseSlide(HD_Weapon weapon)
        {
            if (Blocks(weapon)) Cock(weapon);
        }

        private void Cock(HD_Weapon weapon)
        {
            Of(weapon.WeaponType).NeedsCocking = false;
            GunSound.Play(weapon, "forward");
            HandInput.Pulse(HandInput.GunIsLeft, 0.5f, 0.04f);
        }

        // ---------------------------------------------------------------- the other hand

        /// <summary>The other hand just closed. Returns true if that took a clip or the slide.</summary>
        public bool TryGrab(HD_Weapon weapon, Transform hand)
        {
            if (!Handles(weapon) || inHand != null) return false;
            var state = Of(weapon.WeaponType);
            float toSlide = rig.DistanceTo("rack", hand.position), toFore = rig.DistanceTo("foregrip", hand.position);
            // A clip can be taken at any time, to have it ready. With one still in the gun, a hand on the gun is there for the gun.
            bool atGun = toSlide < SlideReach || toFore < WeaponRig.GrabRadius;
            if (AtWaist(hand.position) && (!state.ClipIn || !atGun)) { TakeClip(weapon, hand); return true; }
            if (toSlide >= SlideReach || !Blocks(weapon) && toSlide >= toFore) return false;
            TakeSlide(hand);
            return true;
        }

        private void TakeSlide(Transform hand)
        {
            PullingSlide = true;
            pulledFar = false;
            slideStart = rig.transform.InverseTransformPoint(hand.position).z;
            HandInput.Pulse(!HandInput.GunIsLeft, 0.35f, 0.03f);
        }

        /// <summary>Every frame in play, with whether the grab button is held and whether the hand has nothing else to hold.</summary>
        public void Update(HD_Weapon weapon, Transform hand, bool holding, bool free)
        {
            if (!Handles(weapon) || hand == null) { Cancel(); return; }
            if (inHand != null && inHandType != weapon.WeaponType) { UnityEngine.Object.Destroy(inHand); inHand = null; }
            var state = Of(weapon.WeaponType);

            // A light tap tells you where the clips are without looking down.
            bool atWaist = !state.ClipIn && inHand == null && AtWaist(hand.position);
            if (atWaist && !wasAtWaist) HandInput.Pulse(!HandInput.GunIsLeft, 0.25f, 0.03f);
            wasAtWaist = atWaist;

            if (!holding)
            {
                if (PullingSlide && pulledFar) LetForward(weapon);
                PullingSlide = false;
                SlidePull = 0;
                justLoaded = false;
                if (inHand != null) { Drop(inHand, Vector3.zero); inHand = null; }
                return;
            }
            // A closed hand that comes near a slide that has to be pulled takes hold of it by itself. The hand that just
            // pushed the clip in is already near, so that one has to move away or open first.
            bool near = rig.DistanceTo("rack", hand.position) < SlideReach;
            if (!near) justLoaded = false;
            if (near && !PullingSlide && inHand == null && free && !justLoaded && Blocks(weapon)) TakeSlide(hand);
            if (PullingSlide)
            {
                float at = rig.transform.InverseTransformPoint(hand.position).z;
                slideStart = Mathf.Max(slideStart, at);   // reaching further forward first does not have to be pulled back twice
                SlidePull = Mathf.Clamp01((slideStart - at) / SlideTravel);
                if (SlidePull > 0.7f && !pulledFar)
                {
                    pulledFar = true;
                    GunSound.Play(weapon, "back");
                    HandInput.Pulse(!HandInput.GunIsLeft, 0.4f, 0.03f);
                }
                else if (SlidePull < 0.4f && pulledFar) LetForward(weapon);
            }
            if (inHand != null) CarryClip(weapon, state, hand);
        }

        /// <summary>The slide runs forward again and loads a round.</summary>
        private void LetForward(HD_Weapon weapon)
        {
            pulledFar = false;
            if (Blocks(weapon)) Cock(weapon);
            else { GunSound.Play(weapon, "forward"); HandInput.Pulse(HandInput.GunIsLeft, 0.3f, 0.03f); }
        }

        public void Cancel()
        {
            PullingSlide = pulledFar = justLoaded = false;
            SlidePull = 0;
            wasAtWaist = false;
            if (inHand != null) { UnityEngine.Object.Destroy(inHand); inHand = null; }
        }

        private bool AtWaist(Vector3 hand)
        {
            var head = HandInput.Head();
            if (head == null) return false;
            Vector3 from = (head.position - hand) / rig.transform.lossyScale.y;
            float across = new Vector2(from.x, from.z).magnitude;
            return across < 0.42f && Mathf.Abs(from.y - Plugin.WaistDrop.Value) < 0.22f;
        }

        private void TakeClip(HD_Weapon weapon, Transform hand)
        {
            var part = rig.Model.Part("mag");
            var size = part.GetComponent<MeshFilter>().sharedMesh.bounds;
            clipCentre = size.center;
            ClipSize = size.size;
            inHand = Copy(part.gameObject, hand.position, rig.transform.rotation);
            inHandType = weapon.WeaponType;
            GunSound.Play(weapon, "take");
            HandInput.Pulse(!HandInput.GunIsLeft, 0.45f, 0.04f);
        }

        private void CarryClip(HD_Weapon weapon, State state, Transform hand)
        {
            Quaternion own = WeaponRig.GunRotation(hand);
            // Where the hand would be with the clip fully in.
            Vector3 home = rig.transform.TransformPoint(rig.Model.Pivots["mag"] + clipCentre);
            float away = Vector3.Distance(hand.position, home) / rig.transform.lossyScale.y;
            var turn = Quaternion.Slerp(rig.transform.rotation, own, Mathf.InverseLerp(InsertReach, 0.36f, away));
            inHand.transform.SetPositionAndRotation(hand.position - turn * Vector3.Scale(clipCentre, rig.transform.lossyScale), turn);
            if (state.ClipIn || away > InsertReach) return;

            UnityEngine.Object.Destroy(inHand);
            inHand = null;
            state.ClipIn = justLoaded = true;
            GunSound.Play(weapon, "insert");
            FinishReload.Invoke(weapon, null);   // fills the ammo and tells the game's display
            HandInput.Pulse(HandInput.GunIsLeft, 0.6f, 0.05f);
            HandInput.Pulse(!HandInput.GunIsLeft, 0.6f, 0.05f);
        }

        // ---------------------------------------------------------------- loose clips

        private GameObject Copy(GameObject part, Vector3 position, Quaternion rotation)
        {
            var copy = new GameObject("VrPlusClip");
            copy.AddComponent<MeshFilter>().sharedMesh = part.GetComponent<MeshFilter>().sharedMesh;
            copy.AddComponent<MeshRenderer>().sharedMaterial = part.GetComponent<MeshRenderer>().sharedMaterial;
            copy.transform.SetPositionAndRotation(position, rotation);
            copy.transform.localScale = part.transform.lossyScale;
            return copy;
        }

        private static void Drop(GameObject clip, Vector3 speed)
        {
            clip.AddComponent<FallingClip>().Speed = speed;
        }

        private class FallingClip : MonoBehaviour
        {
            public Vector3 Speed;
            private float age;

            private void Update()
            {
                Speed += Physics.gravity * Time.deltaTime;
                transform.position += Speed * Time.deltaTime;
                transform.Rotate(140f * Time.deltaTime, 0, 60f * Time.deltaTime, Space.Self);
                if ((age += Time.deltaTime) > 1.5f) Destroy(gameObject);
            }
        }

        /// <summary>Throws the lost rounds off the game's ammo display.</summary>
        private static void EmptyDisplay(int rounds)
        {
            var display = Traverse.Create(HD_Player.Player1.WeaponHolder).Field("ammoController").GetValue<HD_AmmoController>();
            if (display == null) return;
            var fire = Traverse.Create(display).Method("onFire", new[] { typeof(HD_Weapon) }, new object[] { null });
            for (int i = 0; i < rounds; i++) fire.GetValue();
        }
    }

    /// <summary>The game's own weapon sounds.</summary>
    public static class WeaponSound
    {
        private static readonly MethodInfo Play = AccessTools.Method(typeof(HD_Weapon), "playSound");

        public static void Reload(HD_Weapon w) => Run(w, (bank, v) =>
        {
            MP_AudioParameterValue.ChangeValueToMin(v("hasAmmoParamInstance"));
            Play.Invoke(w, new object[] { bank.Type.Reload, new[] { v("isProjectileDestroyedInstance"), v("weaponParamInstance"), v("hasAmmoParamInstance") } });
        });

        public static void Handle(HD_Weapon w) => Run(w, (bank, v) =>
            Play.Invoke(w, new object[] { bank.Type.Switch, new[] { v("weaponParamInstance"), w.Owner.PlayerTypeAudioParam } }));

        public static void Dry(HD_Weapon w) => Run(w, (bank, v) =>
        {
            MP_AudioParameterValue.ChangeValueToMax(v("hasAmmoParamInstance"));
            Play.Invoke(w, new object[] { bank.Type.Fire, new[] { v("isProjectileDestroyedInstance"), v("weaponParamInstance"), v("hasAmmoParamInstance") } });
        });

        private static void Run(HD_Weapon w, Action<MP_WeaponAudioReferenceBank, Func<string, MP_AudioParameterValue>> play)
        {
            var fields = Traverse.Create(w);
            var bank = fields.Field("audioBank").GetValue<MP_WeaponAudioReferenceBank>();
            if (bank != null) play(bank, name => fields.Field(name).GetValue<MP_AudioParameterValue>());
        }
    }
}
