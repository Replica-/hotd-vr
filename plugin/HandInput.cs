using System;
using UnityEngine;
using UnityEngine.XR;

namespace HotdVrPlus
{
    public struct HandState
    {
        public float Trigger, Grip;
        public Vector2 Stick;
        public bool Lower, Upper, StickClick, Menu;   // A/X, B/Y, pressing the stick, and the menu button some controllers have
    }

    /// <summary>Everything read from, or sent to, the headset and controllers. The tests replace the delegates.</summary>
    public static class HandInput
    {
        public static Func<bool, HandState> Read = ReadDevice;
        public static Action<bool, float, float> Pulse = (left, strength, seconds) =>
            InputDevices.GetDeviceAtXRNode(left ? XRNode.LeftHand : XRNode.RightHand).SendHapticImpulse(0, strength, seconds);

        /// <summary>World positions of both eyes, or nothing while there is no VR view.</summary>
        public static Func<Vector3[]> Eyes = ReadEyes;

        private static Vector3[] ReadEyes()
        {
            var cam = VrRig.Instance != null ? VrRig.Instance.Head : null;
            // Not cam.stereoEnabled: that stays false with HDRP even while the headset shows this camera.
            if (cam == null || !Headset()) return new Vector3[0];
            Vector3 half = cam.transform.right * (EyeDistance() * 0.5f * cam.transform.lossyScale.x);
            return new[] { cam.transform.position - half, cam.transform.position + half };
        }

        private static float EyeDistance()
        {
            var head = InputDevices.GetDeviceAtXRNode(XRNode.Head);
            if (head.isValid && head.TryGetFeatureValue(CommonUsages.leftEyePosition, out Vector3 l) && head.TryGetFeatureValue(CommonUsages.rightEyePosition, out Vector3 r))
            {
                float d = Vector3.Distance(l, r);
                if (d > 0.05f && d < 0.08f) return d;
            }
            return 0.063f;   // the average, when the headset does not say
        }

        public static bool GunIsLeft => Plugin.LeftHanded.Value;

        public static Transform Hand(bool left) => VrRig.Instance == null ? null : left ? VrRig.Instance.LeftHand : VrRig.Instance.RightHand;

        /// <summary>False without VR controllers; then the game keeps its normal controls.</summary>
        public static Func<bool> Present = () =>
            InputDevices.GetDeviceAtXRNode(XRNode.LeftHand).isValid || InputDevices.GetDeviceAtXRNode(XRNode.RightHand).isValid;

        /// <summary>True while a headset is showing the game.</summary>
        public static Func<bool> Headset = () => XRSettings.isDeviceActive;

        public static Func<Transform> Head = () => VrRig.Instance != null ? VrRig.Instance.Head.transform : null;

        private static HandState ReadDevice(bool left)
        {
            var s = new HandState();
            var device = InputDevices.GetDeviceAtXRNode(left ? XRNode.LeftHand : XRNode.RightHand);
            if (!device.isValid) return s;
            device.TryGetFeatureValue(CommonUsages.trigger, out s.Trigger);
            device.TryGetFeatureValue(CommonUsages.primary2DAxis, out s.Stick);
            device.TryGetFeatureValue(CommonUsages.primaryButton, out s.Lower);
            device.TryGetFeatureValue(CommonUsages.secondaryButton, out s.Upper);
            device.TryGetFeatureValue(CommonUsages.primary2DAxisClick, out s.StickClick);
            device.TryGetFeatureValue(CommonUsages.menuButton, out s.Menu);
            // Some controllers only have a grip button, not a grip axis.
            if (!device.TryGetFeatureValue(CommonUsages.grip, out s.Grip)
                && device.TryGetFeatureValue(CommonUsages.gripButton, out bool pressed)) s.Grip = pressed ? 1f : 0f;
            return s;
        }
    }
}
