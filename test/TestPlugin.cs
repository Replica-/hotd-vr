using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using HarmonyLib;
using MegaPixel.SaveLoadSystem;
using UnityEngine;

namespace HotdVrPlus.Test
{
    /// <summary>
    /// Drives the real game with simulated hands. Only ever placed in the disposable test folder.
    /// Blocks saving, Steam and sound, so a run leaves no trace on the player's account.
    /// </summary>
    [BepInPlugin("HotdVrPlus.Test", "HotdVrPlus.Test", "0.1.0")]
    [BepInDependency(Plugin.Id)]
    public partial class TestPlugin : BaseUnityPlugin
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
            if (Only == "vr") Performance.Enabled = Environment.GetEnvironmentVariable("HOTD_TEST_PERF") != "0";
            else
            {
                VrPad.Focused = () => false;   // what is typed on this PC meanwhile is not for the test
                Plugin.StartHeadset = () => true;   // no headset, but everything else
                VrRig.Tracking = false;
                if (Only == "pad" || Filming) HandInput.Headset = () => true;   // draw as if the headset were on
                HandInput.Eyes = () => eyes();
                HandInput.Head = () => HD_PlayerCamera.GetCamera() != null ? HD_PlayerCamera.GetCamera().transform : null;
            }
            var config = Plugin.Reloading.ConfigFile;
            config.SaveOnConfigSet = false;
            foreach (var key in config.Keys) config[key].BoxedValue = config[key].DefaultValue;
            StartCoroutine(Guard(Run()));
            StartCoroutine(Watchdog());
        }

        /// <summary>Loading is sliced between frames. The game resets these, so hold them until we are in play.</summary>
        private void Update()
        {
            if (Only == "vr") return;   // as in real play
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
            static void Silent(FMOD.Studio.System __instance, ref FMOD.Studio.INITFLAGS studioflags, ref IntPtr extradriverdata)
            {
                __instance.getCoreSystem(out var core);
                core.setOutput(FMOD.OUTPUTTYPE.NOSOUND);
            }
            [HarmonyPatch(typeof(MP_MenuNavigationManager), "backToPreviousMenu"), HarmonyPrefix]
            static void Back(MP_MenuNavigationManager __instance) => Note($"     back asked: blocked={MP_SelectableNavigator.IsNavigatorBlocked}/{MP_MenuNavigationManager.IsNavigationBlocked}/{Traverse.Create(__instance).Field("isBackToPreviousBlocked").GetValue()} popup={MP_PopupManager.IsDisplaying} selected {Name(Selected)} at {__instance.CurrentlyOpenedMenu}");
            // A game that pauses by itself leaves a test waiting for ever. Say who did it.
            [HarmonyPatch(typeof(HD_GameManager), "pause"), HarmonyPostfix]
            static void Paused(bool __result) { if (__result) Note("     paused by " + string.Join(" < ", new System.Diagnostics.StackTrace().GetFrames().Skip(2).Take(6).Select(f => f.GetMethod()?.DeclaringType?.Name + "." + f.GetMethod()?.Name).ToArray())); }
            // Zombies hit whenever they like, which shakes the camera and refills the gun. Only planned hits count.
            public static bool AllowHits;
            // Clearing the first enemies starts the next cutscene, in the middle of a check.
            public static bool HoldCutscenes;
            [HarmonyPatch(typeof(HD_Cutscene), "StartCutscene"), HarmonyPrefix] static bool Later() => !HoldCutscenes;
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
            if (!ok && MP_LevelLoader.Instance != null)
                Note($"     then: play={WeaponRig.InPlay} died={HD_Player.Player1?.HealthScript?.HasDied} paused={MegaPixel.ApplicationManagement.MP_ApplicationManager.IsPaused} time x{Time.timeScale} {State()}");
        }

        private static void Finish(string why)
        {
            Note($"DONE failures={failures} {why}");
            Application.Quit(failures);
            if (Only != "vr") System.Diagnostics.Process.GetCurrentProcess().Kill();   // the headset wants a proper goodbye
        }

        private IEnumerator Watchdog()
        {
            yield return new WaitForSecondsRealtime(Only == "speed" ? 330 : Only == "vr" ? 280 : Filming ? 560 : 200);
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
            var go = new GameObject("TestCamera");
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
            if (Only == "vr") { yield return InHeadset(); yield break; }
            right = VrRig.Instance.RightHand; left = VrRig.Instance.LeftHand;

            foreach (WeaponType type in Enum.GetValues(typeof(WeaponType)))
            {
                var models = Traverse.Create(rig).Field("models").GetValue<Dictionary<WeaponType, WeaponModel>>();
                Check($"model {type}", models.ContainsKey(type) && models[type].Parts.Count >= 3
                    && models[type].Anchor("muzzle").z > 0.1f,
                    models.ContainsKey(type) ? string.Join(",", models[type].Parts.Keys.ToArray()) : "missing");
            }
            yield return EnterLevel();
            if (Only == "pad") { yield return PadInLevel(); yield break; }
            if (Filming) { yield return Film(rig); yield break; }
            yield return Controls(rig);
            MP_LevelLoader.Instance.LoadMainMenu();
            yield return null;
            yield return Progress(() => MP_LevelLoader.Instance.LevelIsFullyLoaded, 30, "back in the menu");
            yield return new WaitForSecondsRealtime(2);
            Check("guns survive leaving the level", WeaponRig.Instance == rig && !rig.Model.MaterialLost,
                rig.Model.Root.GetComponentInChildren<MeshRenderer>().sharedMaterial.shader.name);
        }

        /// <summary>On the real headset: loads the level again and again, and times real frames.</summary>
        private IEnumerator InHeadset()
        {
            var root = VrRig.Instance;
            yield return new WaitForSecondsRealtime(2);
            foreach (var node in new[] { UnityEngine.XR.XRNode.Head, UnityEngine.XR.XRNode.LeftHand, UnityEngine.XR.XRNode.RightHand })
            {
                var d = UnityEngine.XR.InputDevices.GetDeviceAtXRNode(node);
                Note($"     {node}: valid={d.isValid} name={d.name}");
            }
            Note($"     head in the room {root.Head.transform.position - root.transform.position} left {root.LeftHand.localPosition} right {root.RightHand.localPosition}");
            // SteamVR shows nothing while the headset sleeps, and then nothing here means anything.
            float wake = Time.realtimeSinceStartup + 100;
            while (UnityEngine.XR.XRSettings.eyeTextureWidth == 0 && Time.realtimeSinceStartup < wake) yield return null;
            Check("the headset is awake", UnityEngine.XR.XRSettings.eyeTextureWidth > 0);
            if (UnityEngine.XR.XRSettings.eyeTextureWidth == 0) yield break;
            yield return new WaitForSecondsRealtime(1);
            Note($"     head {root.Head.transform.position - root.transform.position} from the middle");
            Note($"SPEED headset active={UnityEngine.XR.XRSettings.isDeviceActive} device={UnityEngine.XR.XRSettings.loadedDeviceName} "
                + $"eye={UnityEngine.XR.XRSettings.eyeTextureWidth}x{UnityEngine.XR.XRSettings.eyeTextureHeight} rate={UnityEngine.XR.XRDevice.refreshRate:0} speed changes={Performance.Enabled}");
            // SteamVR keeps a picture size per game, which this copy does not get. Match the real one.
            float size = float.TryParse(Environment.GetEnvironmentVariable("HOTD_TEST_EYE"), out float want) ? want / UnityEngine.XR.XRSettings.eyeTextureWidth : 1;
            if (Performance.Enabled) Plugin.Sharpness.Value = size; else UnityEngine.XR.XRSettings.eyeTextureResolutionScale = size;
            int loads = int.TryParse(Environment.GetEnvironmentVariable("HOTD_TEST_LOADS"), out int n) ? n : 3;
            for (int i = 1; i <= loads; i++)
            {
                yield return EnterLevel();
                Note($"SPEED level load {i} ok at {Time.realtimeSinceStartup:0}s");
                if (i == 1 && loads <= 3)
                {
                    foreach (var c in Camera.allCameras) Note($"     camera {c.name} {c.pixelWidth}x{c.pixelHeight} stereo={c.stereoEnabled} target={(c.targetTexture != null ? c.targetTexture.name : "screen")} depth={c.depth}");
                    Note($"     eye picture now {UnityEngine.XR.XRSettings.eyeTextureWidth}, scale {UnityEngine.XR.XRSettings.eyeTextureResolutionScale:0.00}");
                    Note($"     head {HandInput.Head().position} looking {HandInput.Head().forward}; eyes apart {(HandInput.Eyes().Length == 2 ? Vector3.Distance(HandInput.Eyes()[0], HandInput.Eyes()[1]) * 1000 : 0):0.0} mm, scale {HandInput.Head().lossyScale.x}");
                    foreach (var detail in new[] { VrDetail.Full, VrDetail.Fast, VrDetail.Fastest })
                    {
                        if (!Performance.Enabled && detail != VrDetail.Full) continue;
                        Plugin.Detail.Value = detail;
                        yield return RealFrames($"{detail}");
                        // The window shows what the headset gets.
                        ScreenCapture.CaptureScreenshot(Path.Combine(outDir, $"headset_{detail}.png"));
                        yield return new WaitForSecondsRealtime(0.5f);
                    }
                    if (Performance.Enabled)
                    {
                        Plugin.Detail.Value = VrDetail.Fastest;
                        var rig = WeaponRig.Instance;
                        InvokeRepeating(nameof(KeepFiring), 0, .1f);
                        foreach (float sharp in new[] { 1f, .9f, .8f, .7f })
                        {
                            Plugin.Sharpness.Value = size * sharp;
                            yield return RealFrames($"Fastest while firing, sharpness {sharp:0%}");
                            Note($"     eye picture {UnityEngine.XR.XRSettings.eyeTextureWidth}, looking {HandInput.Head().forward}, left hand {root.LeftHand.localPosition}, right hand {root.RightHand.localPosition}");
                        }
                        CancelInvoke(nameof(KeepFiring));
                    }
                }
                MP_LevelLoader.Instance.LoadMainMenu();
                yield return null;
                yield return Progress(() => MP_LevelLoader.Instance.LevelIsFullyLoaded, 60, "back in the menu");
                yield return new WaitForSecondsRealtime(1);
            }
        }

        private void KeepFiring()
        {
            var rig = WeaponRig.Instance;
            if (rig != null && rig.Model != null) rig.Effects.Fire(rig.Shown, rig.Model);
        }

        /// <summary>Looks straight ahead in the level, wherever the headset lies.</summary>
        private static void LookAhead()
        {
            var head = VrRig.Instance.Head.transform;
            head.parent.localRotation = Quaternion.Inverse(head.localRotation);
            head.parent.localPosition = -(head.parent.localRotation * head.localPosition);
        }

        private static IEnumerator RealFrames(string what)
        {
            yield return new WaitForSecondsRealtime(2);
            LookAhead();
            yield return null;
            Note($"MARK {what} {DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}");
            var frames = new List<float>(); var gpu = new List<float>(); var busy = new List<double>();
            var clock = new System.Diagnostics.Stopwatch();
            var end = new WaitForEndOfFrame();
            float until = Time.realtimeSinceStartup + 6;
            while (Time.realtimeSinceStartup < until)
            {
                clock.Restart();
                yield return end;
                busy.Add(clock.Elapsed.TotalMilliseconds);
                yield return null;
                frames.Add(Time.unscaledDeltaTime * 1000);
                if (UnityEngine.XR.XRStats.TryGetGPUTimeLastFrame(out float g)) gpu.Add(g);
            }
            frames.Sort(); busy.Sort(); gpu.Sort();
            Note($"SPEED {what}: {1000 / frames.Average():0} fps, frame {frames.Average():0.0} ms (middle {frames[frames.Count / 2]:0.0}, slowest 5% over {frames[frames.Count * 95 / 100]:0.0}, worst {frames.Last():0.0}); "
                + $"main thread busy {busy[busy.Count / 2]:0.0} ms; graphics card {(gpu.Count > 0 ? gpu[gpu.Count / 2].ToString("0.0") + " ms" : "unknown")}; vsync={QualitySettings.vSyncCount}");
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
            if (Only == "title") { yield return new WaitForSecondsRealtime(2); yield return Title(); Finish(""); }
            if (Only == "pad") { yield return new WaitForSecondsRealtime(3); yield return PadInMenu(); yield return PointInMenu(); }
            MP_LevelLoader.Instance.LoadGameplayLevel(0);
            yield return Until(() => !MP_LevelLoader.Instance.LevelIsFullyLoaded, 20, "level load started");
            float end = Time.realtimeSinceStartup + 120, said = 0, since = 0;
            // There can be a gap of a few seconds between two opening cutscenes, so wait until play has lasted longer than that.
            while (since == 0 || Time.realtimeSinceStartup - since < 5)
            {
                if (!WeaponRig.InPlay) since = 0; else if (since == 0) since = Time.realtimeSinceStartup;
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
                if (Only != "pad" && HD_Cutscene.IsCutsceneActive) HD_Cutscene.Skip();
                if (Only == "pad" && HD_Cutscene.IsCutsceneActive && !seenCutscene) { seenCutscene = true; yield return SkipWithB(); }
                yield return null;
            }
            Time.timeScale = 1f;
            Isolation.HoldCutscenes = Only != "vr";
            Note($"     in play at {Time.realtimeSinceStartup:0.0}s");
            HD_SaveDataHandler.PlayerPersistentData.UnlockAllWeapons();   // memory only: saving is blocked
        }

        private static bool seenCutscene;

        /// <summary>One short press of B, at normal speed and as early as possible, ends the opening cutscene well before its end.</summary>
        private IEnumerator SkipWithB()
        {
            Time.timeScale = 1f;
            var current = Traverse.Create(typeof(HD_Cutscene)).Field("current");
            var scene = current.GetValue<HD_Cutscene>();
            float length = scene.Duration, began = Time.time;
            yield return new WaitForSecondsRealtime(0.5f);
            HeadView("view_cutscene.png");
            Note($"     cutscene {scene.name}, {length:0.0} s, may be skipped: {HD_Cutscene.CanSkip()}");
            Set(false, lower: true); yield return new WaitForSecondsRealtime(0.1f); Set(false);
            yield return new WaitForSecondsRealtime(1.5f);
            HeadView("view_skip.png");
            var hint = Traverse.Create(FindObjectOfType<HD_CutsceneUI>()).Field("skipHint").GetValue<TMPro.TMP_Text>();
            Note($"     hint \"{hint.text}\" showing={hint.gameObject.activeInHierarchy}");
            Check("the cutscene plays on without B", HD_Cutscene.IsCutsceneActive && current.GetValue<HD_Cutscene>() == scene);
            Set(false, upper: true); yield return new WaitForSecondsRealtime(0.1f); Set(false);
            float limit = Time.realtimeSinceStartup + 40;
            while (HD_Cutscene.IsCutsceneActive && current.GetValue<HD_Cutscene>() == scene && Time.realtimeSinceStartup < limit) yield return null;
            Check("B skips a cutscene", Time.time - began < length - 3, $"over after {Time.time - began:0.0} of {length:0.0} s");
            yield return new WaitForSecondsRealtime(1);
            Check("B does not open the options as well", !MegaPixel.ApplicationManagement.MP_ApplicationManager.IsPaused);
        }

        private static void Screen(string file)
        {
            var cam = VrPanel.Instance.Camera;
            DrawMenus();
            Picture(cam.targetTexture, file);
        }

        /// <summary>With no window nothing draws by itself, and menus skip every other frame.</summary>
        private static void DrawMenus(int times = 3)
        {
            var cam = VrPanel.Instance.Camera;
            if (cam.TryGetComponent<UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData>(out var data)) data.fullscreenPassthrough = false;
            for (int i = 0; i < times; i++) cam.Render();
        }

        /// <summary>What one eye would see, drawn by the real headset camera.</summary>
        private static void HeadView(string file)
        {
            DrawMenus();
            var head = VrRig.Instance.Head;
            var rt = new RenderTexture(1280, 1280, 24);
            float fov = head.fieldOfView;
            head.fieldOfView = 100; head.targetTexture = rt;
            Performance.Apply(head, Plugin.Detail.Value);
            int drawn = VrOverlay.Drawn;
            for (int i = 0; i < 4; i++) head.Render();
            var shader = VrPanel.Instance.GetComponentInChildren<MeshRenderer>(true).sharedMaterial.shader;
            Note($"     {file}: overlay works={VrOverlay.Works} drawn={VrOverlay.Drawn - drawn} shader={shader.name} supported={shader.isSupported} layers={head.GetComponent<UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData>().volumeLayerMask.value}");
            Check($"the menus reach the headset in {file}", !VrOverlay.Works || VrOverlay.Drawn > drawn);
            Picture(rt, file);
            head.targetTexture = null; head.fieldOfView = fov;
            Destroy(rt);
        }

        private static GameObject Selected => UnityEngine.EventSystems.EventSystem.current != null ? UnityEngine.EventSystems.EventSystem.current.currentSelectedGameObject : null;
        private static string Name(GameObject go) => go != null ? go.name : "nothing";

        private static IEnumerator Tap(bool isLeft, float y = 0, bool lower = false, bool upper = false)
        {
            Set(isLeft, y: y, lower: lower, upper: upper);
            yield return new WaitForSecondsRealtime(0.1f);
            Set(isLeft);
            yield return new WaitForSecondsRealtime(0.6f);
        }

        /// <summary>Left alone, the game fades its main menu away for a film. In VR that must never lock the menu, whatever the film does.</summary>
        private static IEnumerator Title()
        {
            var movie = FindObjectOfType<HD_MainMenuMovieController>();
            var t = Traverse.Create(movie);
            var film = t.Field("mainMenuVideoController").GetValue<MP_VideoPlayerController>();
            var player = t.Field("videoPlayer").GetValue<UnityEngine.Video.VideoPlayer>();
            var title = t.Field("pressAnyKeyDisplay").GetValue<HD_PressAnyKeyDisplay>();
            var again = t.Field("simplePressAnyKeyDisplay").GetValue<HD_SimplePressAnyKeyDisplay>();
            var menu = t.Field("mainMenu").GetValue<MP_Menu>();
            var group = t.Field("mainMenuCanvasGroup").GetValue<CanvasGroup>();
            Func<string> how = () => $"started={title.AlreadyFinalized} menu={menu.State} hidden={t.Field("menuHidden").GetValue<bool>()} alpha={group.alpha:0.00} pressStart={again.IsVisible} "
                + $"film={(film.CurrentVideoClip != null ? film.CurrentVideoClip.name : "none")} playing={film.IsPlaying} changing={t.Field("imageTransition").GetValue() != null} selected={Name(Selected)}";
            Func<bool> usable = () => menu.State == MP_Menu.MenuState.Open && group.alpha > 0.95f && !again.IsVisible && Selected != null;
            Note("     " + how());
            for (int i = 0; i < 12 && !title.AlreadyFinalized; i++) { yield return Tap(false, lower: true); Note("     " + how()); }
            Check("a button starts from the title", title.AlreadyFinalized, how());
            for (int i = 0; i < 12; i++) { yield return new WaitForSecondsRealtime(2); Note($"     left alone {i * 2 + 2} s: {how()}"); }
            Check("the menu stays when left alone", usable(), how());
            Screen("screen_title.png");
            yield return Tap(false, lower: false, upper: true);
            yield return new WaitForSecondsRealtime(3);
            Check("the menu is there after a button", usable(), how());
            // The tutorial film is next and never starts. The game then waits for it before it listens to any button.
            t.Method("setVideo", false).GetValue();
            yield return new WaitForSecondsRealtime(0.4f);
            player.enabled = false;
            film.PlayClip(t.Field("tutorialClip").GetValue<UnityEngine.Video.VideoClip>());
            yield return new WaitForSecondsRealtime(7);
            Note("     tutorial film: " + how());
            for (int i = 0; i < 4; i++) { yield return Tap(true, y: -1); yield return new WaitForSecondsRealtime(2); Note("     film stuck: " + how()); }
            var was = Selected;
            yield return Tap(true, y: -1);
            Check("a stuck film does not lock the menu", usable() && Selected != was, how());
        }

        /// <summary>The controllers work the menus with no gamepad and no gamepad driver.</summary>
        private static IEnumerator PadInMenu()
        {
            foreach (var stick in Rewired.ReInput.controllers.Joysticks) Note($"     connected to this PC: {stick.name} ({stick.hardwareName})");
            Check("gamepad layout found", VrPad.KnownActions > 20, $"{VrPad.KnownActions} actions");
            foreach (var line in VrPad.Describe()) Note("     " + line);
            Check("hints show gamepad buttons", MegaPixel.ApplicationManagement.MP_ApplicationManager.CurrentInputDevice == InputDevice.Xbox);
            // The title waits for any button.
            Func<bool> open = () => Selected != null && Selected.name.StartsWith("btn_")
                && Resources.FindObjectsOfTypeAll<MP_Menu>().Any(m => m.gameObject.scene.IsValid() && m.name == "canvas_MainMenu" && m.State == MP_Menu.MenuState.Open);
            for (int i = 0; i < 12 && !open(); i++) { yield return Tap(false, lower: true); yield return new WaitForSecondsRealtime(1); }
            Check("A starts from the title", open(), Name(Selected));
            yield return Tap(true, y: -1);
            var first = Selected;
            yield return Tap(true, y: -1);
            var second = Selected;
            yield return Tap(true, y: 1);
            Check("left stick moves through the menu", first != null && second != null && first != second && Selected == first, $"{Name(first)} > {Name(second)} > {Name(Selected)}");
            var panel = VrPanel.Instance;
            Check("menus are drawn on the big screen", panel.Camera.cullingMask != 0 && Resources.FindObjectsOfTypeAll<Canvas>()
                .Where(c => c.isRootCanvas && c.gameObject.scene.IsValid() && c.renderMode != RenderMode.WorldSpace).All(c => c.worldCamera == panel.Camera));
            // Opens the statistics, which is a screen of its own whichever item came first.
            for (int i = 0; i < 6 && Name(Selected) != "btn_Statistics"; i++) yield return Tap(true, y: -1);
            var before = Resources.FindObjectsOfTypeAll<MP_Menu>().Where(m => m.gameObject.scene.IsValid() && m.State == MP_Menu.MenuState.Open).ToList();
            yield return Tap(false, lower: true);
            yield return new WaitForSecondsRealtime(1);
            var after = Resources.FindObjectsOfTypeAll<MP_Menu>().Where(m => m.gameObject.scene.IsValid() && m.State == MP_Menu.MenuState.Open).ToList();
            Check("A opens the chosen item", !before.SequenceEqual(after), $"{string.Join(",", before.Select(m => m.name).ToArray())} > {string.Join(",", after.Select(m => m.name).ToArray())}");
            Screen("screen_opened.png");
            yield return Tap(false, lower: true);   // closes the welcome message of a first visit
            yield return new WaitForSecondsRealtime(1);
            yield return Tap(false, upper: true);
            yield return new WaitForSecondsRealtime(1.5f);
            Screen("screen_menu.png"); HeadView("view_menu.png");
            var back = Resources.FindObjectsOfTypeAll<MP_Menu>().Where(m => m.gameObject.scene.IsValid() && m.State == MP_Menu.MenuState.Open).ToList();
            Check("B goes back", back.SequenceEqual(before), string.Join(",", back.Select(m => m.name).ToArray()));
        }

        /// <summary>Aims the gun hand at the middle of a menu item.</summary>
        private void AimAt(Component item)
        {
            if (item == null) return;   // an open list is gone once something in it is chosen
            var box = (RectTransform)item.transform;
            Vector2 pixel = VrPanel.Instance.Camera.WorldToScreenPoint(box.TransformPoint(box.rect.center));
            Vector3 from = VrRig.Instance.transform.TransformPoint(new Vector3(0.2f, -0.3f, 0.2f));
            for (int i = 0; i < 2; i++)   // the shot starts at the muzzle, a bit away from the hand
            {
                Vector3 to = VrPanel.Instance.WorldOf(pixel);
                Aim(from, (to - (i == 0 ? from : WeaponRig.Instance.AimRay.origin)).normalized);
            }
        }

        private IEnumerator PointAt(Component item, bool pull)
        {
            for (int i = 0; i < 40; i++) { AimAt(item); yield return null; }
            if (!pull) yield break;
            Set(false, trigger: 1);
            // A real finger pulls the gun off a little.
            for (int i = 0; i < 6; i++) { AimAt(item); right.Rotate(0.4f, 0, 0, Space.Self); yield return null; }
            Set(false);
            for (int i = 0; i < 6; i++) { AimAt(item); yield return null; }
            yield return new WaitForSecondsRealtime(0.8f);
        }

        /// <summary>Through the options with nothing but the gun and its trigger.</summary>
        private IEnumerator PointInMenu()
        {
            var main = Resources.FindObjectsOfTypeAll<MP_Menu>().First(m => m.gameObject.scene.IsValid() && m.name == "canvas_MainMenu");
            var buttons = main.GetComponentsInChildren<MP_Button>().Where(b => b.isActiveAndEnabled && b.name.StartsWith("btn_")).ToList();
            Note("     main menu: " + string.Join(",", buttons.Select(b => b.name).ToArray()));
            var button = buttons.First(b => b.name.Contains("Option") || b.name.Contains("Setting"));
            var other = buttons.First(b => b.name == "btn_NewGame");
            yield return PointAt(other, false);
            var first = Selected;
            yield return PointAt(button, false);
            Check("pointing chooses a menu item", first == other.gameObject && Selected == button.gameObject, $"{Name(first)} > {Name(Selected)}");
            HeadView("view_pointer.png");
            yield return PointAt(button, true);
            yield return new WaitForSecondsRealtime(1);
            var options = Resources.FindObjectsOfTypeAll<HD_OptionsMenu>().First(m => m.gameObject.scene.IsValid() && m.NavigationManager != null);
            Check("the trigger opens it", options.State == MP_Menu.MenuState.Open);
            var tab = options.GetComponentsInChildren<MP_Button>(true).First(b => b.name == "btn_VrPlus");
            var page = options.ChildMenus.First(m => m.name == "group_VrPlusOptions");
            yield return PointAt(tab, true);
            Check("the VR tab opens by pointing", page.State == MP_Menu.MenuState.Open);
            if (page.State != MP_Menu.MenuState.Open) { Screen("screen_vr.png"); yield break; }
            var row = page.GetComponentsInChildren<MP_DropdownTMPro>().First(r => r.name == "drdw_Reload");
            yield return PointAt(row, true);
            Check("a VR row opens by pointing", row.IsShowing);
            var choice = row.GetComponentsInChildren<UnityEngine.UI.Toggle>().Where(t => t.isActiveAndEnabled).ElementAtOrDefault(1);
            Check("its choices are there", choice != null);
            if (choice != null) { yield return PointAt(choice, false); Screen("screen_vr.png"); HeadView("view_vr.png"); yield return PointAt(choice, true); }
            Check("a choice is made by pointing", Plugin.Reloading.Value == ReloadMode.Realistic && !row.IsShowing, $"{Plugin.Reloading.Value}");
            var scroll = page.GetComponentInChildren<UnityEngine.UI.ScrollRect>();
            float top = scroll.verticalNormalizedPosition;
            hands[false] = new HandState { Stick = new Vector2(0, -1) };
            for (int i = 0; i < 60; i++) { AimAt(row); yield return null; }
            yield return new WaitForSecondsRealtime(0.5f);
            Set(false);
            Check("the right stick scrolls the list", scroll.verticalNormalizedPosition < top - 0.02f, $"{top:0.00} > {scroll.verticalNormalizedPosition:0.00}");
            Plugin.Reloading.Value = ReloadMode.Arcade;

            // The same place again without pointing: stick and buttons only.
            right.localPosition = Vector3.zero; right.localRotation = Quaternion.identity;
            foreach (var m in options.ChildMenus) if (m.State == MP_Menu.MenuState.Open && m != page) Note("     also open: " + m.name);
            yield return Tap(false, upper: true); yield return new WaitForSecondsRealtime(1);
            if (options.State != MP_Menu.MenuState.Open) { yield return Tap(false, lower: true); yield return new WaitForSecondsRealtime(1); }
            for (int i = 0; i < 8 && page.State != MP_Menu.MenuState.Open; i++)
            {
                Set(false, grip: 1); yield return new WaitForSecondsRealtime(0.1f);
                Set(false); yield return new WaitForSecondsRealtime(0.6f);
                Note($"     grip {i + 1}: {string.Join(",", options.ChildMenus.Where(m => m.State == MP_Menu.MenuState.Open).Select(m => m.name).ToArray())} selected {Name(Selected)}");
            }
            Check("the VR tab opens with the right grip", page.State == MP_Menu.MenuState.Open);
        }

        private IEnumerator PadInLevel()
        {
            var rig = VrRig.Instance;
            Transform head = rig.Head.transform;
            var shake = FindObjectOfType<HD_CameraShake>();
            Plugin.SteadyCamera.Value = true;
            shake.StartShake();
            Check("a steady camera does not shake", !shake.IsShaking);
            Plugin.SteadyCamera.Value = false;
            shake.StartShake();
            Check("without it the game shakes as before", shake.IsShaking);
            yield return new WaitForSecondsRealtime(2);
            Check("the view follows the game's camera", rig.Game == HD_PlayerCamera.GetCamera() && Vector3.Distance(rig.transform.position, rig.Game.transform.position) < 0.01f, rig.Game.name);
            Check("only the headset draws the level", Camera.allCameras.Where(c => c != rig.Head && c.targetTexture == null)
                .All(c => c.TryGetComponent<UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData>(out var d) && d.fullscreenPassthrough), string.Join(",", Camera.allCameras.Select(c => c.name).ToArray()));
            HD_SaveDataHandler.OnGameplaySettingsChanged.Invoke();
            var crosshairs = Resources.FindObjectsOfTypeAll<HD_Crosshair>().Where(c => c.gameObject.scene.IsValid()).Select(c => Traverse.Create(c).Field("crosshairCanvas").GetValue<Canvas>()).ToArray();
            Check("the flat game's crosshair is hidden", crosshairs.Length > 0 && crosshairs.All(c => !c.enabled), $"{crosshairs.Length} crosshairs");
            Check("no terrain shadows", Resources.FindObjectsOfTypeAll<Terrain>().Where(g => g.gameObject.scene.IsValid()).All(g => g.shadowCastingMode == UnityEngine.Rendering.ShadowCastingMode.Off),
                $"{Resources.FindObjectsOfTypeAll<Terrain>().Count(g => g.gameObject.scene.IsValid())} terrains");
            Aim(head.position + head.forward * 0.45f + head.right * 0.15f - head.up * 0.15f, head.forward);
            yield return Frames(3);
            HeadView("view_level.png");

            Plugin.LeftHanded.Value = true;
            yield return Frames(3);
            Check("the gun changes hands", WeaponRig.Instance.transform.parent == left && WeaponRig.Instance.transform.localPosition.magnitude < 0.5f);
            left.position = head.position + head.forward * 0.45f; left.rotation = right.rotation;
            yield return Frames(3);
            int had = WeaponRig.Current.Ammo;
            Set(true, trigger: 1); yield return Frames(3); Set(true); yield return Frames(3);
            Check("the left trigger fires", WeaponRig.Current.Ammo == had - 1, $"{had} > {WeaponRig.Current.Ammo}");
            Plugin.LeftHanded.Value = false;
            yield return Frames(3);

            // Losing every life brings up the continue screen, which has its own buttons.
            var player = HD_Player.Player1;
            Isolation.AllowHits = true;
            float end = Time.realtimeSinceStartup + 20;
            var health = FindObjectsOfType<HD_PlayerHealth>().First();
            while (!player.CanBeRevived() && Time.realtimeSinceStartup < end)
            {
                health.TakeDamage(null, 1, true);
                yield return new WaitForSecondsRealtime(0.2f);
            }
            Isolation.AllowHits = false;
            Note($"     can be revived: {player.CanBeRevived()}");
            if (!player.CanBeRevived()) { Check("continue screen", false, "never came up"); yield break; }
            yield return new WaitForSecondsRealtime(1.5f);
            Screen("screen_continue.png"); HeadView("view_continue.png");
            yield return Tap(false, lower: true);
            if (player.CanBeRevived()) { Note("     A did not continue; trying X"); yield return Tap(true, lower: true); }
            yield return new WaitForSecondsRealtime(1);
            Check("a button continues the game", !player.CanBeRevived());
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
            var setups = Traverse.Create(options.GetComponentInChildren<MP_TabButtonsHighlighter>(true)).Field("buttons").GetValue<MP_TabButtonsHighlighter.ButtonSetup[]>();
            foreach (var other in setups)
            {
                other.Button.Select();
                UnityEngine.EventSystems.ExecuteEvents.Execute(other.Button.gameObject,
                    new UnityEngine.EventSystems.BaseEventData(UnityEngine.EventSystems.EventSystem.current), UnityEngine.EventSystems.ExecuteEvents.submitHandler);
                yield return new WaitForSecondsRealtime(0.8f);
                PictureUi(options, $"menu_tab_{other.Button.name}.png");
            }
            var dark = options.GetComponentsInChildren<UnityEngine.UI.Selectable>(true).Where(s => s.colors.normalColor.r > 0.1f && s.colors.normalColor.r < 0.75f && Mathf.Abs(s.colors.normalColor.r - s.colors.normalColor.g) < 0.02f).ToArray();
            Check($"no dim rows in the {where}", dark.Length == 0, string.Join(",", dark.Select(s => s.name).ToArray()));
            tab.Select();
            UnityEngine.EventSystems.ExecuteEvents.Execute(tab.gameObject,
                new UnityEngine.EventSystems.BaseEventData(UnityEngine.EventSystems.EventSystem.current), UnityEngine.EventSystems.ExecuteEvents.submitHandler);
            yield return new WaitForSecondsRealtime(1);
            var page = options.ChildMenus.First(m => m.name == "group_VrPlusOptions");
            var rows = page.GetComponentsInChildren<MP_DropdownTMPro>();
            Note($"     pointing at {Traverse.Create(VrPointer.Instance).Field("position").GetValue()}, over a menu: {UnityEngine.EventSystems.EventSystem.current.IsPointerOverGameObject()}, selected {Name(Selected)}");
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
            Check("menu changes the gun", top.name == "drdw_Pistol" && Plugin.Version[WeaponType.Pistol].Value == WeaponRig.Versions[WeaponType.Pistol][1]);
            top.value = 0;
            rows.First(r => r.name == "drdw_Reload").value = 1;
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
            var go = new GameObject("TestCamera");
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

            if (withButton)
            {
                level(); hands[true] = new HandState { StickClick = true }; yield return null; level(); yield return null;
                Set(true); level(); yield return null;
            }
            else
            {
                Vector3 rack() => rig.transform.TransformPoint(rig.Model.Anchor("rack"));
                Action at = () => { level(); left.position = rack(); };
                at(); yield return null; Set(true, grip: 1); at(); yield return null; at(); yield return null;
                bool took = clips.PullingSlide;
                Transform moving = rig.Model.Part("slide") ?? rig.Model.Part("bolt");
                float pivot = rig.Model.Pivots[rig.Model.Part("slide") != null ? "slide" : "bolt"].z, furthest = -1, front = 1;
                for (int i = 0; i < 12; i++) { level(); left.position = rack(); yield return null; front = moving.localPosition.z - pivot; }
                for (int i = 0; i < 20; i++) { level(); left.position = rack() - rig.transform.forward * 0.002f * i; yield return null; furthest = moving.localPosition.z - pivot; }
                Check($"{type}: slide can be pulled by hand", took && clips.SlidePull > 0.9f, $"{clips.SlidePull:0.00}");
                Check($"{type}: the slide moves with the hand", front - furthest > 0.015f, $"{front * 1000:0} > {furthest * 1000:0} mm");
                Check($"{type}: it is not cocked before the slide goes forward", clips.NeedsCocking(type));
                Check($"{type}: the slide is heard going back", GunSound.Played.LastOrDefault()?.EndsWith("_back") == true, string.Join(" ", GunSound.Played.ToArray()));
                Set(true); level(); yield return null;
            }
            yield return Press(level, false, trigger: 1);
            Check($"{type}: cocked and firing again", w.Ammo < full && !clips.Blocks(w), $"{full} -> {w.Ammo}");

            Check($"{type}: heard: out, taken, in and forward", new[] { "eject", "take", "insert", "forward" }.All(n => GunSound.Played.Any(f => f.EndsWith("_" + n))), string.Join(" ", GunSound.Played.ToArray()));

            // A clip taken with the trigger while the old one is still in goes in from 11.5 cm, as soon as the old one is out.
            pose = () => { level(); left.position = waist(); };
            pose(); yield return null; Set(true, trigger: 1); pose(); yield return null; pose(); yield return null;
            Check($"{type}: the trigger takes a clip while one is still in", clips.HoldingClip && clips.ClipIn(type));
            Vector3 centre = rig.Model.Part("mag").GetComponent<MeshFilter>().sharedMesh.bounds.center;
            Action beside = () => { level(); left.position = rig.transform.TransformPoint(rig.Model.Pivots["mag"] + centre) - rig.transform.up * 0.115f * rig.transform.lossyScale.y; };
            for (int i = 0; i < 4; i++) { beside(); yield return null; }
            bool waited = clips.HoldingClip && w.Ammo < w.MagazineSize;
            Set(false, lower: true); beside(); yield return null; beside(); yield return null; Set(false);
            for (int i = 0; i < 3; i++) { beside(); yield return null; }
            Check($"{type}: it snaps in once the old one is out", waited && !clips.HoldingClip && clips.ClipIn(type) && w.Ammo == w.MagazineSize, $"{w.Ammo}/{w.MagazineSize}");
            Set(true); level(); yield return null;

            if (!withButton)
            {
                // Already squeezing the trigger when the hand comes near the slide from 15 cm off.
                yield return EmptyWithTrigger(w, 0, level);
                yield return Press(level, false, lower: true);
                pose(); yield return null; Set(true, trigger: 1); pose(); yield return null; pose(); yield return null;
                for (int i = 0; i < 4; i++) { beside(); yield return null; }
                Check($"{type}: loading does not grab the slide by itself", clips.ClipIn(type) && !clips.PullingSlide && clips.Blocks(w));
                pose(); yield return null; pose(); yield return null;
                Vector3 off() => rig.transform.TransformPoint(rig.Model.Anchor("rack")) + rig.transform.up * 0.15f * rig.transform.lossyScale.y;
                for (int i = 0; i < 3; i++) { level(); left.position = off(); yield return null; }
                Check($"{type}: a closed hand takes the slide from 15 cm", clips.PullingSlide);
                for (int i = 0; i < 20; i++) { level(); left.position = off() - rig.transform.forward * 0.002f * i; yield return null; }
                for (int i = 0; i < 20; i++) { level(); left.position = off() - rig.transform.forward * 0.002f * (19 - i); yield return null; }
                Check($"{type}: back and forward cocks it", !clips.Blocks(w) && w.Ammo == w.MagazineSize);
                Set(true); level(); yield return null;
            }

            // With a round still in the chamber there is no need to cock it.
            yield return Press(level, false, lower: true);
            pose = () => { level(); left.position = waist(); };
            pose(); yield return null; Set(true, grip: 1); pose(); yield return null; pose(); yield return null;
            for (int i = 0; i < 5; i++) { level(); left.position = rig.transform.TransformPoint(rig.Model.Pivots["mag"]) - Vector3.up * 0.04f; yield return null; }
            Set(true); level(); yield return null;
            Check($"{type}: no cocking when a round was left", w.Ammo == w.MagazineSize && !clips.Blocks(w));
        }

        /// <summary>The muzzle flash on every gun, from the side and as the shooter sees it, and the empty shells.</summary>
        private IEnumerator EffectsLook(WeaponRig rig, HD_Player player, HD_WeaponHolder holder, Action level, Vector3 side, Vector3 flat)
        {
            foreach (WeaponType type in Enum.GetValues(typeof(WeaponType)))
            {
                holder.SelectWeapon(type);
                for (int i = 0; i < 8; i++) { level(); yield return null; }
                if (!WeaponRig.InPlay) yield return Until(() => { level(); return WeaponRig.InPlay; }, 30, "control back");
                var gun = WeaponRig.Current;
                yield return Until(() => { level(); return gun.Ammo > 0 && gun.IsReady; }, 5, "ready to fire");
                bool ours = rig.Effects.Replaces(type), brass = type == WeaponType.Pistol || type == WeaponType.AssaultRifle;
                Check($"{type}: its own flash", ours == (type != WeaponType.Crossbow));
                Time.timeScale = .05f;   // slow motion, to catch each step
                int had = gun.Ammo;
                Set(false, trigger: 1); level(); yield return null; level(); yield return null;
                Check($"{type}: fires with a flash", gun.Ammo == had - 1 && rig.Effects.FlashOn == ours, $"{had} > {gun.Ammo}, flash {rig.Effects.FlashOn}");
                Set(false);
                Vector3 mid = rig.transform.TransformPoint(rig.Model.Anchor("muzzle"));
                for (int shot = 0; shot < 3 && ours; shot++)
                {
                    float until = Time.time + .018f;
                    Shoot(mid - side * .75f + flat * .1f + Vector3.up * .2f, mid - flat * .02f, $"fx_{type}_side{shot}.png", 60);
                    if (shot == 1) Shoot(player_Eye(), mid + flat * .3f, $"fx_{type}_eyes.png", 70);
                    while (Time.time < until) { level(); yield return null; }
                }
                Time.timeScale = 1;
                for (float t = Time.time + .12f; Time.time < t;) { level(); yield return null; }
                Check($"{type}: the flash is over", !rig.Effects.FlashOn);
                if (brass) Check($"{type}: throws out a shell", rig.Effects.ShellsFlying == 1, $"{rig.Effects.ShellsFlying}");
                Vector3 port = rig.transform.TransformPoint(rig.Model.Anchor("eject"));
                if (brass) Shoot(port + side * .5f + flat * .35f + Vector3.up * .1f, port + side * .1f, $"fx_{type}_shell.png", 45);
                if (type == WeaponType.GrenadeLauncher)
                {
                    player.HandleReloading();
                    Note($"     launcher {gun.Ammo}/{gun.MagazineSize} reloading={gun.IsReloading} takes {gun.ReloadTime}");
                    for (int i = 0; i < 6; i++) { level(); yield return null; }
                    Check("GrenadeLauncher: drops its empties on reload", rig.Effects.ShellsFlying >= 1, $"{rig.Effects.ShellsFlying}");
                    Shoot(port + side * .5f + flat * .35f + Vector3.up * .1f, port - Vector3.up * .1f, "fx_GrenadeLauncher_shell.png", 45);
                }
                for (float t = Time.time + 2f; Time.time < t;) { level(); yield return null; }
                Check($"{type}: shells are cleared away", rig.Effects.ShellsFlying == 0, $"{rig.Effects.ShellsFlying}");
            }
        }

        private static Vector3 player_Eye() => HD_PlayerCamera.GetCamera().transform.position;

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
                    // Right in front of the muzzle a shot goes straight on purpose.
                    bool touching = to.magnitude <= (rig.Model.Anchor("muzzle").z - sight.z) * rig.transform.lossyScale.z + 0.3f;
                    bool optic = rig.Model.Anchors.ContainsKey("optic"), dot = rig.transform.Find("LaserDot").gameObject.activeSelf;
                    Check($"sights of {name}", !already &&rig.Sighted && Vector3.Angle(to, rig.transform.forward) < 0.05f && (touching ? Mathf.Abs(off - straight) < 0.002f : off < 0.002f) && dot == optic,
                        $"sighted={rig.Sighted}, playing={WeaponRig.InPlay}, hits {off * 1000:0.0} mm from the sight point, {straight * 1000:0} mm without; {(optic ? "aiming dot" : "iron")} at {to.magnitude:0.0} m");
                    Shoot(eyes()[1], eyes()[1] + rig.transform.forward, $"ads_{name}.png", 45);
                    eyes = () => noEyes;
                    level(); yield return null;
                    if (rig.Sighted) Check($"{name} lowers again", false);
                }
                Plugin.Version[type].Value = WeaponRig.Versions[type][0];
                level(); yield return null;
            }

            if (Part("effects")) yield return EffectsLook(rig, player, holder, level, side, flat);

            if (Only == "body")
            {
                int mask = HD_PlayerCamera.GetCamera().cullingMask;
                foreach (var r in FindObjectsOfType<Renderer>().Where(r => r.enabled && (mask & (1 << r.gameObject.layer)) == 0))
                {
                    var path = r.name; for (var p = r.transform.parent; p != null; p = p.parent) path = p.name + "/" + path;
                    Note($"SPEED hidden from the game's camera: {path} layer {LayerMask.LayerToName(r.gameObject.layer)} size {r.bounds.size} material {(r.sharedMaterial != null ? r.sharedMaterial.name + " / " + r.sharedMaterial.shader.name : "none")} {Vector3.Distance(r.bounds.center, head.position):0.0} m away");
                }
                yield break;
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
            Check("stick up: next version", rig.Model.Root.name.EndsWith(WeaponRig.Versions[before][1] == "standard" ? "rifle" : WeaponRig.Versions[before][1]), rig.Model.Root.name);
            Set(false); yield return Frames(2);
            Plugin.Version[before].Value = WeaponRig.Versions[before][0];

            // --- pause, and the options inside the pause menu
            Func<bool> paused = () => MegaPixel.ApplicationManagement.MP_ApplicationManager.IsPaused;
            Func<bool> inOptions = () => MP_MenuNavigationManager.GetOpenedMenu() != null && MP_MenuNavigationManager.GetOpenedMenu().GetPathToRoot().Any(m => m is HD_OptionsMenu && m.State == MP_Menu.MenuState.Open);
            Check("typing in another window does not reach the game", Rewired.ReInput.controllers.Keyboard.enabled == VrPad.Focused() && Rewired.ReInput.controllers.Mouse.enabled == VrPad.Focused(), $"focused={VrPad.Focused()}");
            Set(false, upper: true); yield return new WaitForSecondsRealtime(1.5f);
            Check("B pauses and opens the options", paused() && inOptions(), $"{MP_MenuNavigationManager.GetOpenedMenu()}");
            Set(false); yield return new WaitForSecondsRealtime(1);
            Check("letting go of B keeps them open", paused() && inOptions(), $"{MP_MenuNavigationManager.GetOpenedMenu()}");
            yield return Tap(false, upper: true); yield return new WaitForSecondsRealtime(1);
            Check("B again goes back to the pause menu", paused() && MP_MenuNavigationManager.IsMainMenuOpened(), $"{MP_MenuNavigationManager.GetOpenedMenu()}");
            yield return Tap(false, upper: true); yield return new WaitForSecondsRealtime(1);
            Check("and then to the game", !paused());
            Set(true, upper: true); yield return new WaitForSecondsRealtime(1.5f);
            Func<bool> onVr = () => inOptions() && MP_MenuNavigationManager.GetOpenedMenu().GetPathToRoot().Any(m => m.name == "group_VrPlusOptions" && m.State == MP_Menu.MenuState.Open);
            Check("the other hand's upper button opens the VR options", paused() && onVr(), $"{MP_MenuNavigationManager.GetOpenedMenu()}");
            Set(true); yield return new WaitForSecondsRealtime(1);
            Check("letting go of it keeps them open", paused() && onVr(), $"{MP_MenuNavigationManager.GetOpenedMenu()}");
            yield return Tap(false, upper: true); yield return new WaitForSecondsRealtime(1);
            yield return Tap(false, upper: true); yield return new WaitForSecondsRealtime(1);
            Check("B twice goes back to the game from there", !paused(), $"{MP_MenuNavigationManager.GetOpenedMenu()}");
            HD_GameManager.Pause(); yield return new WaitForSecondsRealtime(1.5f);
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
