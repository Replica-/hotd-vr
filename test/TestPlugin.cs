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
        private Transform right, left;

        private void Awake()
        {
            outDir = Environment.GetEnvironmentVariable("HOTD_TEST_OUT");
            if (string.IsNullOrEmpty(outDir)) { Destroy(this); return; }
            new Harmony("HotdVrPlus.Test").PatchAll(typeof(Isolation));
            Application.runInBackground = true;
            HandInput.Read = isLeft => hands[isLeft];
            HandInput.Pulse = (isLeft, s, t) => pulses.Add((isLeft, s, t));
            StartCoroutine(Guard(Run()));
            StartCoroutine(Watchdog());
        }

        /// <summary>Loading is sliced between frames. The game resets these, so hold them until we are in play.</summary>
        private void Update()
        {
            if (WeaponRig.InPlay) { Application.targetFrameRate = 90; return; }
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
            yield return new WaitForSecondsRealtime(150);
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

        private static void Set(bool isLeft, float trigger = 0, float grip = 0, float x = 0, float y = 0) =>
            hands[isLeft] = new HandState { Trigger = trigger, Grip = grip, Stick = new Vector2(x, y) };

        /// <summary>Poses the gun hand so that the gun points along dir. The mod's guns point along the hand's -up.</summary>
        private void Aim(Vector3 position, Vector3 dir)
        {
            right.position = position;
            right.rotation = Quaternion.LookRotation(dir, Mathf.Abs(dir.y) > 0.98f ? Vector3.forward : Vector3.up)
                             * Quaternion.Inverse(Quaternion.Euler(90, 0, 0));
        }

        private static Vector3 Down(float degrees, Vector3 flat) =>
            (flat * Mathf.Cos(degrees * Mathf.Deg2Rad) + Vector3.down * Mathf.Sin(degrees * Mathf.Deg2Rad)).normalized;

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
            yield return Progress(() => MP_LevelLoader.Instance.LevelIsFullyLoaded, 25, "main menu");
            var active = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
            Note($"     scene={active} loaded={MP_LevelLoader.Instance.LevelIsFullyLoaded} current={MP_LevelLoader.Instance.CurrentLevel}");

            MP_LevelLoader.Instance.LoadGameplayLevel(0);
            yield return Until(() => !MP_LevelLoader.Instance.LevelIsFullyLoaded, 20, "level load started");
            float end = Time.realtimeSinceStartup + 50, said = 0;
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

        private IEnumerator Controls(WeaponRig rig)
        {
            var player = HD_Player.Player1;
            var holder = player.WeaponHolder;
            var head = HD_PlayerCamera.GetCamera().transform;
            Vector3 flat = Vector3.ProjectOnPlane(head.forward, Vector3.up).normalized;
            Vector3 side = Vector3.Cross(Vector3.up, flat);
            Func<Vector3> grip = () => head.position + flat * 0.40f - Vector3.up * 0.18f + side * 0.12f;
            Action level = () => { Aim(grip(), flat); left.position = grip() - side * 0.5f; };

            File.WriteAllLines(Path.Combine(outDir, "materials.txt"), Resources.FindObjectsOfTypeAll<Material>()
                .Where(m => m.shader != null)
                .GroupBy(m => $"{m.shader.name} | id={(m.HasProperty("_MaterialID") ? m.GetFloat("_MaterialID") : -1)} | {string.Join(" ", m.shaderKeywords)}")
                .OrderByDescending(g => g.Count()).Select(g => $"{g.Count()}x {g.Key} | e.g. {g.First().name}").ToArray());
            var dump = new List<string>();
            foreach (var o in new[] { "BaseShaders/sh_amp_Base_Opaque", "BaseShaders/sh_Base_Opaque" })
                foreach (var m in Resources.FindObjectsOfTypeAll<Material>().Where(m => m.shader != null && m.shader.name == o).OrderBy(m => m.shaderKeywords.Length).Take(3))
                {
                    dump.Add($"== {m.name} | {m.shader.name} | {string.Join(" ", m.shaderKeywords)}");
                    for (int i = 0; i < m.shader.GetPropertyCount(); i++)
                    {
                        string p = m.shader.GetPropertyName(i);
                        var kind = m.shader.GetPropertyType(i);
                        string v = kind == UnityEngine.Rendering.ShaderPropertyType.Texture ? (m.GetTexture(p) != null ? m.GetTexture(p).name : "none")
                            : kind == UnityEngine.Rendering.ShaderPropertyType.Color ? m.GetColor(p).ToString()
                            : kind == UnityEngine.Rendering.ShaderPropertyType.Vector ? m.GetVector(p).ToString() : m.GetFloat(p).ToString();
                        dump.Add($"  {p} [{m.shader.GetPropertyDescription(i)}] {kind} = {v}");
                    }
                }
            File.WriteAllLines(Path.Combine(outDir, "shader.txt"), dump.ToArray());
            var gunMaterial = rig.Model.Root.GetComponentInChildren<MeshRenderer>().sharedMaterial;
            Check("guns have the full material", rig.Model.HasFullMaterial, gunMaterial.shader.name + ": " + string.Join(" ", gunMaterial.shaderKeywords));
            // --- looks, one picture per weapon
            foreach (WeaponType type in Enum.GetValues(typeof(WeaponType)))
            {
                holder.SelectWeapon(type);
                for (int i = 0; i < 8; i++) { level(); yield return null; }
                Check($"shows {type}", rig.Shown == type && rig.Model.Root.activeInHierarchy);
                Vector3 mid = right.position + flat * 0.09f + Vector3.up * 0.04f;
                Shoot(mid - side * 0.62f + flat * 0.32f + Vector3.up * 0.22f, mid, $"game_{type}.png", 50);
                Shoot(head.position, head.position + flat * 2f - Vector3.up * 0.25f, $"eye_{type}.png", 75);
            }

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
            float raw = 0, smooth = 0;
            var rng = new System.Random(1);
            for (int i = 0; i < 90; i++)
            {
                var shake = Quaternion.Euler((float)rng.NextDouble() * .6f - .3f, (float)rng.NextDouble() * .6f - .3f, 0);
                Aim(grip(), shake * flat); yield return null;
                if (i < 15) continue;
                raw += Vector3.Angle(-right.up, flat); smooth += Vector3.Angle(rig.AimRay.direction, flat);
            }
            Check("hand shake reduced", smooth < raw * 0.75f, $"{raw / 75:0.000} -> {smooth / 75:0.000} deg");
            Vector3 turned = Quaternion.Euler(0, 40, 0) * flat;
            float t0 = Time.unscaledTime;
            do { Aim(grip(), turned); yield return null; }
            while (Vector3.Angle(rig.AimRay.direction, turned) > 2f && Time.unscaledTime - t0 < 1f);
            Check("fast swing keeps up", Time.unscaledTime - t0 < 0.08f, $"{(Time.unscaledTime - t0) * 1000:0} ms to within 2 deg");

            // --- reload by pointing down
            yield return Fire(player, pistol, 2, level);
            int spent = pistol.Ammo;
            float until = Time.time + 0.5f;
            while (Time.time < until) { Aim(grip(), Down(40, flat)); yield return null; }
            Check("aiming low does not reload", pistol.Ammo == spent && !pistol.IsReloading, $"{pistol.Ammo}/{pistol.MagazineSize}");
            until = Time.time + 2.5f;
            while (Time.time < until && pistol.Ammo < pistol.MagazineSize) { Aim(grip(), Down(75, flat)); yield return null; }
            Check("pointing at the floor reloads", pistol.Ammo == pistol.MagazineSize, $"{spent} -> {pistol.Ammo}");

            // --- reload with the other hand
            yield return Fire(player, pistol, 2, level);
            spent = pistol.Ammo;
            level(); left.position = rig.transform.TransformPoint(rig.Model.Anchor("mag")); Set(true, grip: 0); yield return null;
            Set(true, grip: 1);
            until = Time.time + 2.5f;
            while (Time.time < until && pistol.Ammo < pistol.MagazineSize) { Aim(grip(), flat); yield return null; }
            Check("hand to magazine reloads", pistol.Ammo == pistol.MagazineSize, $"{spent} -> {pistol.Ammo}");
            Set(true); yield return null;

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
