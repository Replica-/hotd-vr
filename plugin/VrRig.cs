using System;
using UnityEngine;
using UnityEngine.Rendering.HighDefinition;
using UnityEngine.XR;

namespace HotdVrPlus
{
    /// <summary>
    /// The player in the world: a base that follows the game's camera, and on it the head and both hands.
    /// The base only turns left and right with the game, so the floor stays level.
    /// </summary>
    [DefaultExecutionOrder(-1000)]
    public class VrRig : MonoBehaviour
    {
        public static VrRig Instance { get; private set; }

        /// <summary>The tests place the head and hands themselves.</summary>
        public static bool Tracking = true;

        public Camera Head { get; private set; }
        public Transform LeftHand { get; private set; }
        public Transform RightHand { get; private set; }
        /// <summary>The camera of the game that the player looks through.</summary>
        public Camera Game { get; private set; }

        private Transform room;
        private bool recentre = true, worn, clicked;

        public static void Create()
        {
            var go = new GameObject("VrRig");
            DontDestroyOnLoad(go);
            Instance = go.AddComponent<VrRig>();
            Instance.room = Child(go.transform, "Room");
            Instance.LeftHand = Child(Instance.room, "LeftHand");
            Instance.RightHand = Child(Instance.room, "RightHand");
            var head = Child(Instance.room, "VrHead");
            Instance.Head = head.gameObject.AddComponent<Camera>();
            Instance.Head.stereoTargetEye = StereoTargetEyeMask.Both;
            Instance.Head.depth = 1000;
            Instance.Head.nearClipPlane = 0.05f;
            Instance.Head.farClipPlane = 1000f;
            head.gameObject.AddComponent<HDAdditionalCameraData>();
            Application.onBeforeRender += Instance.BeforeRender;
        }

        private static Transform Child(Transform parent, string name)
        {
            var t = new GameObject(name).transform;
            t.SetParent(parent, false);
            return t;
        }

        private void OnDestroy() => Application.onBeforeRender -= BeforeRender;

        private void Update()
        {
            Game = FindGameCamera();
            CheckRecentre();
            Follow();
            VrPad.TellListeners();
        }

        // The game moves its camera late in the frame, and the headset has a newer position by then too.
        [BeforeRenderOrder(-100)]
        private void BeforeRender()
        {
            if (this != null) Follow();
        }

        public void Recentre() => recentre = true;

        /// <summary>Pressing both sticks puts you back in the middle. So does putting the headset on.</summary>
        private void CheckRecentre()
        {
            bool both = HandInput.Read(true).StickClick && HandInput.Read(false).StickClick;
            if (both && !clicked) recentre = true;
            clicked = both;
            if (!InputDevices.GetDeviceAtXRNode(XRNode.Head).TryGetFeatureValue(CommonUsages.userPresence, out bool on)) return;
            if (on && !worn) recentre = true;
            worn = on;
        }

        private void Follow()
        {
            if (Game != null)
            {
                var angles = Game.transform.eulerAngles;
                transform.SetPositionAndRotation(Game.transform.position, Quaternion.Euler(0, angles.y, angles.z));
                if (Plugin.SteadyCamera.Value) Steady(Game.transform.position, angles.y); else steadyKnown = false;
            }
            if (!Tracking) return;
            bool seen = Track(XRNode.CenterEye, Head.transform);
            Track(XRNode.LeftHand, LeftHand);
            Track(XRNode.RightHand, RightHand);
            if (!recentre || !seen || !Settled()) return;
            recentre = false;
            waiting = 0;
            room.localRotation = Quaternion.Euler(0, -Yaw(Head.transform.localRotation), 0);
            room.localPosition = -(room.localRotation * Head.transform.localPosition);
        }

        private Vector3 steadyAt, steadyFrom;
        private float steadyYaw, steadyYawFrom;
        private int steadyFrame;
        private bool steadyKnown;

        /// <summary>Follows the game's camera softly: up and down most of all, because that is every step it takes.</summary>
        private void Steady(Vector3 to, float yaw)
        {
            if (steadyFrame != Time.frameCount) { steadyFrame = Time.frameCount; steadyFrom = steadyAt; steadyYawFrom = steadyYaw; }
            float dt = Time.deltaTime;
            // A cut to another place is not a movement.
            bool jump = !steadyKnown || !WeaponRig.InPlay || (to - steadyFrom).sqrMagnitude > 1.5f * 1.5f || Mathf.Abs(Mathf.DeltaAngle(steadyYawFrom, yaw)) > 70;
            if (jump) { steadyAt = steadyFrom = to; steadyYaw = steadyYawFrom = yaw; }
            else
            {
                float along = 1 - Mathf.Exp(-dt / 0.08f), up = 1 - Mathf.Exp(-dt / 0.30f);
                steadyAt = new Vector3(Mathf.Lerp(steadyFrom.x, to.x, along), Mathf.Lerp(steadyFrom.y, to.y, up), Mathf.Lerp(steadyFrom.z, to.z, along));
                steadyYaw = Mathf.LerpAngle(steadyYawFrom, yaw, 1 - Mathf.Exp(-dt / 0.12f));
            }
            steadyKnown = true;
            transform.SetPositionAndRotation(steadyAt, Quaternion.Euler(0, steadyYaw, 0));
        }

        private float waiting;

        /// <summary>The headset reports a place before it really knows one. Wait for it, but not forever: some headsets only turn.</summary>
        private bool Settled()
        {
            if (InputDevices.GetDeviceAtXRNode(XRNode.CenterEye).TryGetFeatureValue(CommonUsages.trackingState, out InputTrackingState state)
                && (state & InputTrackingState.Position) != 0 && Head.transform.localPosition != Vector3.zero) return true;
            if (waiting == 0) waiting = Time.unscaledTime;
            return Time.unscaledTime - waiting > 5;
        }

        /// <summary>Works looking straight down as well, as a headset on a desk does.</summary>
        private static float Yaw(Quaternion q)
        {
            Vector3 f = q * Vector3.forward;
            if (Mathf.Abs(f.y) > 0.95f) f = q * (f.y > 0 ? Vector3.down : Vector3.up);
            return Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg;
        }

        private static bool Track(XRNode node, Transform t)
        {
            var device = InputDevices.GetDeviceAtXRNode(node);
            if (!device.isValid) return false;
            bool where = device.TryGetFeatureValue(node == XRNode.CenterEye ? CommonUsages.centerEyePosition : CommonUsages.devicePosition, out Vector3 p);
            bool turned = device.TryGetFeatureValue(node == XRNode.CenterEye ? CommonUsages.centerEyeRotation : CommonUsages.deviceRotation, out Quaternion q);
            if (where) t.localPosition = p;
            if (turned) t.localRotation = q;
            return where && turned;
        }

        private Camera FindGameCamera()
        {
            var main = Camera.main;
            if (IsGames(main)) return main;
            Camera best = null;
            foreach (var cam in Camera.allCameras) if (IsGames(cam) && (best == null || cam.depth < best.depth)) best = cam;
            return best != null ? best : Game;
        }

        private bool IsGames(Camera cam) => cam != null && cam != Head && cam.targetTexture == null && cam.isActiveAndEnabled;
    }
}
