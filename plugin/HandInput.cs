using System;
using UnityEngine;
using UnityEngine.XR;
using UnityVR_Bepinex.input;
using UnityVR_Bepinex.cam;
using UnityVRPlugin;

namespace HotdVrPlus
{
    public struct HandState
    {
        public float Trigger, Grip;
        public Vector2 Stick;
        public bool Lower, Upper, StickClick;   // A/X, B/Y and pressing the stick
    }

    /// <summary>Everything read from, or sent to, the headset and controllers. The tests replace the delegates.</summary>
    public static class HandInput
    {
        public static Func<bool, HandState> Read = ReadDevice;
        public static Action<bool, float, float> Pulse = (left, strength, seconds) =>
            VRInputManager.TriggerHapticFeedback(left, strength, seconds);

        /// <summary>World positions of both eyes, or nothing while there is no VR view.</summary>
        public static Func<Vector3[]> Eyes = ReadEyes;

        private static Vector3[] ReadEyes()
        {
            var cam = VRHandler.vrCamera;
            if (cam == null || !cam.stereoEnabled) return new Vector3[0];
            Vector3 l = cam.GetStereoViewMatrix(Camera.StereoscopicEye.Left).inverse.GetColumn(3);
            Vector3 r = cam.GetStereoViewMatrix(Camera.StereoscopicEye.Right).inverse.GetColumn(3);
            // Only the distance between the eyes is used: these matrices can be a frame behind the camera.
            Vector3 half = cam.transform.right * (Vector3.Distance(l, r) * 0.5f);
            return new[] { cam.transform.position - half, cam.transform.position + half };
        }

        public static bool GunIsLeft => GamePlugin.leftHanded != null && GamePlugin.leftHanded.Value == "true";

        public static Transform Hand(bool left)
        {
            var go = left ? VRInputManager.LeftHand : VRInputManager.RightHand;
            return go != null ? go.transform : null;
        }

        /// <summary>False without VR controllers; then the game keeps its normal controls.</summary>
        public static Func<bool> Present = () =>
            InputDevices.GetDeviceAtXRNode(XRNode.LeftHand).isValid || InputDevices.GetDeviceAtXRNode(XRNode.RightHand).isValid;

        /// <summary>True while a headset is showing the game.</summary>
        public static Func<bool> Headset = () => XRSettings.isDeviceActive;

        public static Func<Transform> Head = () => VRHandler.vrCamera != null ? VRHandler.vrCamera.transform : null;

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
            // Some controllers only have a grip button, not a grip axis.
            if (!device.TryGetFeatureValue(CommonUsages.grip, out s.Grip)
                && device.TryGetFeatureValue(CommonUsages.gripButton, out bool pressed)) s.Grip = pressed ? 1f : 0f;
            return s;
        }
    }
}
