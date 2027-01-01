using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using UnityEngine.Video;

namespace HotdVrPlus
{
    /// <summary>
    /// Shows menus, text and films on a big screen in front of the player. The game draws them flat on the monitor,
    /// so a separate camera draws them into a picture instead.
    /// </summary>
    public class VrPanel : MonoBehaviour
    {
        public static VrPanel Instance { get; private set; }
        public Camera Camera { get; private set; }

        private const float Width = 2f, Distance = 1f, CanvasDistance = 1.2f;
        private static readonly Vector3 Away = new Vector3(-1000, -1000, -1000);   // where the menu camera does not see the level

        private RenderTexture menus, film;
        private MeshRenderer screen, filmScreen;
        private readonly List<VideoPlayer> players = new List<VideoPlayer>();
        private float next;

        public static void Create(Transform rig)
        {
            var go = new GameObject("VrPanel");
            go.transform.SetParent(rig, false);
            go.transform.localPosition = Vector3.forward * Distance;
            Instance = go.AddComponent<VrPanel>();
            Instance.Init();
        }

        private void Init()
        {
            var go = new GameObject("VrMenuCamera");
            DontDestroyOnLoad(go);
            go.transform.position = Away;
            Camera = go.AddComponent<Camera>();
            Camera.clearFlags = CameraClearFlags.Color;
            Camera.backgroundColor = Color.clear;
            Camera.stereoTargetEye = StereoTargetEyeMask.None;
            Camera.farClipPlane = 10;
            Camera.depth = -100;
            Camera.cullingMask = 0;
            VrOverlay.Create(gameObject);
            filmScreen = Screen("Film", 999, AnyFilm);
            screen = Screen("Menus", 1000, () => true);
            Resize();
            SceneManager.sceneLoaded += OnScene;
        }

        private MeshRenderer Screen(string name, int order, System.Func<bool> on)
        {
            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            quad.name = name;
            Destroy(quad.GetComponent<Collider>());
            quad.transform.SetParent(transform, false);
            var r = quad.GetComponent<MeshRenderer>();
            r.material = new Material(Canvas.GetDefaultCanvasMaterial());
            r.material.SetInt("unity_GUIZTestMode", (int)CompareFunction.Always);   // never hidden behind a wall
            r.sortingOrder = order;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            r.enabled = !VrOverlay.Works;
            if (VrOverlay.Works) VrOverlay.Add(VrOverlay.Square(), quad.transform, r.material, on);
            return r;
        }

        /// <summary>Where a ray lands on the big screen: in the game's mouse coordinates and in the world.</summary>
        public bool Hit(Ray ray, out Vector2 pixel, out Vector3 world)
        {
            pixel = default; world = default;
            if (!new Plane(-transform.forward, transform.position).Raycast(ray, out float far)) return false;
            world = ray.GetPoint(far);
            Vector3 on = screen.transform.InverseTransformPoint(world);   // the screen is one unit wide and high
            if (Mathf.Abs(on.x) > 0.5f || Mathf.Abs(on.y) > 0.5f) return false;
            pixel = new Vector2((on.x + 0.5f) * menus.width, (on.y + 0.5f) * menus.height);
            return true;
        }

        /// <summary>The place in the world of a point on a menu.</summary>
        public Vector3 WorldOf(Vector2 pixel) => screen.transform.TransformPoint(pixel.x / menus.width - 0.5f, pixel.y / menus.height - 0.5f, 0);

        /// <summary>The menus are as sharp as the game's window has lines.</summary>
        public static void UseLines()
        {
            int lines = Plugin.DisplayLines.Value;
            if (lines > 0 && UnityEngine.Screen.height != lines) UnityEngine.Screen.SetResolution(lines * 16 / 9, lines, UnityEngine.Screen.fullScreenMode);
        }

        /// <summary>As big as the game's window, so that the mouse still points at the right things.</summary>
        private void Resize()
        {
            int w = Mathf.Max(UnityEngine.Screen.width, 640), h = Mathf.Max(UnityEngine.Screen.height, 360);
            if (menus != null && menus.width == w && menus.height == h) return;
            foreach (var old in new[] { menus, film }) if (old != null) { old.Release(); Destroy(old); }
            menus = new RenderTexture(w, h, 16, RenderTextureFormat.ARGB32) { name = "VrMenus" };
            film = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32) { name = "VrFilm" };
            Camera.targetTexture = menus;
            screen.material.mainTexture = menus;
            filmScreen.material.mainTexture = film;
            foreach (var p in players) if (p != null) p.targetTexture = film;
            var size = new Vector3(Width, Width * h / w, 1);
            screen.transform.localScale = filmScreen.transform.localScale = size;
        }

        private void OnDestroy() => SceneManager.sceneLoaded -= OnScene;

        private void OnScene(Scene scene, LoadSceneMode mode)
        {
            next = 0;
            TurnOffTerrainShadows();
        }

        private void Update()
        {
            Resize();
            // Further away but as much bigger, so it looks the same size. Menus stay near.
            float far = WeaponRig.InPlay ? Plugin.DisplayDistance.Value : Distance;
            transform.localPosition = Vector3.forward * far;
            transform.localScale = Vector3.one * (far / Distance);
            if (!VrOverlay.Works) filmScreen.enabled = AnyFilm();
            if (Time.unscaledTime < next) return;
            next = Time.unscaledTime + 1;
            CollectCanvases();
            TurnOffTerrainShadows();
        }

        private void CollectCanvases()
        {
            int layers = 0, world = 0;
            foreach (var canvas in Resources.FindObjectsOfTypeAll<Canvas>())
            {
                if (!canvas.isRootCanvas || !canvas.gameObject.scene.IsValid()) continue;
                if (canvas.renderMode == RenderMode.WorldSpace) { canvas.worldCamera = VrRig.Instance.Head; world |= 1 << canvas.gameObject.layer; continue; }
                canvas.renderMode = RenderMode.ScreenSpaceCamera;
                canvas.worldCamera = Camera;
                canvas.planeDistance = CanvasDistance;
                layers |= 1 << canvas.gameObject.layer;
            }
            Camera.cullingMask = layers;
            WorldLayers = world;
        }

        /// <summary>Layers of the menus that stand in the level itself.</summary>
        public int WorldLayers { get; private set; }

        private bool AnyFilm()
        {
            players.RemoveAll(p => p == null);
            foreach (var p in players) if (p.isActiveAndEnabled && p.isPlaying) return true;
            return false;
        }

        /// <summary>Films drawn straight onto the monitor go to the big screen. The others are already part of a menu.</summary>
        public static void Redirect(VideoPlayer player)
        {
            if (Instance == null || player.renderMode != VideoRenderMode.CameraNearPlane && player.renderMode != VideoRenderMode.CameraFarPlane) return;
            Plugin.Log.LogInfo($"Film {player.name} moved to the big screen.");
            player.renderMode = VideoRenderMode.RenderTexture;
            player.targetTexture = Instance.film;
            Instance.players.Add(player);
        }

        /// <summary>The ground does not cope with casting shadows for two eyes.</summary>
        private static void TurnOffTerrainShadows()
        {
            foreach (var ground in Resources.FindObjectsOfTypeAll<Terrain>())
                if (ground.shadowCastingMode != ShadowCastingMode.Off) ground.shadowCastingMode = ShadowCastingMode.Off;
        }

        public static class Patches
        {
            [HarmonyPatch(typeof(VideoPlayer), "Play"), HarmonyPrefix]
            private static void Play(VideoPlayer __instance) => Redirect(__instance);

            // Films that start by themselves.
            [HarmonyPatch(typeof(VideoPlayer), "InvokeStartedCallback_Internal"), HarmonyPrefix]
            private static void Started(VideoPlayer source) => Redirect(source);

            // The black bars of a cutscene only cover part of the view.
            [HarmonyPatch(typeof(HD_CutsceneUI), "onSlideInStart"), HarmonyPostfix]
            private static void NoBars(RectTransform ___upperPanel, RectTransform ___lowerPanel)
            {
                if (Instance == null) return;
                ___upperPanel.gameObject.SetActive(false);
                if (___lowerPanel.TryGetComponent<Image>(out var bar)) bar.enabled = false;
            }
        }
    }
}
