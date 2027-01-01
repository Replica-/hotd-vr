using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

namespace HotdVrPlus
{
    /// <summary>The muzzle flash on the gun, and the empty shells it throws out. Both are made in Blender, see blender/muzzle_flash.py and shells.py.</summary>
    public class ShotEffects
    {
        private class Flash
        {
            public string File;
            public float Length;
            public Material Side, Front;
        }

        // The crossbow has no powder and keeps the game's own effect.
        private readonly Dictionary<WeaponType, Flash> flashes = new Dictionary<WeaponType, Flash>
        {
            [WeaponType.Pistol] = new Flash { File = "pistol", Length = .24f },
            [WeaponType.AssaultRifle] = new Flash { File = "rifle", Length = .42f },
            [WeaponType.GrenadeLauncher] = new Flash { File = "launcher", Length = .52f },
            [WeaponType.StakeGun] = new Flash { File = "gas", Length = .30f },
        };
        private static readonly Dictionary<WeaponType, string> Brass = new Dictionary<WeaponType, string>
        {
            [WeaponType.Pistol] = "shell_pistol", [WeaponType.AssaultRifle] = "shell_assaultrifle", [WeaponType.GrenadeLauncher] = "shell_grenadelauncher",
        };

        private const int Steps = 4, Kinds = 2, SidePlanes = 3, Pool = 12;
        private const float Seconds = .066f, Brightness = 2.2f, ShellSeconds = 1.6f;

        private class Shell
        {
            public Transform Body;
            public Vector3 Speed, Spin;
            public float Left;
            public bool Landed;
        }

        private readonly Transform gun;
        private readonly Transform flash;
        private readonly Mesh[] meshes = new Mesh[2];   // side planes, front plane
        private readonly MeshRenderer[] renderers = new MeshRenderer[2];
        private readonly Color[] sideColours = new Color[SidePlanes * 4], frontColours = new Color[4];
        private readonly Dictionary<WeaponType, WeaponModel> shells = new Dictionary<WeaponType, WeaponModel>();
        private readonly Dictionary<WeaponType, Shell[]> pools = new Dictionary<WeaponType, Shell[]>();
        private readonly GameObject world;
        private float age = 1f, length;
        private int kind, step = -1, spent;

        public IEnumerable<WeaponModel> Models => shells.Values;

        // Read by the tests.
        public bool FlashOn => renderers[0] != null && renderers[0].enabled;
        public int ShellsFlying { get; private set; }

        public ShotEffects(string dir, Transform gun)
        {
            this.gun = gun;
            flash = new GameObject("VrPlusFlash").transform;
            flash.SetParent(gun, false);
            world = new GameObject("VrPlusShells");
            UnityEngine.Object.DontDestroyOnLoad(world);

            var shader = Shader.Find("Sprites/Default");
            foreach (var type in new List<WeaponType>(flashes.Keys))
            {
                var f = flashes[type];
                try
                {
                    if (shader == null) throw new InvalidOperationException("the shader is not loaded");
                    f.Side = Picture(shader, Path.Combine(dir, $"flash_{f.File}_side.png"));
                    f.Front = Picture(shader, Path.Combine(dir, $"flash_{f.File}_front.png"));
                }
                catch (Exception e) { flashes.Remove(type); Plugin.Log.LogWarning($"No muzzle flash for {type}, keeping the game's: {e.Message}"); }
            }
            for (int i = 0; i < 2; i++) MakePlanes(i);

            foreach (var pair in Brass)
                try { AddShells(pair.Key, WeaponModel.Load(dir, pair.Value, world.transform)); }
                catch (Exception e) { Plugin.Log.LogWarning($"No empty shells for {pair.Key}: {e.Message}"); }
        }

        public void Destroy()
        {
            foreach (var f in flashes.Values)
                foreach (var m in new[] { f.Side, f.Front }) { UnityEngine.Object.Destroy(m.mainTexture); UnityEngine.Object.Destroy(m); }
            foreach (var m in meshes) UnityEngine.Object.Destroy(m);
            foreach (var s in shells.Values) s.Destroy();
            UnityEngine.Object.Destroy(world);
        }

        /// <summary>True if this gun has a flash here, so the game's own one is left out.</summary>
        public bool Replaces(WeaponType type) => flashes.ContainsKey(type);

        // ---------------------------------------------------------------- flash

        private static Material Picture(Shader shader, string file)
        {
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, true, false) { name = Path.GetFileNameWithoutExtension(file) };
            if (!tex.LoadImage(File.ReadAllBytes(file), true)) throw new InvalidDataException("bad image " + file);
            tex.wrapMode = TextureWrapMode.Clamp;
            return new Material(shader) { name = "VrPlus_Flash", mainTexture = tex, renderQueue = (int)RenderQueue.Transparent };
        }

        /// <summary>Three planes crossed along the barrel, and one across it for the shooter. In parts of the flash's length.</summary>
        private void MakePlanes(int which)
        {
            var points = new List<Vector3>(); var tris = new List<int>();
            for (int k = 0; k < (which == 0 ? SidePlanes : 1); k++)
            {
                int at = points.Count;
                if (which == 0)
                {
                    Vector3 up = Quaternion.Euler(0, 0, 180f / SidePlanes * k) * Vector3.up * .35f;
                    points.AddRange(new[] { -up + Vector3.back * .2f, -up + Vector3.forward * 1.2f, up + Vector3.forward * 1.2f, up + Vector3.back * .2f });
                }
                else
                {
                    const float h = .45f, z = .05f;
                    points.AddRange(new[] { new Vector3(-h, -h, z), new Vector3(h, -h, z), new Vector3(h, h, z), new Vector3(-h, h, z) });
                }
                tris.AddRange(new[] { at, at + 1, at + 2, at, at + 2, at + 3 });
            }
            var mesh = meshes[which] = new Mesh { name = "VrPlusFlash" };
            mesh.MarkDynamic();
            mesh.SetVertices(points);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
            var go = new GameObject(which == 0 ? "Side" : "Front");
            go.transform.SetParent(flash, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = renderers[which] = go.AddComponent<MeshRenderer>();
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            r.enabled = false;
        }

        public void Fire(WeaponType type, WeaponModel model)
        {
            if (Plugin.MuzzleFlash.Value && flashes.TryGetValue(type, out var f))
            {
                flash.localPosition = model.Anchor("muzzle");
                flash.localRotation = Quaternion.Euler(0, 0, UnityEngine.Random.Range(0f, 360f));
                length = f.Length * UnityEngine.Random.Range(.9f, 1.12f);
                flash.localScale = Vector3.one * length;
                kind = UnityEngine.Random.Range(0, Kinds);
                renderers[0].sharedMaterial = f.Side;
                renderers[1].sharedMaterial = f.Front;
                age = 0;
                step = -1;
                renderers[0].enabled = renderers[1].enabled = true;
            }
            // The launcher keeps its empties in the drum until it is reloaded.
            if (type == WeaponType.GrenadeLauncher) spent++;
            else Throw(type, model, new Vector3(UnityEngine.Random.Range(1.3f, 2.1f), UnityEngine.Random.Range(1.0f, 1.7f), UnityEngine.Random.Range(-.6f, -.1f)));
        }

        /// <summary>The empties fall out of the drum.</summary>
        public void Reload(WeaponType type, WeaponModel model)
        {
            if (type != WeaponType.GrenadeLauncher) return;
            int empties = Mathf.Min(spent, 6);
            spent = 0;
            for (int i = 0; i < empties; i++)
            {
                Vector3 round = Quaternion.Euler(0, 0, 60f * i) * Vector3.up * .03f;
                Throw(type, model, round * 8f + new Vector3(.25f, -.2f, -.35f), round);
            }
        }

        public void Hide()
        {
            age = 1f;
            renderers[0].enabled = renderers[1].enabled = false;
        }

        public void Update(Vector3 head, int ground)
        {
            Fly(ground);
            if (!FlashOn) return;
            if (age >= Seconds) { Hide(); return; }
            int now = Mathf.Min((int)(age / Seconds * Steps), Steps - 1);
            if (now != step)
            {
                step = now;
                // A row for each kind of flash with the first at the top, a column for each step.
                float x = step / (float)Steps, y = (Kinds - 1 - kind) / (float)Kinds, w = 1f / Steps, h = 1f / Kinds;
                var uv = new[] { new Vector2(x, y), new Vector2(x + w, y), new Vector2(x + w, y + h), new Vector2(x, y + h) };
                var sides = new Vector2[SidePlanes * 4];
                for (int i = 0; i < sides.Length; i++) sides[i] = uv[i % 4];
                meshes[0].uv = sides;
                meshes[1].uv = uv;
            }
            // A plane seen from its edge is only a line, so it fades out there and the others take over.
            Vector3 to = (flash.InverseTransformPoint(head) - Vector3.forward * .3f).normalized;
            for (int k = 0; k < SidePlanes; k++)
            {
                Vector3 normal = Quaternion.Euler(0, 0, 180f / SidePlanes * k) * Vector3.right;
                Shade(sideColours, k * 4, Mathf.Clamp01((Mathf.Abs(Vector3.Dot(normal, to)) - .12f) * 1.6f));
            }
            Shade(frontColours, 0, Mathf.Clamp01((Mathf.Abs(to.z) - .2f) * 1.5f));
            meshes[0].colors = sideColours;
            meshes[1].colors = frontColours;
            age += Time.deltaTime;
        }

        private static void Shade(Color[] colours, int from, float seen)
        {
            // Brighter than white, so the middle burns out like real fire.
            var c = new Color(Brightness, Brightness, Brightness, seen);
            for (int i = 0; i < 4; i++) colours[from + i] = c;
        }

        // ---------------------------------------------------------------- shells

        private void AddShells(WeaponType type, WeaponModel model)
        {
            shells[type] = model;
            var first = model.Part("shell");
            var pool = new Shell[type == WeaponType.GrenadeLauncher ? 6 : Pool];
            for (int i = 0; i < pool.Length; i++)
            {
                var t = i == 0 ? first : UnityEngine.Object.Instantiate(first.gameObject, model.Root.transform).transform;
                t.GetComponent<MeshRenderer>().shadowCastingMode = ShadowCastingMode.Off;
                t.gameObject.SetActive(false);
                pool[i] = new Shell { Body = t };
            }
            pools[type] = pool;
        }

        private void Throw(WeaponType type, WeaponModel model, Vector3 speed, Vector3 beside = default)
        {
            if (!pools.TryGetValue(type, out var pool)) return;
            var shell = pool[0];
            foreach (var s in pool) if (s.Left < shell.Left) shell = s;   // a free one, or else the oldest
            float size = gun.lossyScale.y;
            shell.Body.position = gun.TransformPoint(model.Anchor("eject") + beside);
            shell.Body.rotation = gun.rotation;
            shell.Body.localScale = Vector3.one * size;
            shell.Speed = gun.TransformVector(speed);
            shell.Spin = UnityEngine.Random.onUnitSphere * 300f + gun.up * UnityEngine.Random.Range(500f, 1100f);
            shell.Left = ShellSeconds;
            shell.Landed = false;
            shell.Body.gameObject.SetActive(true);
        }

        private void Fly(int ground)
        {
            float dt = Time.deltaTime;
            ShellsFlying = 0;
            if (dt <= 0) return;
            foreach (var pool in pools.Values)
                foreach (var s in pool)
                {
                    if (s.Left <= 0) continue;
                    s.Left -= dt;
                    if (s.Left <= 0) { s.Body.gameObject.SetActive(false); continue; }
                    ShellsFlying++;
                    if (s.Landed) continue;
                    s.Speed += Physics.gravity * dt;
                    Vector3 move = s.Speed * dt;
                    if (Physics.Raycast(s.Body.position, move, out var hit, move.magnitude + .006f, ground, QueryTriggerInteraction.Ignore))
                    {
                        s.Body.position = hit.point + hit.normal * .006f;
                        s.Speed = Vector3.Reflect(s.Speed, hit.normal) * .35f;
                        s.Spin *= .5f;
                        s.Landed = hit.normal.y > .7f && s.Speed.magnitude < .6f;
                        if (s.Landed) s.Body.rotation = Quaternion.LookRotation(Vector3.ProjectOnPlane(s.Body.forward, hit.normal), hit.normal);
                    }
                    else
                    {
                        s.Body.position += move;
                        s.Body.rotation = Quaternion.AngleAxis(s.Spin.magnitude * dt, s.Spin) * s.Body.rotation;
                    }
                }
        }
    }
}
