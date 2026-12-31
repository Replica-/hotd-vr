using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using HarmonyLib;
using MegaPixel.SaveLoadSystem;
using UnityEngine;
using UnityEngine.SpatialTracking;
using UnityVR_Bepinex.input;
using UnityVRPlugin.patches;

namespace HotdVrPlus.Test
{
    /// <summary>
    /// Drives the real game with simulated hands. Only ever placed in the disposable test folder.
    /// Blocks saving, Steam and sound, so a run leaves no trace on the player's account.
    /// </summary>
    [BepInPlugin("HotdVrPlus.Test", "HotdVrPlus.Test", "0.1.0")]
    [BepInDependency(Plugin.Id)]
    public class TestPlugin : BaseUnityPlugin
    {
        private static string outDir;
        private static readonly List<string> lines = new List<string>();
        private static int failures;
        private static readonly Dictionary<bool, HandState> hands = new Dictionary<bool, HandState> { [true] = default, [false] = default };
        private static readonly List<(bool left, float strength, float seconds)> pulses = new List<(bool, float, float)>();
        private static Ray? lastShot;
        private static readonly Vector3[] noEyes = new Vector3[0];
        private static Func<Vector3[]> eyes = () => noEyes;
        private static readonly string Only = Environment.GetEnvironmentVariable("HOTD_TEST_ONLY");
        private static bool Part(string name) => string.IsNullOrEmpty(Only) || Only == name;
        private Transform right, left;

        private void Awake()
        {
            outDir = Environment.GetEnvironmentVariable("HOTD_TEST_OUT");
            if (string.IsNullOrEmpty(outDir)) { Destroy(this); return; }
            new Harmony("HotdVrPlus.Test").PatchAll(typeof(Isolation));
            Application.runInBackground = true;
            HandInput.Read = isLeft => hands[isLeft];
            HandInput.Pulse = (isLeft, s, t) => pulses.Add((isLeft, s, t));
            HandInput.Present = () => true;
            HandInput.Eyes = () => eyes();
            HandInput.Head = () => HD_PlayerCamera.GetCamera() != null ? HD_PlayerCamera.GetCamera().transform : null;
            var config = Plugin.Reloading.ConfigFile;
            config.SaveOnConfigSet = false;
            foreach (var key in config.Keys) config[key].BoxedValue = config[key].DefaultValue;
            StartCoroutine(Guard(Run()));
            StartCoroutine(Watchdog());
        }

        /// <summary>Loading is sliced between frames. The game resets these, so hold them until we are in play.</summary>
        private void Update()
        {
            if (WeaponRig.InPlay) { Application.targetFrameRate = Only == "speed" || Only == "profile" || Only == "scripts" ? -1 : 90; return; }
            Application.backgroundLoadingPriority = ThreadPriority.High;
            QualitySettings.asyncUploadTimeSlice = 33;
            QualitySettings.asyncUploadBufferSize = 256;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
        }

        public static class Isolation
        {
            [HarmonyPatch(typeof(MP_SteamManager), "initialize"), HarmonyPrefix] static bool NoSteam() => false;
            [HarmonyPatch(typeof(MP_SaveLoad), "Save"), HarmonyPrefix]
            static bool NoSave(Action _onFinished) { _onFinished?.Invoke(); return false; }
            [HarmonyPatch(typeof(MP_SaveLoad), "DeleteSaveFile"), HarmonyPrefix] static bool NoDelete() => false;
            [HarmonyPatch(typeof(MP_SaveLoad), "DeleteSaveFileFromMyDocs"), HarmonyPrefix] static bool NoDelete2() => false;
            [HarmonyPatch(typeof(MP_SaveLoad), "TryToCreateMyDocsDirectory"), HarmonyPrefix] static bool NoDirectory() => false;
            [HarmonyPatch(typeof(Steamworks.SteamUtils), "IsSteamRunningOnSteamDeck"), HarmonyPrefix]
            static bool NotDeck(ref bool __result) { __result = false; return false; }
            // Unity remembers the last resolution in the registry, so leave it alone.
            [HarmonyPatch(typeof(HD_QualitySettingsHandler), "ChangeCurrentResolution"), HarmonyPrefix] static bool NoResolution() => false;
            [HarmonyPatch(typeof(FMOD.Studio.System), "initialize"), HarmonyPrefix]
            static void Silent(FMOD.Studio.System __instance)
            {
                __instance.getCoreSystem(out var core);
                core.setOutput(FMOD.OUTPUTTYPE.NOSOUND);
            }
            // Zombies hit whenever they like, which shakes the camera and refills the gun. Only planned hits count.
            public static bool AllowHits;
            [HarmonyPatch(typeof(HD_PlayerHealth), "TakeDamage", typeof(HD_Attack), typeof(int), typeof(bool)), HarmonyPrefix]
            static bool NoStrayHits() => AllowHits;
            [HarmonyPatch(typeof(HD_RaycastWeapon), "handleFiring"), HarmonyPrefix] static void Shot(Ray _aim) => lastShot = _aim;
        }

        // ---------------------------------------------------------------- plumbing

        private static void Note(string s) { lines.Add(s); File.WriteAllLines(Path.Combine(outDir, "result.txt"), lines); }
        private static void Check(string what, bool ok, string detail = "")
        {
            if (!ok) failures++;
            Note($"{(ok ? "PASS" : "FAIL")} {what}{(detail == "" ? "" : "  [" + detail + "]")}");
        }

        private static void Finish(string why)
        {
            Note($"DONE failures={failures} {why}");
            Application.Quit(failures);
            System.Diagnostics.Process.GetCurrentProcess().Kill();   // the VR mod can hang a normal quit
        }

        private IEnumerator Watchdog()
        {
            yield return new WaitForSecondsRealtime(Only == "speed" ? 330 : 200);
            failures++;
            Finish("timed out");
        }

        /// <summary>Runs a coroutine, nested ones included, turning an exception into a failed check.</summary>
        private IEnumerator Guard(IEnumerator root)
        {
            var stack = new Stack<IEnumerator>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                bool more;
                try { more = stack.Peek().MoveNext(); }
                catch (Exception e) { Check("no exception", false, e.ToString()); break; }
                if (!more) { stack.Pop(); continue; }
                if (stack.Peek().Current is IEnumerator inner && !(inner is CustomYieldInstruction)) stack.Push(inner);
                else yield return stack.Peek().Current;
            }
            Finish("");
        }

        private static IEnumerator Until(Func<bool> ready, float seconds, string what)
        {
            float end = Time.realtimeSinceStartup + seconds;
            while (!ready())
            {
                if (Time.realtimeSinceStartup > end) throw new TimeoutException("waiting for " + what);
                yield return null;
            }
            Note($"     {what} at {Time.realtimeSinceStartup:0.0}s");
        }

        private static string State()
        {
            var l = MP_LevelLoader.Instance;
            return $"{Time.realtimeSinceStartup:0}s frame={Time.frameCount} vsync={QualitySettings.vSyncCount} cap={Application.targetFrameRate} prio={Application.backgroundLoadingPriority} cams={Camera.allCamerasCount} loaded={l.LevelIsFullyLoaded} {l.CurrentLoadingState} {l.CurrentLoadingProgress:0.00} level={l.CurrentLevel?.name} "
                + $"ready={HD_ReadyCheckPanel.PlayersReady} cutscene={HD_Cutscene.IsCutsceneActive} player={HD_Player.Player1 != null} "
                + $"input={(HD_GameManager.Instance != null && HD_GameManager.PlayerInputEnabled)} brightness={FindObjectOfType<HD_InitBrightnessSettingsMenu>() != null} "
                + $"video={FindObjectOfType<MP_VideoPlayerController>() != null}";
        }

        private static IEnumerator Progress(Func<bool> ready, float seconds, string what)
        {
            float end = Time.realtimeSinceStartup + seconds, said = 0;
            while (!ready())
            {
                if (Time.realtimeSinceStartup - said > 4) { said = Time.realtimeSinceStartup; Note("     " + State()); }
                if (Time.realtimeSinceStartup > end) throw new TimeoutException("waiting for " + what);
                yield return null;
            }
            Note($"     {what} at {Time.realtimeSinceStartup:0.0}s");
        }

        private static IEnumerator Frames(int n) { for (int i = 0; i < n; i++) yield return null; }

        private static void Set(bool isLeft, float trigger = 0, float grip = 0, float x = 0, float y = 0, bool lower = false, bool upper = false) =>
            hands[isLeft] = new HandState { Trigger = trigger, Grip = grip, Stick = new Vector2(x, y), Lower = lower, Upper = upper };

        /// <summary>Presses something on one hand for a few frames and lets go, holding a pose all the while.</summary>
        private static IEnumerator Press(Action pose, bool isLeft, float trigger = 0, float grip = 0, float x = 0, float y = 0, bool lower = false, bool upper = false)
        {
            Set(isLeft); pose(); yield return null; pose(); yield return null;
            Set(isLeft, trigger, grip, x, y, lower, upper); pose(); yield return null; pose(); yield return null;
            Set(isLeft); pose(); yield return null; pose(); yield return null;
        }

        /// <summary>Poses the gun hand so that the gun points along dir. The mod's guns point along the hand's -up.</summary>
        private void Aim(Vector3 position, Vector3 dir)
        {
            right.position = position;
            right.rotation = Quaternion.LookRotation(dir, Mathf.Abs(dir.y) > 0.98f ? Vector3.forward : Vector3.up)
                             * Quaternion.Inverse(Quaternion.Euler(90, 0, 0));
        }

        private static Vector3 Down(float degrees, Vector3 flat) =>
            (flat * Mathf.Cos(degrees * Mathf.Deg2Rad) + Vector3.down * Mathf.Sin(degrees * Mathf.Deg2Rad)).normalized;

        public static void Picture(RenderTexture rt, string file)
        {
            if (rt == null) return;
            RenderTexture.active = rt;
            var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0); tex.Apply();
            RenderTexture.active = null;
            File.WriteAllBytes(Path.Combine(outDir, file), tex.EncodeToPNG());
            Destroy(tex);
        }

        private static void Shoot(Vector3 from, Vector3 at, string file, float fov)
        {
            var go = new GameObject("UnityVRCamera");   // the VR mod blanks every camera it does not know by name
            var cam = go.AddComponent<Camera>();
            var rt = new RenderTexture(1280, 720, 24);
            cam.targetTexture = rt; cam.fieldOfView = fov; cam.nearClipPlane = 0.02f;
            cam.cullingMask = HD_PlayerCamera.GetCamera().cullingMask | 1;   // leaves out the hidden player collider
            go.transform.position = from; go.transform.LookAt(at);
            for (int i = 0; i < 3; i++) cam.Render();   // lets exposure and streaming settle
            RenderTexture.active = rt;
            var tex = new Texture2D(1280, 720, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0); tex.Apply();
            RenderTexture.active = null;
            File.WriteAllBytes(Path.Combine(outDir, file), tex.EncodeToPNG());
            Destroy(go); Destroy(rt); Destroy(tex);
        }

        // ---------------------------------------------------------------- the test

        private IEnumerator Run()
        {
            yield return Until(() => WeaponRig.Instance != null, 60, "weapon rig");
            var rig = WeaponRig.Instance;
            right = VRInputManager.RightHand.transform; left = VRInputManager.LeftHand.transform;
            foreach (var hand in new[] { right, left })
                foreach (var driver in hand.GetComponents<TrackedPoseDriver>()) driver.enabled = false;

            foreach (WeaponType type in Enum.GetValues(typeof(WeaponType)))
            {
                var models = Traverse.Create(rig).Field("models").GetValue<Dictionary<WeaponType, WeaponModel>>();
                Check($"model {type}", models.ContainsKey(type) && models[type].Parts.Count >= 3
                    && models[type].Anchor("muzzle").z > 0.1f,
                    models.ContainsKey(type) ? string.Join(",", models[type].Parts.Keys.ToArray()) : "missing");
            }
            var originals = new[] { GamePatches.pistol, GamePatches.assaultrifle, GamePatches.crossbow, GamePatches.grenadelauncher, GamePatches.stakegun };
            Check("original guns hidden", originals.Where(o => o != null)
                .SelectMany(o => o.GetComponentsInChildren<Renderer>(true)).All(r => !r.enabled), $"{originals.Count(o => o != null)} originals");

            yield return EnterLevel();
            yield return Controls(rig);
            MP_LevelLoader.Instance.LoadMainMenu();
            yield return null;
            yield return Progress(() => MP_LevelLoader.Instance.LevelIsFullyLoaded, 30, "back in the menu");
            yield return new WaitForSecondsRealtime(2);
            Check("guns survive leaving the level", WeaponRig.Instance == rig && !rig.Model.MaterialLost,
                rig.Model.Root.GetComponentInChildren<MeshRenderer>().sharedMaterial.shader.name);
        }

        private IEnumerator EnterLevel()
        {
            // The first-run intro and brightness screens wait for a button, so go straight to level 1.
            // With no window the splash screen never ends by itself, and the game waits for it.
            Note($"     splash finished={UnityEngine.Rendering.SplashScreen.isFinished}");
            UnityEngine.Rendering.SplashScreen.Stop(UnityEngine.Rendering.SplashScreen.StopBehavior.StopImmediate);
            yield return null;
            var starter = FindObjectOfType<MP_GameStarter>();
            if (starter != null && !UnityEngine.Rendering.SplashScreen.isFinished)
            {
                starter.StopAllCoroutines();
                UnityEngine.AddressableAssets.Addressables.LoadSceneAsync(
                    Traverse.Create(starter).Field("mainMenuReference").GetValue<UnityEngine.AddressableAssets.AssetReference>());
            }
            float give = Time.realtimeSinceStartup + 20;
            while (MP_LevelLoader.Instance == null || !HD_SaveDataHandler.IsReady)
            {
                if (Time.realtimeSinceStartup > give)
                    throw new TimeoutException($"boot: loader={MP_LevelLoader.Instance != null} save={HD_SaveDataHandler.IsReady} "
                        + $"scene={UnityEngine.SceneManagement.SceneManager.GetActiveScene().name} "
                        + $"starter={FindObjectOfType<MP_GameStarter>() != null} video={FindObjectOfType<MP_VideoPlayerController>() != null} "
                        + $"brightness={FindObjectOfType<HD_InitBrightnessSettingsMenu>() != null}");
                yield return null;
            }
            yield return Progress(() => MP_LevelLoader.Instance.LevelIsFullyLoaded, 120, "main menu");
            var active = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
            Note($"     scene={active} loaded={MP_LevelLoader.Instance.LevelIsFullyLoaded} current={MP_LevelLoader.Instance.CurrentLevel}");

            if (Only == "menu") { yield return new WaitForSecondsRealtime(2); yield return Menu("main menu"); Finish(""); }
            MP_LevelLoader.Instance.LoadGameplayLevel(0);
            yield return Until(() => !MP_LevelLoader.Instance.LevelIsFullyLoaded, 20, "level load started");
            float end = Time.realtimeSinceStartup + 120, said = 0;
            while (!WeaponRig.InPlay)
            {
                if (Time.realtimeSinceStartup > end)
                    throw new TimeoutException($"never got control: loaded={MP_LevelLoader.Instance.LevelIsFullyLoaded} "
                        + $"ready={HD_ReadyCheckPanel.PlayersReady} cutscene={HD_Cutscene.IsCutsceneActive} player={HD_Player.Player1 != null}");
                if (Time.realtimeSinceStartup - said > 4) { said = Time.realtimeSinceStartup; Note("     " + State()); }
                var panel = FindObjectOfType<HD_ReadyCheckPanel>();
                var loader = MP_LevelLoader.Instance;
                bool levelIsIn = HD_Player.Player1 != null && loader.CurrentLoadingProgress >= 1f && loader.CurrentLoadingState == MP_LevelLoader.LoadingState.None;
                if (levelIsIn && panel != null && !HD_ReadyCheckPanel.PlayersReady) Traverse.Create(panel).Method("invokePlayersReady").GetValue();
                if (levelIsIn && HD_ReadyCheckPanel.PlayersReady && !loader.LevelIsFullyLoaded) loader.OnPlayersReady();
                // Hurry through the opening cutscene.
                Time.timeScale = HD_Cutscene.IsCutsceneActive ? 10f : 1f;
                yield return null;
            }
            Time.timeScale = 1f;
            Note($"     in play at {Time.realtimeSinceStartup:0.0}s");
            HD_SaveDataHandler.PlayerPersistentData.UnlockAllWeapons();   // memory only: saving is blocked
        }

        /// <summary>Opens the VR tab like a player would, changes something, and takes a picture.</summary>
        private static IEnumerator Menu(string where)
        {
            var options = Resources.FindObjectsOfTypeAll<HD_OptionsMenu>().First(m => m.gameObject.scene.IsValid() && m.NavigationManager != null);
            options.Open();
            yield return new WaitForSecondsRealtime(1);
            var tab = options.GetComponentsInChildren<MP_Button>(true).FirstOrDefault(b => b.name == "btn_VrPlus");
            Check($"VR tab in the {where}", tab != null && tab.isActiveAndEnabled);
            if (tab == null) yield break;
            PictureUi(options, "menu_controls_tab.png");
            tab.Select();
            UnityEngine.EventSystems.ExecuteEvents.Execute(tab.gameObject,
                new UnityEngine.EventSystems.BaseEventData(UnityEngine.EventSystems.EventSystem.current), UnityEngine.EventSystems.ExecuteEvents.submitHandler);
            yield return new WaitForSecondsRealtime(1);
            var page = options.ChildMenus.First(m => m.name == "group_VrPlusOptions");
            var rows = page.GetComponentsInChildren<MP_DropdownTMPro>();
            Check("VR page opens alone", page.State == MP_Menu.MenuState.Open && rows.Length > 25
                && options.ChildMenus.All(m => m == page || m.State == MP_Menu.MenuState.Closed), $"{rows.Length} rows");
            var raised = options.GetComponentInChildren<TabStrip>();
            Check("VR tab is the highlighted one", raised != null && tab.transform.Find("txt_TopLabel").gameObject.activeSelf
                && options.GetComponentsInChildren<Transform>(true).Count(t => t.name == "txt_TopLabel" && t.gameObject.activeSelf) == 1);
            var top = rows.First();
            var selected = UnityEngine.EventSystems.EventSystem.current.currentSelectedGameObject;
            Check("controller lands on the first row", selected == top.gameObject, selected != null ? selected.name : "nothing");
            Check("moves down the rows", top.FindSelectableOnDown() == rows[1] && rows[1].FindSelectableOnUp() == top);

            top.value = 1;
            Check("menu sets the reload style", Plugin.Reloading.Value == ReloadMode.Realistic);
            rows.First(r => r.name == "drdw_Fire").value = (int)VrButton.GunGrip;
            Check("menu changes a button", Bindings.Get(VrAction.Fire) == VrButton.GunGrip);
            rows.First(r => r.name == "drdw_Flashlight").value = (int)VrButton.GunGrip;
            Check("a taken button swaps", Bindings.Get(VrAction.Flashlight) == VrButton.GunGrip && Bindings.Get(VrAction.Fire) == VrButton.OtherLowerButton
                && rows.First(r => r.name == "drdw_Fire").value == (int)VrButton.OtherLowerButton);
            PictureUi(options, $"menu_{where.Replace(' ', '_')}.png");
            top.Show();
            yield return new WaitForSecondsRealtime(0.4f);
            Check("a row opens its choices", top.IsShowing);
            top.Hide();
            yield return new WaitForSecondsRealtime(0.3f);
            rows.Last().value = 1;
            Check("menu resets the buttons", Bindings.Get(VrAction.Fire) == VrButton.GunTrigger && Bindings.Get(VrAction.Flashlight) == VrButton.OtherLowerButton);
            top.value = 0;
        }

        private static void PictureUi(Component inside, string file)
        {
            var canvas = inside.GetComponentInParent<Canvas>().rootCanvas;
            var go = new GameObject("UnityVRCamera");
            var cam = go.AddComponent<Camera>();
            var rt = new RenderTexture(1600, 900, 24);
            go.transform.position = new Vector3(0, 5000, 0);
            cam.targetTexture = rt; cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = Color.black; cam.farClipPlane = 50;
            var (mode, world, distance) = (canvas.renderMode, canvas.worldCamera, canvas.planeDistance);
            canvas.renderMode = RenderMode.ScreenSpaceCamera; canvas.worldCamera = cam; canvas.planeDistance = 5;
            Canvas.ForceUpdateCanvases();
            for (int i = 0; i < 3; i++) cam.Render();
            RenderTexture.active = rt;
            var tex = new Texture2D(1600, 900, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, 1600, 900), 0, 0); tex.Apply();
            RenderTexture.active = null;
            File.WriteAllBytes(Path.Combine(outDir, file), tex.EncodeToPNG());
            canvas.renderMode = mode; canvas.worldCamera = world; canvas.planeDistance = distance;
            Destroy(go); Destroy(rt); Destroy(tex);
        }

        /// <summary>Shoots with the trigger until the gun is empty or a time limit passes.</summary>
        private static IEnumerator EmptyWithTrigger(HD_Weapon w, int leave, Action pose)
        {
            float until = Time.time + 20;
            while (w.Ammo > leave && Time.time < until)
            {
                while (!w.IsReady && Time.time < until) { pose(); yield return null; }
                yield return Press(pose, false, trigger: 1);
            }
        }

        private IEnumerator Realistic(WeaponRig rig, WeaponType type, bool withButton, Action level, Transform head)
        {
            var holder = HD_Player.Player1.WeaponHolder;
            holder.SelectWeapon(type);
            for (int i = 0; i < 10; i++) { level(); yield return null; }
            var w = holder.CurrentWeapon;
            yield return Until(() => { level(); return w.IsReady && !w.IsReloading; }, 8, type + " ready");
            w.Reload(true); rig.Clips.Reset(type);
            var clips = rig.Clips;
            Vector3 waist() => head.position - Vector3.up * 0.6f + head.right * -0.2f;
            Action pose = level;

            yield return Fire(HD_Player.Player1, w, 2, level);
            int had = w.Ammo;
            HD_Player.Player1.HandleReloading();
            Check($"{type}: the old reload does nothing", w.Ammo == had && !w.IsReloading);
            yield return Press(level, false, lower: true);
            Check($"{type}: button ejects the clip, one round stays", !clips.ClipIn(type) && w.Ammo == 1 && !rig.Model.Part("mag").gameObject.activeSelf, $"{had} -> {w.Ammo}");
            yield return EmptyWithTrigger(w, 0, level);
            Check($"{type}: last round fires and leaves it to be cocked", w.Ammo == 0 && clips.NeedsCocking(type));
            var health = HD_Player.Player1.GetComponentInChildren<HD_PlayerHealth>();
            int lives = health.HealthCurrent;
            Isolation.AllowHits = true;
            health.TakeDamage((HD_Attack)null);
            Isolation.AllowHits = false;
            Check($"{type}: being hit does not refill it", w.Ammo == 0, $"lives {lives} -> {health.HealthCurrent}");
            yield return new WaitForSeconds(1.5f);
            Check($"{type}: does not refill itself", w.Ammo == 0);

            pose = () => { level(); left.position = waist(); };
            pose(); yield return null; Set(true, grip: 1); pose(); yield return null; pose(); yield return null;
            Check($"{type}: new clip from the waist", clips.HoldingClip && w.Ammo == 0);
            Set(true); pose(); yield return null; pose(); yield return null;
            Check($"{type}: letting go drops it", !clips.HoldingClip && !clips.ClipIn(type));
            Set(true, grip: 1); pose(); yield return null; pose(); yield return null;
            for (int i = 0; i <= 20; i++)
            {
                level();
                Vector3 well = rig.transform.TransformPoint(rig.Model.Pivots["mag"]);
                left.position = Vector3.Lerp(waist(), well - Vector3.up * 0.05f, i / 20f);
                if (i == 14) Shoot(head.position, head.position + head.forward - Vector3.up * 0.35f, $"clip_{type}.png", 80);
                yield return null;
            }
            Check($"{type}: pushing it in loads the gun", clips.ClipIn(type) && w.Ammo == w.MagazineSize && !clips.HoldingClip, $"{w.Ammo}/{w.MagazineSize}");
            Set(true); level(); yield return null;
            int full = w.Ammo;
            yield return Press(level, false, trigger: 1);
            Check($"{type}: will not fire until cocked", w.Ammo == full && clips.Blocks(w));

            if (withButton) yield return Press(level, false, upper: true);
            else
            {
                Vector3 rack() => rig.transform.TransformPoint(rig.Model.Anchor("rack"));
                Action at = () => { level(); left.position = rack(); };
                at(); yield return null; Set(true, grip: 1); at(); yield return null; at(); yield return null;
                bool took = clips.PullingSlide;
                for (int i = 0; i < 10; i++) { level(); left.position = rack() - rig.transform.forward * 0.004f * i; yield return null; }
                Check($"{type}: slide can be pulled by hand", took && clips.SlidePull > 0.9f, $"{clips.SlidePull:0.00}");
                Set(true); level(); yield return null;
            }
            yield return Press(level, false, trigger: 1);
            Check($"{type}: cocked and firing again", w.Ammo < full && !clips.Blocks(w), $"{full} -> {w.Ammo}");

            // With a round still in the chamber there is no need to cock it.
            yield return Press(level, false, lower: true);
            pose = () => { level(); left.position = waist(); };
            pose(); yield return null; Set(true, grip: 1); pose(); yield return null; pose(); yield return null;
            for (int i = 0; i < 5; i++) { level(); left.position = rig.transform.TransformPoint(rig.Model.Pivots["mag"]) - Vector3.up * 0.04f; yield return null; }
            Set(true); level(); yield return null;
            Check($"{type}: no cocking when a round was left", w.Ammo == w.MagazineSize && !clips.Blocks(w));
        }

        private IEnumerator Controls(WeaponRig rig)
        {
            var player = HD_Player.Player1;
            var holder = player.WeaponHolder;
            var head = HD_PlayerCamera.GetCamera().transform;
            Vector3 flat = Vector3.ProjectOnPlane(head.forward, Vector3.up).normalized;
            Vector3 side = Vector3.Cross(Vector3.up, flat);
            Func<Vector3> grip = () => head.position + flat * 0.40f - Vector3.up * 0.18f + side * 0.12f;
            Action level = () => { Aim(grip(), flat); left.position = grip() - side * 0.5f; };

            var gunMaterial = rig.Model.Root.GetComponentInChildren<MeshRenderer>().sharedMaterial;
            Check("guns have the full material", rig.Model.HasFullMaterial, gunMaterial.shader.name + ": " + string.Join(" ", gunMaterial.shaderKeywords));
            // --- looks and sights, two pictures per version
            if (Part("looks")) foreach (WeaponType type in Enum.GetValues(typeof(WeaponType)))
            {
                holder.SelectWeapon(type);
                for (int i = 0; i < 8; i++) { level(); yield return null; }
                foreach (var version in WeaponRig.Versions[type])
                {
                    Plugin.Version[type].Value = version;
                    // The level can take control for a moment, and then the sights are off.
                    if (!WeaponRig.InPlay) yield return Until(() => { level(); return WeaponRig.InPlay; }, 30, "control back");
                    for (int i = 0; i < 8; i++) { level(); yield return null; }
                    string name = type + "_" + version;
                    Check($"shows {name}", rig.Shown == type && rig.Model.Root.activeInHierarchy
                        && rig.Model.Root.name.EndsWith(version == "standard" ? type.ToString().ToLowerInvariant() : version), rig.Model.Root.name);
                    Vector3 mid = right.position + flat * 0.09f + Vector3.up * 0.04f;
                    Shoot(mid - side * 0.62f + flat * 0.32f + Vector3.up * 0.22f, mid, $"game_{name}.png", 50);

                    // --- aiming down the sights
                    bool already = rig.Sighted;
                    Vector3 sight = rig.Model.Anchor("sight");
                    eyes = () => new[] { rig.transform.TransformPoint(sight + new Vector3(-0.064f, 0, -0.26f)), rig.transform.TransformPoint(sight + new Vector3(0, 0, -0.26f)) };
                    for (int i = 0; i < 3; i++) { level(); yield return null; }
                    Vector3 line = rig.transform.TransformPoint(sight), to = rig.SightPoint - line;
                    float off = Vector3.Cross(rig.AimRay.direction, rig.SightPoint - rig.AimRay.origin).magnitude;
                    float straight = Vector3.Cross(rig.transform.forward, rig.SightPoint - rig.AimRay.origin).magnitude;
                    bool optic = rig.Model.Anchors.ContainsKey("optic"), dot = rig.transform.Find("LaserDot").gameObject.activeSelf;
                    Check($"sights of {name}", !already &&rig.Sighted && Vector3.Angle(to, rig.transform.forward) < 0.05f && off < 0.002f && dot == optic,
                        $"sighted={rig.Sighted}, playing={WeaponRig.InPlay}, hits {off * 1000:0.0} mm from the sight point, {straight * 1000:0} mm without; {(optic ? "aiming dot" : "iron")} at {to.magnitude:0.0} m");
                    Shoot(eyes()[1], eyes()[1] + rig.transform.forward, $"ads_{name}.png", 45);
                    eyes = () => noEyes;
                    level(); yield return null;
                    if (rig.Sighted) Check($"{name} lowers again", false);
                }
                Plugin.Version[type].Value = "standard";
                level(); yield return null;
            }

            if (Only == "profile" || Only == "scripts") { level(); yield return SpeedTest.Profile(Note, head, Only == "scripts"); yield break; }
            if (Only == "speed") { level(); yield return SpeedTest.Run(Note, head); yield break; }
            if (Part("realistic"))
            {
                Plugin.Reloading.Value = ReloadMode.Realistic;
                yield return Realistic(rig, WeaponType.Pistol, false, level, head);
                yield return Realistic(rig, WeaponType.AssaultRifle, true, level, head);
                holder.SelectWeapon(WeaponType.GrenadeLauncher);
                for (int i = 0; i < 5; i++) { level(); yield return null; }
                Check("guns without a clip keep the arcade reload", !rig.Clips.Handles(holder.CurrentWeapon));
                Plugin.Reloading.Value = ReloadMode.Arcade;
            }
            if (!Part("controls")) yield break;

            // --- aim
            holder.SelectWeapon(WeaponType.Pistol);
            var pistol = holder.CurrentWeapon;
            for (int i = 0; i < 20; i++) { level(); yield return null; }
            Check("gun points where the hand does", Vector3.Angle(rig.AimRay.direction, -right.up) < 0.5f,
                $"{Vector3.Angle(rig.AimRay.direction, -right.up):0.00} deg");
            yield return Until(() => pistol.IsReady && !pistol.IsReloading, 5, "pistol ready");
            pulses.Clear(); lastShot = null;
            level(); yield return null;
            Vector3 muzzle = rig.AimRay.origin;
            player.HandleShooting();
            Check("shot leaves the muzzle", lastShot.HasValue && Vector3.Distance(lastShot.Value.origin, muzzle) < 0.01f
                && Vector3.Distance(muzzle, right.position) > 0.1f,
                lastShot.HasValue ? $"{Vector3.Distance(lastShot.Value.origin, muzzle) * 1000:0.0} mm off" : "no shot");
            Check("pistol vibration", pulses.Count > 0 && Mathf.Approximately(pulses.Last().strength, 0.65f) && !pulses.Last().left);
            Vector3 aimBefore = rig.AimRay.direction;
            level(); yield return null;
            Check("recoil does not move the aim", Vector3.Angle(aimBefore, rig.AimRay.direction) < 0.3f);

            // --- steadiness: the same shaky hand, raw and smoothed; then a fast swing
            // The game sways the camera, and the hands with it, so take the hand off the camera to see only the shake.
            var body = right.parent;
            right.SetParent(null, true);
            var rng = new System.Random(1);
            var rawDirs = new List<Vector3>(); var gunDirs = new List<Vector3>();
            float shakeStart = Time.unscaledTime;
            for (int i = 0; i < 90; i++)
            {
                var shake = Quaternion.Euler((float)rng.NextDouble() * .6f - .3f, (float)rng.NextDouble() * .6f - .3f, 0);
                Aim(grip(), Quaternion.LookRotation(flat) * shake * Vector3.forward); yield return null;
                if (i < 15) continue;
                rawDirs.Add(-right.up); gunDirs.Add(rig.AimRay.direction);
            }
            right.SetParent(body, true);
            float fps = 90 / (Time.unscaledTime - shakeStart);
            Func<List<Vector3>, Vector3> mean = d => d.Aggregate(Vector3.zero, (s, v) => s + v).normalized;
            Vector3 rawMean = mean(rawDirs), gunMean = mean(gunDirs);
            float raw = rawDirs.Average(d => Vector3.Angle(d, rawMean)), smooth = gunDirs.Average(d => Vector3.Angle(d, gunMean));
            Check("hand shake reduced", smooth < raw * 0.75f,
                $"{raw:0.000} -> {smooth:0.000} deg at {fps:0} fps; average {Vector3.Angle(rawMean, flat):0.000} deg off");
            Vector3 turned = Quaternion.Euler(0, 40, 0) * flat;
            float t0 = Time.unscaledTime;
            do { Aim(grip(), turned); yield return null; }
            while (Vector3.Angle(rig.AimRay.direction, turned) > 2f && Time.unscaledTime - t0 < 1f);
            Check("fast swing keeps up", Time.unscaledTime - t0 < 0.08f, $"{(Time.unscaledTime - t0) * 1000:0} ms to within 2 deg");

            // --- buttons
            yield return Fire(player, pistol, 1, level);
            int spent = pistol.Ammo;
            yield return Until(() => { level(); return pistol.IsReady; }, 5, "pistol ready");
            yield return Press(level, false, trigger: 1);
            Check("one pull, one shot", pistol.Ammo == spent - 1, $"{spent} -> {pistol.Ammo}");

            // --- arcade reload
            spent = pistol.Ammo;
            Action away = () => Aim(grip(), Down(75, flat));
            yield return Press(level, false, lower: true);
            Check("arcade: button on screen does nothing", pistol.Ammo == spent && !pistol.IsReloading);
            for (int i = 0; i < 20; i++) { away(); yield return null; }
            Check("arcade: off screen alone does nothing", pistol.Ammo == spent && !pistol.IsReloading);
            yield return Press(away, false, lower: true);
            yield return Until(() => { away(); return pistol.Ammo == pistol.MagazineSize; }, 3, "arcade reload");
            Check("arcade: off screen and button reloads", true, $"{spent} -> {pistol.Ammo}");
            Bindings.Set(VrAction.Reload, VrButton.GunTrigger);
            for (int i = 0; i < 20; i++) { level(); yield return null; }
            yield return Press(level, false, trigger: 1);
            spent = pistol.Ammo;
            for (int i = 0; i < 20; i++) { away(); yield return null; }
            lastShot = null;
            yield return Press(away, false, trigger: 1);
            yield return Until(() => { away(); return pistol.Ammo == pistol.MagazineSize; }, 3, "reload on the trigger");
            Check("arcade: trigger can do both", spent == pistol.MagazineSize - 1 && lastShot == null);
            Bindings.ResetAll();

            // --- changing buttons
            for (int i = 0; i < 20; i++) { level(); yield return null; }
            Bindings.Set(VrAction.Fire, VrButton.GunGrip);
            spent = pistol.Ammo;
            yield return Press(level, false, trigger: 1);
            bool old = pistol.Ammo != spent;
            yield return Press(level, false, grip: 1);
            Check("changed fire button", !old && pistol.Ammo == spent - 1);
            Bindings.ResetAll();

            // --- two hands
            holder.SelectWeapon(WeaponType.AssaultRifle);
            for (int i = 0; i < 20; i++) { level(); yield return null; }
            var fore = rig.Model.Anchor("foregrip");
            left.position = rig.transform.TransformPoint(fore); yield return null;
            Set(true, grip: 1); yield return null; yield return null;
            Check("foregrip can be held", rig.TwoHandHeld);
            Vector3 wanted = Quaternion.AngleAxis(12, Vector3.up) * flat;
            for (int i = 0; i < 60; i++)
            {
                Aim(grip(), flat);
                left.position = right.position + Quaternion.LookRotation(wanted, Vector3.up) * fore;
                yield return null;
            }
            Check("front hand steers the rifle", Vector3.Angle(rig.AimRay.direction, wanted) < 1.5f,
                $"{Vector3.Angle(rig.AimRay.direction, wanted):0.00} deg off");
            Set(true);
            for (int i = 0; i < 60; i++) { Aim(grip(), flat); yield return null; }
            Check("letting go returns to one hand", !rig.TwoHandHeld && Vector3.Angle(rig.AimRay.direction, flat) < 1f);

            // --- stick
            var before = holder.CurrentWeaponType;
            Set(false); yield return Frames(2);
            Set(false, x: 1f); yield return Frames(30);
            var after = holder.CurrentWeaponType;
            int count = Enum.GetValues(typeof(WeaponType)).Length;
            Check("stick right: next weapon, once", (int)after == ((int)before + 1) % count, $"{before} -> {after}");
            Set(false); yield return Frames(2);
            Set(false, x: -1f); yield return Frames(3);
            Check("stick left: previous weapon", holder.CurrentWeaponType == before);
            Set(false); yield return Frames(2);

            Set(false, y: 1f); yield return Frames(3);
            Check("stick up: next version", rig.Model.Root.name.EndsWith("cqb"), rig.Model.Root.name);
            Set(false); yield return Frames(2);
            Plugin.Version[before].Value = "standard";

            // --- pause, and the options inside the pause menu
            Set(true, upper: true); yield return Frames(2);
            Set(true); yield return new WaitForSecondsRealtime(1.5f);
            Check("pause button", MegaPixel.ApplicationManagement.MP_ApplicationManager.IsPaused);
            yield return Menu("pause menu");
            HD_GameManager.Resume();
            yield return new WaitForSecondsRealtime(1);

            // --- each weapon feels different
            var felt = new HashSet<string>();
            foreach (WeaponType type in Enum.GetValues(typeof(WeaponType)))
            {
                holder.SelectWeapon(type);
                var w = holder.CurrentWeapon;
                level(); yield return null;
                yield return Until(() => { level(); return w.IsReady && !w.IsReloading; }, 6, type + " ready");
                pulses.Clear();
                player.HandleShooting();
                if (pulses.Count > 0) felt.Add($"{pulses.Last().strength:0.00}/{pulses.Last().seconds:0.00}");
                level(); yield return null;
                if (type == WeaponType.Crossbow || type == WeaponType.StakeGun)
                    Check($"{type} round leaves the gun", !rig.Model.Part("round").gameObject.activeSelf);
            }
            Check("every weapon has its own vibration", felt.Count == count, string.Join(" ", felt.ToArray()));
        }

        private static IEnumerator Fire(HD_Player player, HD_Weapon weapon, int shots, Action pose)
        {
            for (int i = 0; i < shots; i++)
            {
                yield return Until(() => { pose(); return weapon.IsReady && !weapon.IsReloading; }, 5, "ready to fire");
                pose(); yield return null;
                player.HandleShooting();
            }
        }
    }
}
