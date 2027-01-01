using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace HotdVrPlus.Test
{
    /// <summary>
    /// Films what one eye sees while a scripted player works the real controls.
    /// Game time runs at exactly 60 frames a second however long a frame takes to draw.
    /// </summary>
    public partial class TestPlugin
    {
        public static bool Filming => Only != null && Only.StartsWith("film_");
        private const int Wide = 1920, High = 1080;

        /// <summary>Hands each finished frame to ffmpeg, first thing in the next one.</summary>
        [DefaultExecutionOrder(-32000)]
        private class Camcorder : MonoBehaviour
        {
            public RenderTexture Picture;
            public int Frames;
            private Process ffmpeg;
            private Texture2D copy;
            private bool drawn;

            public void Begin(string file)
            {
                copy = new Texture2D(Wide, High, TextureFormat.RGB24, false);
                ffmpeg = Process.Start(new ProcessStartInfo("ffmpeg", $"-y -loglevel error -f rawvideo -pix_fmt rgb24 -s {Wide}x{High} -r 60 -i - -vf vflip -c:v libx264 -preset veryfast -crf 12 -pix_fmt yuv420p \"{file}\"")
                    { UseShellExecute = false, RedirectStandardInput = true, CreateNoWindow = true });
            }

            private void Update()
            {
                if (!drawn) { drawn = true; return; }
                DrawMenus(1);
                VrRig.Instance.Head.Render();   // with no window Unity draws nothing by itself
                RenderTexture.active = Picture;
                copy.ReadPixels(new Rect(0, 0, Wide, High), 0, 0);
                RenderTexture.active = null;
                var bytes = copy.GetRawTextureData();
                ffmpeg.StandardInput.BaseStream.Write(bytes, 0, Wide * High * 3);
                Frames++;
            }

            public void End() { enabled = false; ffmpeg.StandardInput.Close(); ffmpeg.WaitForExit(60000); }
        }

        // ---------------------------------------------------------------- the player

        private Vector3 gunAt, gunWay, wantAt, wantWay, offAt, wantOff;
        private float quick = 12, offQuick = 11;
        private HD_Enemy prey;
        private Func<Vector3> gaze;
        private Vector3 seen = Vector3.forward;

        private static Transform Body => VrRig.Instance.transform;
        private Vector3 Place(float side, float up, float ahead) => Body.position + Body.right * side + Body.up * up + Body.forward * ahead;
        private Vector3 Local(Vector3 p) => Quaternion.Inverse(Body.rotation) * (p - Body.position);
        private Vector3 World(Vector3 p) => Body.position + Body.rotation * p;

        /// <summary>One frame: hands and head move on towards where they want to be. Kept relative to the body, which the level carries along.</summary>
        private object Tick()
        {
            float dt = Time.deltaTime, t = Time.time;
            gunAt = Vector3.Lerp(gunAt, wantAt, 1 - Mathf.Exp(-9 * dt));
            gunWay = Vector3.Slerp(gunWay, Quaternion.Inverse(Body.rotation) * wantWay, 1 - Mathf.Exp(-quick * dt)).normalized;
            offAt = Vector3.Lerp(offAt, wantOff, 1 - Mathf.Exp(-offQuick * dt));
            var shake = new Vector3(Mathf.PerlinNoise(t * 1.3f, 0) - .5f, Mathf.PerlinNoise(0, t * 1.1f) - .5f, 0) * .012f;
            Aim(World(gunAt + shake), Body.rotation * (gunWay + shake * .5f));
            left.position = World(offAt - shake); left.rotation = right.rotation;
            var head = VrRig.Instance.Head.transform;
            // The eyes go first and the gun follows. With nothing to shoot they wander over the scene.
            Vector3 look = gaze != null ? gaze() - head.localPosition
                : prey != null ? Vector3.Slerp(Vector3.forward, Quaternion.Inverse(Body.rotation) * wantWay, .9f)
                : new Vector3((Mathf.PerlinNoise(t * .35f, 5) - .5f) * .7f, (Mathf.PerlinNoise(7, t * .3f) - .55f) * .3f, 1);
            seen = Vector3.Slerp(seen, look.normalized, 1 - Mathf.Exp(-(gaze != null ? 6f : 8f) * dt));
            head.localRotation = Quaternion.Slerp(head.localRotation, Quaternion.LookRotation(seen) * Quaternion.Euler(0, 0, (Mathf.PerlinNoise(t * .5f, 3) - .5f) * 5), 1 - Mathf.Exp(-9f * dt));
            head.localPosition = new Vector3(Mathf.PerlinNoise(t * .6f, 11) - .5f, (Mathf.PerlinNoise(t * .8f, 13) - .5f) * .6f, Mathf.PerlinNoise(t * .5f, 17) - .5f) * .05f;
            if (HD_Cutscene.IsCutsceneActive) HD_Cutscene.Skip();
            return null;
        }

        private IEnumerator Ticks(float seconds) { for (float end = Time.time + seconds; Time.time < end;) yield return Tick(); }
        private void Rest() { wantAt = new Vector3(.09f, -.17f, .40f); wantOff = new Vector3(-.2f, -.45f, .25f); }

        private Vector3? Mark(HD_Enemy e, HD_Weapon w)
        {
            if (e == null || !e.isActiveAndEnabled || !e.IsAlive() || e.Health == null || e.Health.HasDied || e.Health.HitPoints == null) return null;
            Vector3 best = Vector3.zero; bool any = false; float score = float.MaxValue;
            foreach (var h in e.Health.HitPoints)
            {
                if (h == null || !h.isActiveAndEnabled || !h.TryGetComponent<Collider>(out var c) || !c.enabled) continue;
                Vector3 p = c.bounds.center, way = p - Body.position;
                if (way.magnitude > 30 || Vector3.Angle(way, Body.forward) > 40) continue;
                if (!Physics.Raycast(Body.position, way, out var hit, way.magnitude + 1, w.TargetLayer.Mask, QueryTriggerInteraction.Ignore) || hit.collider.GetComponentInParent<HD_Enemy>() != e) continue;
                if (-p.y >= score) continue;   // the highest part is the head
                score = -p.y; best = p; any = true;
            }
            return any ? best : (Vector3?)null;
        }

        private IEnumerator Demo(WeaponRig rig, float seconds)
        {
            var chance = new System.Random(4);
            float end = Time.time + seconds, next = 0;
            int shots = 0, reloads = 0;
            while (Time.time < end)
            {
                var w = WeaponRig.Current;
                Rest();
                if (!WeaponRig.InPlay || w == null) { Set(false); Set(true); wantWay = Body.forward; prey = null; yield return Tick(); continue; }
                if (w.Ammo == 0 && !w.IsReloading)
                {
                    yield return Ticks(.25f);
                    reloads++;
                    yield return rig.Clips.Handles(w) ? RealReload(rig, w) : ArcadeReload(rig, w);
                    continue;
                }
                var at = Mark(prey, w);
                if (at == null)
                {
                    prey = FindObjectsOfType<HD_Enemy>().Where(e => Mark(e, w) != null).OrderBy(e => Vector3.Distance(e.transform.position, Body.position)).FirstOrDefault();
                    if (prey == null && rig.Clips.Handles(w) && w.Ammo < w.MagazineSize * .7f) { reloads++; yield return RealReload(rig, w); continue; }   // a quiet moment
                    if (prey == null) { wantWay = Body.forward + Body.up * .02f; yield return Tick(); continue; }
                    next = Mathf.Max(next, Time.time + .18f);   // eyes first, then the gun
                    at = Mark(prey, w);
                }
                wantWay = (at.Value - rig.AimRay.origin).normalized;
                yield return Tick();
                bool auto = w.WeaponType == WeaponType.AssaultRifle;
                if (Vector3.Angle(rig.AimRay.direction, at.Value - rig.AimRay.origin) > 2f || Time.time < next || !w.IsReady || w.IsReloading) continue;
                Set(false, trigger: 1);
                yield return Ticks(auto ? .35f : .05f);
                Set(false);
                shots++;
                next = Time.time + .16f + (float)chance.NextDouble() * .22f;
            }
            Note($"     {shots} pulls of the trigger, {reloads} reloads, {rig.Shown}");
        }

        /// <summary>Opens the VR options in the game, goes down the list and changes a few, all by pointing.</summary>
        private IEnumerator Options(Camcorder film)
        {
            var head = VrRig.Instance.Head.transform;
            Vector2 at = new Vector2(UnityEngine.Screen.width * .5f, UnityEngine.Screen.height * .3f);
            var from = new Vector3(.17f, -.24f, .22f);
            void Frame(Vector2 pixel)
            {
                float t = film.Frames / 60f;
                at = Vector2.Lerp(at, pixel, .13f);
                var shake = new Vector3(Mathf.PerlinNoise(t * 1.3f, 0) - .5f, Mathf.PerlinNoise(0, t * 1.1f) - .5f, 0) * .008f;
                Vector3 to = VrPanel.Instance.WorldOf(at) + shake * .5f;
                for (int i = 0; i < 2; i++) Aim(World(from + shake), (to - (i == 0 ? World(from + shake) : WeaponRig.Instance.AimRay.origin)).normalized);
                left.position = World(new Vector3(-.2f, -.4f, .3f)); left.rotation = right.rotation;
                Vector3 look = Local(to).normalized;
                seen = Vector3.Slerp(seen, Vector3.Slerp(Vector3.forward, look, .22f), .05f);
                head.localRotation = Quaternion.LookRotation(seen);
                head.localPosition = new Vector3(Mathf.PerlinNoise(t * .6f, 11) - .5f, (Mathf.PerlinNoise(t * .8f, 13) - .5f) * .6f, Mathf.PerlinNoise(t * .5f, 17) - .5f) * .03f;
            }
            Vector2 Middle(Component item) { var box = (RectTransform)item.transform; return VrPanel.Instance.Camera.WorldToScreenPoint(box.TransformPoint(box.rect.center)); }
            Vector2 last = at;
            // An open list is gone once something in it is chosen.
            IEnumerator Go(Component item, int frames) { for (int i = 0; i < frames; i++) { if (item != null) last = Middle(item); Frame(last); yield return null; } }
            IEnumerator Click(Component item)
            {
                yield return Go(item, 42);
                Set(false, trigger: 1); yield return Go(item, 6); Set(false); yield return Go(item, 32);
            }

            yield return Ticks(1.2f);
            Set(true, upper: true); for (int i = 0; i < 6; i++) { Frame(at); yield return null; }   // the game's clock stops now
            Set(false); Set(true);
            HD_OptionsMenu options = null;
            for (int i = 0; i < 240 && (options == null || options.State != MP_Menu.MenuState.Open); i++)
            {
                Frame(at);
                options = Resources.FindObjectsOfTypeAll<HD_OptionsMenu>().FirstOrDefault(m => m.gameObject.scene.IsValid() && m.State == MP_Menu.MenuState.Open) ?? options;
                yield return null;
            }
            VrRig.Instance.Head.fieldOfView = 58;   // a little closer, to read it in a video
            Check("the off hand opens the options", options != null && options.State == MP_Menu.MenuState.Open);
            if (options == null) yield break;
            yield return Go(options, 40);
            var page = options.ChildMenus.First(m => m.name == "group_VrPlusOptions");
            Check("the VR options are open", page.State == MP_Menu.MenuState.Open);
            var rows = page.GetComponentsInChildren<MP_DropdownTMPro>();
            Note("     rows: " + string.Join(", ", rows.Select(r => r.name.Substring(5)).ToArray()));
            // Change three settings the way a player does: open the row, choose.
            foreach (var (row, choice) in new[] { (0, 1), (5, 1), (6, 2) })
            {
                yield return Click(rows[row]);
                var list = rows[row].GetComponentsInChildren<UnityEngine.UI.Toggle>().Where(x => x.isActiveAndEnabled).ToArray();
                if (choice < list.Length) yield return Click(list[choice]);
            }
            Check("the options change by pointing", Plugin.Version[WeaponType.Pistol].Value == "standard" && Plugin.Reloading.Value == ReloadMode.Realistic && Plugin.Laser.Value == LaserMode.Beam, $"{Plugin.Reloading.Value} {Plugin.Laser.Value}");
            // Down the whole list with the stick.
            for (int i = 0; i < 420; i++) { hands[false] = new HandState { Stick = new Vector2(0, i < 380 ? -.75f : 0) }; Frame(Middle(options)); yield return null; }
            Set(false);
            yield return Go(options, 60);
            Plugin.Laser.Value = LaserMode.Dot;
            Plugin.Version[WeaponType.Pistol].Value = "black";
        }

        private IEnumerator ArcadeReload(WeaponRig rig, HD_Weapon w)
        {
            // The eyes stay on the scene: off screen means away from where you look.
            gaze = () => VrRig.Instance.Head.transform.localPosition + new Vector3(0, -.05f, 1); prey = null;
            wantWay = Body.forward * .25f + Body.right * .35f - Body.up;
            wantAt = new Vector3(.2f, -.3f, .34f);
            for (float limit = Time.time + 1; !rig.PointsOffScreen() && Time.time < limit;) yield return Tick();
            Set(false, lower: true); yield return Ticks(.08f); Set(false);
            for (float limit = Time.time + 3; (w.IsReloading || w.Ammo == 0) && Time.time < limit;) yield return Tick();
            gaze = null;
            yield return Ticks(.08f);
        }

        private IEnumerator RealReload(WeaponRig rig, HD_Weapon w)
        {
            var clips = rig.Clips;
            Vector3 On(string anchor) => Local(rig.transform.TransformPoint(rig.Model.Anchor(anchor)));
            void Hold() { wantAt = new Vector3(.03f, -.12f, .42f); wantWay = Body.forward - Body.right * .8f + Body.up * .2f; }
            Hold(); quick = 7; offQuick = 7; prey = null;
            gaze = () => gunAt + new Vector3(-.03f, -.05f, .05f);
            yield return Ticks(.55f);
            Set(false, lower: true); yield return Ticks(.08f); Set(false);
            yield return Ticks(.15f);
            wantOff = new Vector3(-.2f, -.35f, .3f); yield return Ticks(.15f);
            gaze = () => Vector3.Lerp(gunAt, Local(rig.Glove.Pouch.position), .62f);   // a glance down at the belt
            wantOff = Local(rig.Glove.Pouch.position) + new Vector3(0, .05f, 0);
            for (float limit = Time.time + 1.2f; (offAt - wantOff).magnitude > .03f && Time.time < limit;) yield return Tick();
            Set(true, trigger: 1); yield return Ticks(.2f);
            gaze = () => Vector3.Lerp(gunAt, offAt, .35f);
            Vector3 centre = rig.Model.Part("mag").GetComponent<MeshFilter>().sharedMesh.bounds.center;
            Vector3 Well(float below) => Local(rig.transform.TransformPoint(rig.Model.Pivots["mag"] + centre) - rig.transform.up * below);
            for (float limit = Time.time + 1f; (offAt - Well(.2f)).magnitude > .04f && Time.time < limit;) { wantOff = Well(.2f); yield return Tick(); }
            for (float limit = Time.time + 1f; !clips.ClipIn(w.WeaponType) && Time.time < limit;) { wantOff = Well(.02f); yield return Tick(); }
            yield return Ticks(.25f);
            Set(true);
            if (clips.Blocks(w))
            {
                for (float limit = Time.time + 1f; (offAt - On("rack")).magnitude > .035f && Time.time < limit;) { wantOff = On("rack"); yield return Tick(); }
                Set(true, trigger: 1); yield return Ticks(.25f);
                Vector3 from = On("rack"), way = Quaternion.Inverse(Body.rotation) * rig.transform.forward;
                wantOff = from - way * .07f; yield return Ticks(.45f);
                Set(true); yield return Ticks(.3f);
            }
            Note($"     realistic reload: {w.Ammo}/{w.MagazineSize} cocked={!clips.Blocks(w)}");
            quick = 12; offQuick = 11; gaze = null;
        }

        /// <summary>Pictures of the glove in everything it does, from the player's eye and from the side.</summary>
        private IEnumerator GloveLook(WeaponRig rig)
        {
            var glove = rig.Glove;
            Check("there is a glove", glove != null);
            if (glove == null) yield break;
            Isolation.HoldCutscenes = false;
            Plugin.Reloading.Value = ReloadMode.Realistic;
            HandInput.Head = () => VrRig.Instance.Head.transform;
            var head = VrRig.Instance.Head.transform;
            for (float limit = Time.realtimeSinceStartup + 30; !WeaponRig.InPlay && Time.realtimeSinceStartup < limit;) { if (HD_Cutscene.IsCutsceneActive) HD_Cutscene.Skip(); yield return null; }
            var holder = HD_Player.Player1.WeaponHolder;
            foreach (var type in new[] { WeaponType.Pistol, WeaponType.AssaultRifle })
            {
                holder.SelectWeapon(type);
                Vector3 gunPlace = new Vector3(.05f, -.17f, .40f), gunDirection = new Vector3(-.45f, .1f, 1), free = new Vector3(-.17f, -.2f, .38f), offPlace = free;
                Action pose = () =>
                {
                    head.localRotation = Quaternion.Euler(14, 0, 0);
                    Aim(World(gunPlace), Body.rotation * gunDirection.normalized);
                    left.position = World(offPlace); left.rotation = right.rotation;
                };
                IEnumerator Wait(float seconds) { for (float end = Time.time + seconds; Time.time < end;) { pose(); yield return null; } }
                void Take(string name)
                {
                    pose();
                    var eye = head.position;
                    Shoot(eye, (rig.transform.position + glove.Hand.position) / 2, $"{type}_{name}_eye.png", 50);
                    Vector3 mid = (rig.transform.position * .4f + glove.Hand.position * .6f);
                    Shoot(mid + Body.right * -.42f + Body.up * .12f - Body.forward * .1f, mid, $"{type}_{name}_left.png", 45);
                    Shoot(mid + Body.right * .42f + Body.up * .1f + Body.forward * .1f, mid, $"{type}_{name}_right.png", 45);
                }
                Set(true); Set(false);
                yield return Wait(1.2f);
                var w = WeaponRig.Current;
                rig.Clips.Reset(w.WeaponType);
                Check($"{type}: the glove is shown", glove.Hand.gameObject.activeInHierarchy && glove.Doing == "free", glove.Doing);
                Take("open");
                Check($"{type}: the pouch hangs where clips are taken", glove.Pouch.gameObject.activeInHierarchy);
                Shoot(head.position, glove.Pouch.position, $"{type}_pouch_eye.png", 40);
                offPlace = Local(rig.transform.TransformPoint(rig.Model.Anchor("foregrip")));
                yield return Wait(.2f); Set(true, grip: 1); yield return Wait(.4f);
                Check($"{type}: no hand is shown on the gun", glove.Doing == "gun" && !glove.Hand.gameObject.activeInHierarchy, glove.Doing);
                Take("gun"); Set(true);
                Plugin.Reloading.Value = ReloadMode.Arcade; yield return Wait(.1f);
                Check($"{type}: no hand and no pouch with the arcade reload", !glove.Hand.gameObject.activeInHierarchy && !glove.Pouch.gameObject.activeInHierarchy);
                Plugin.Reloading.Value = ReloadMode.Realistic; yield return Wait(.1f);
                Check($"{type}: the glove is back", glove.Hand.gameObject.activeInHierarchy, glove.Doing);
                offPlace = Local(glove.Pouch.position); yield return Wait(.3f);
                Set(true, trigger: 1); yield return Wait(.1f); offPlace = free; yield return Wait(.4f);
                Check($"{type}: the glove holds a clip", glove.Doing == "clip" && Vector3.Distance(glove.Hand.position, rig.Clips.Carried.TransformPoint(Vector3.zero)) < .16f, glove.Doing);
                Take("clip"); Set(true); yield return Wait(.2f);
                w.Ammo = 0; rig.Clips.OnFired(w); w.Ammo = w.MagazineSize;
                offPlace = Local(rig.transform.TransformPoint(rig.Model.Anchor("rack"))); yield return Wait(.2f);
                Set(true, trigger: 1); yield return Wait(.4f);
                Check($"{type}: the glove holds the slide", glove.Doing == "slide" || glove.Doing == "bolt", glove.Doing);
                Take("slide");
                Vector3 before = rig.transform.InverseTransformPoint(glove.Hand.position), way = Quaternion.Inverse(Body.rotation) * rig.transform.forward;
                offPlace -= way * .06f; yield return Wait(.4f);
                float moved = before.z - rig.transform.InverseTransformPoint(glove.Hand.position).z;
                Check($"{type}: the glove goes back with the slide", moved > .012f, $"{moved * 1000:0} mm");
                Take("pulled"); Set(true); yield return Wait(.3f);
                Check($"{type}: letting go frees the glove", glove.Doing == "free", glove.Doing);
            }
        }

        private IEnumerator Film(WeaponRig rig)
        {
            if (Only == "film_glove") { yield return GloveLook(rig); yield break; }
            bool real = Only == "film_realistic";
            Isolation.HoldCutscenes = false;
            Plugin.Reloading.Value = real ? ReloadMode.Realistic : ReloadMode.Arcade;
            HandInput.Head = () => VrRig.Instance.Head.transform;
            Time.captureFramerate = 60;
            var head = VrRig.Instance.Head;
            var rt = new RenderTexture(Wide, High, 24);
            head.targetTexture = rt; head.fieldOfView = 72;
            Performance.Apply(head, Plugin.Detail.Value);
            Rest(); gunAt = wantAt; offAt = wantOff; gunWay = Vector3.forward; wantWay = Body.forward;
            yield return Ticks(.5f);
            var film = gameObject.AddComponent<Camcorder>();
            film.Picture = rt;
            film.Begin(Path.Combine(outDir, "picture.mp4"));
            yield return Tick();
            float began = Time.realtimeSinceStartup;
            var holder = HD_Player.Player1.WeaponHolder;
            if (Only == "film_options") { yield return Options(film); film.End(); Check("filmed", film.Frames > 600, film.Frames + " frames"); yield break; }
            // The four new guns in turn. Only the first two have clips, so they get longer when reloading by hand.
            foreach (var (type, seconds) in new[] { (WeaponType.Pistol, real ? 13f : 11f), (WeaponType.AssaultRifle, real ? 13f : 11f),
                (WeaponType.GrenadeLauncher, real ? 7f : 9f), (WeaponType.StakeGun, real ? 7f : 9f) })
            {
                for (float limit = Time.time + 15; !WeaponRig.InPlay && Time.time < limit;) { Rest(); Set(false); Set(true); wantWay = Body.forward; prey = null; yield return Tick(); }
                holder.SelectWeapon(type);
                yield return Ticks(.3f);
                yield return Demo(rig, seconds);
                Check($"filmed the new {type}", rig.Shown == type && rig.Model.Root.name.EndsWith("_black"), rig.Model.Root.name);
            }
            film.End();
            Check("filmed", film.Frames > 600, $"{film.Frames} frames in {Time.realtimeSinceStartup - began:0} s");
        }
    }
}
