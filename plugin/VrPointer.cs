using HarmonyLib;
using Rewired.Integration.UnityUI;
using Rewired.UI;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;

namespace HotdVrPlus
{
    /// <summary>
    /// Point at a menu with the controller and pull the trigger to choose. The game takes it for a mouse, so buttons,
    /// lists and sliders all work. The right stick scrolls. Pulling the other trigger points with that hand instead.
    /// </summary>
    public class VrPointer : MonoBehaviour, IMouseInputSource
    {
        public static VrPointer Instance { get; private set; }

        private const float Steady = 0.025f;   // part of the screen's width the hand may shake without it counting as a move
        private static readonly Vector2 Nowhere = new Vector2(-1000, -1000);

        private RewiredPointerInputModule module;
        private LineRenderer beam;
        private Transform dot;
        private Vector2 position = Nowhere, last = Nowhere, pressedAt, restedAt, mouse;
        private bool left, wasLeft, held, before, dragging, resting, pointing;
        private bool leftDown, rightDown;
        private float mouseUntil;

        public static void Create(Transform rig)
        {
            var go = new GameObject("VrPointer");
            go.transform.SetParent(rig, false);
            Instance = go.AddComponent<VrPointer>();
        }

        private void Awake()
        {
            mouse = Input.mousePosition;
            left = wasLeft = HandInput.GunIsLeft;
            var line = new GameObject("PointerBeam");
            line.transform.SetParent(transform, false);
            beam = line.AddComponent<LineRenderer>();
            beam.sharedMaterial = OnTop(null);
            beam.startWidth = 0.002f; beam.endWidth = 0.003f;
            beam.startColor = new Color(1, 0.15f, 0.1f, 0.15f); beam.endColor = new Color(1, 0.15f, 0.1f, 0.8f);
            beam.useWorldSpace = true;
            beam.positionCount = 2;
            beam.shadowCastingMode = ShadowCastingMode.Off;
            beam.sortingOrder = 1001;

            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            quad.name = "PointerDot";
            Destroy(quad.GetComponent<Collider>());
            quad.transform.SetParent(transform, false);
            var r = quad.GetComponent<MeshRenderer>();
            r.sharedMaterial = OnTop(Circle());
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.sortingOrder = 1002;
            dot = quad.transform;
            if (VrOverlay.Works)
            {
                // Over the menus, which are drawn last of all.
                ray = VrOverlay.Square();
                ray.name = "PointerRay";
                ray.colors = new[] { beam.startColor, beam.startColor, beam.endColor, beam.endColor };
                ray.MarkDynamic();
                var still = new GameObject("PointerRay");   // its corners are given in the world, so it must not move
                DontDestroyOnLoad(still);
                VrOverlay.Add(ray, still.transform, beam.sharedMaterial, () => shown);
                VrOverlay.Add(VrOverlay.Square(), dot, r.sharedMaterial, () => shown);
                r.enabled = false;
            }
            Show(false);
        }

        private static Material OnTop(Texture picture)
        {
            var m = new Material(Canvas.GetDefaultCanvasMaterial());
            m.SetInt("unity_GUIZTestMode", (int)CompareFunction.Always);
            m.mainTexture = picture != null ? picture : Texture2D.whiteTexture;
            return m;
        }

        /// <summary>A white dot with a red rim, to be seen on any background.</summary>
        private static Texture2D Circle()
        {
            const int n = 64;
            var t = new Texture2D(n, n, TextureFormat.RGBA32, true);
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float d = new Vector2(x - n / 2f + 0.5f, y - n / 2f + 0.5f).magnitude / (n / 2f);
                    var c = Color.Lerp(Color.white, new Color(0.85f, 0.05f, 0.03f), Mathf.InverseLerp(0.45f, 0.6f, d));
                    c.a = 1 - Mathf.InverseLerp(0.85f, 1f, d);
                    t.SetPixel(x, y, c);
                }
            t.Apply();
            return t;
        }

        private Mesh ray;
        private bool shown;

        private void Show(bool on) { shown = on; beam.enabled = on && !VrOverlay.Works; dot.gameObject.SetActive(on); }

        /// <summary>A thin strip that faces the player.</summary>
        private void DrawRay(Vector3 from, Vector3 to)
        {
            if (ray == null) return;
            Vector3 eye = VrRig.Instance.Head.transform.position, along = to - from;
            Vector3 a = Vector3.Cross(along, eye - from).normalized * beam.startWidth / 2, b = Vector3.Cross(along, eye - to).normalized * beam.endWidth / 2;
            ray.vertices = new[] { from - a, from + a, to - b, to + b };
        }

        private static Ray HandRay(bool isLeft)
        {
            if (isLeft == HandInput.GunIsLeft && WeaponRig.Instance != null) return WeaponRig.Instance.AimRay;
            var hand = HandInput.Hand(isLeft);
            return new Ray(hand.position, -hand.up);
        }

        private void Update()
        {
            Connect();
            last = position;
            before = held;
            FollowMouse();

            bool wasPointing = pointing;
            pointing = VrPad.Active && !WeaponRig.InPlay && !HD_Cutscene.IsCutsceneActive;
            var l = HandInput.Read(true); var r = HandInput.Read(false);
            bool pulledLeft = Pulled(l.Trigger, ref leftDown), pulledRight = Pulled(r.Trigger, ref rightDown);
            // Changing hands takes one pull, which must not choose anything yet.
            bool swapped = false;
            if (!held && pulledLeft != pulledRight && pulledLeft != left) { left = pulledLeft; swapped = true; }
            if (HandInput.GunIsLeft != wasLeft) left = wasLeft = HandInput.GunIsLeft;

            Vector3 at = Vector3.zero;
            var aim = HandRay(left);
            pointing = pointing && VrPanel.Instance.Hit(aim, out position, out at);
            if (!pointing) { position = Nowhere; held = resting = false; Show(false); return; }

            bool trigger = left ? leftDown : rightDown;
            if (trigger && !before && !swapped && wasPointing && (left ? pulledLeft : pulledRight)) { held = true; dragging = resting = false; pressedAt = position; }
            else if (!trigger) held = false;

            // Pulling the trigger tilts the hand a little, so a press stays where it began until the hand clearly moves.
            float shake = Steady * Screen.width;
            if (held || before)
            {
                if (!dragging && (position - pressedAt).magnitude < shake) position = pressedAt; else dragging = true;
            }
            // Someone using the stick is not pointing, and the list must not jump to whatever happens to be under the dot.
            if (Mathf.Abs(l.Stick.y) > 0.5f || Mathf.Abs(l.Stick.x) > 0.5f) { if (!resting) restedAt = position; resting = true; }
            else if (resting && (position - restedAt).magnitude > shake * 1.5f) resting = false;
            if (resting) position = Nowhere;

            var events = EventSystem.current;
            bool menu = events != null && (events.currentSelectedGameObject != null || events.IsPointerOverGameObject());
            Show(menu && !resting);
            beam.SetPosition(0, aim.origin); beam.SetPosition(1, at);
            DrawRay(aim.origin, at);
            dot.SetPositionAndRotation(at, VrPanel.Instance.transform.rotation);
            dot.localScale = Vector3.one * (held ? 0.018f : 0.024f);
        }

        private static bool Pulled(float value, ref bool down)
        {
            bool was = down;
            down = value > (was ? 0.35f : 0.55f);
            return down && !was;
        }

        private void FollowMouse()
        {
            Vector2 now = Input.mousePosition;
            if ((now - mouse).sqrMagnitude > 4 || Input.GetMouseButton(0)) mouseUntil = Time.unscaledTime + 2;
            mouse = now;
        }

        /// <summary>Every menu has its own input module, and starts out with only the real mouse.</summary>
        private void Connect()
        {
            var now = EventSystem.current != null ? EventSystem.current.currentInputModule as RewiredPointerInputModule : null;
            if (now == module || now == null) return;
            if (module != null) module.RemoveMouseInputSource(this);
            module = now;
            module.AddMouseInputSource(this);
        }

        // ---------------------------------------------------------------- what the game sees. The real mouse keeps working.

        private bool Real => !pointing && VrPad.Focused() && Time.unscaledTime < mouseUntil;
        int IMouseInputSource.playerId => 0;
        bool IMouseInputSource.enabled => true;
        bool IMouseInputSource.locked => false;
        int IMouseInputSource.buttonCount => 3;
        Vector2 IMouseInputSource.screenPosition => Real ? mouse : position;
        Vector2 IMouseInputSource.screenPositionDelta => Real ? Vector2.zero : position - last;
        Vector2 IMouseInputSource.wheelDelta
        {
            get
            {
                if (!pointing) return VrPad.Focused() ? Input.mouseScrollDelta : Vector2.zero;
                float y = HandInput.Read(false).Stick.y;
                return Mathf.Abs(y) < 0.2f ? Vector2.zero : new Vector2(0, y * 20 * Time.unscaledDeltaTime);
            }
        }
        bool IMouseInputSource.GetButton(int b) => Real ? Input.GetMouseButton(b) : b == 0 && held;
        bool IMouseInputSource.GetButtonDown(int b) => Real ? Input.GetMouseButtonDown(b) : b == 0 && held && !before;
        bool IMouseInputSource.GetButtonUp(int b) => Real ? Input.GetMouseButtonUp(b) : b == 0 && !held && before;

        public static class Patches
        {
            // The game's window is often not the active one in VR. Its menus would then ignore every button.
            [HarmonyPatch(typeof(RewiredStandaloneInputModule), "ShouldIgnoreEventsOnNoFocus"), HarmonyPostfix]
            private static void NeedNoFocus(ref bool __result) { if (VrPad.Active) __result = false; }

            // Nor should the game pause itself and its films when that happens.
            [HarmonyPatch(typeof(HD_GameManager), "OnApplicationFocus"), HarmonyPrefix]
            private static bool KeepPlaying() => VrRig.Instance == null;
        }
    }
}
