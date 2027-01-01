using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;

namespace HotdVrPlus
{
    /// <summary>One weapon exported by blender/build_weapons.py: named moving parts, anchor points and PBR textures.</summary>
    public class WeaponModel
    {
        public GameObject Root;
        public readonly Dictionary<string, Transform> Parts = new Dictionary<string, Transform>();
        public readonly Dictionary<string, Vector3> Pivots = new Dictionary<string, Vector3>();
        public readonly Dictionary<string, Vector3> Anchors = new Dictionary<string, Vector3>();

        public Vector3 Anchor(string name) => Anchors.TryGetValue(name, out var v) ? v : Vector3.zero;
        public Transform Part(string name) => Parts.TryGetValue(name, out var t) ? t : null;

        public static WeaponModel Load(string dir, string name, Transform parent, bool changing = false)
        {
            var model = new WeaponModel { Root = new GameObject("VrPlus_" + name) };
            try
            {
                model.Root.transform.SetParent(parent, false);
                model.LoadTextures(dir, name);
                using (var r = new BinaryReader(File.OpenRead(Path.Combine(dir, name + ".hvm"))))
                {
                    if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "HVP1") throw new InvalidDataException("not a weapon file");
                    for (int i = r.ReadInt32(); i > 0; i--) { var key = ReadString(r); model.Anchors[key] = ReadVector(r); }
                    for (int i = r.ReadInt32(); i > 0; i--) model.ReadPart(r, changing);
                }
                model.UseBasic();
                return model;
            }
            catch
            {
                model.Destroy();
                throw;
            }
        }

        /// <summary>Frees the gun with its meshes and textures, which are large.</summary>
        public void Destroy()
        {
            if (Root != null)   // already gone when the game is closing
                foreach (var f in Root.GetComponentsInChildren<MeshFilter>(true)) UnityEngine.Object.Destroy(f.sharedMesh);
            foreach (var o in new UnityEngine.Object[] { baseMap, mraoMap, normalMap, material, Root })
                if (o != null) UnityEngine.Object.Destroy(o);
        }

        private void ReadPart(BinaryReader r, bool changing)
        {
            string name = ReadString(r);
            Vector3 pivot = ReadVector(r);
            int n = r.ReadInt32();
            var pos = new Vector3[n]; var nrm = new Vector3[n]; var uv = new Vector2[n];
            for (int i = 0; i < n; i++)
            {
                pos[i] = ReadVector(r); nrm[i] = ReadVector(r);
                uv[i] = new Vector2(r.ReadSingle(), r.ReadSingle());
            }
            var tris = new int[r.ReadInt32()];
            for (int i = 0; i < tris.Length; i++) tris[i] = r.ReadInt32();

            var mesh = new Mesh { name = name, indexFormat = n > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            mesh.vertices = pos; mesh.normals = nrm; mesh.uv = uv; mesh.triangles = tris;
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            mesh.UploadMeshData(!changing);

            var go = new GameObject(name);
            go.transform.SetParent(Root.transform, false);
            go.transform.localPosition = pivot;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>();
            Parts[name] = go.transform;
            Pivots[name] = pivot;
        }

        private static string ReadString(BinaryReader r) => Encoding.UTF8.GetString(r.ReadBytes(r.ReadInt32()));
        private static Vector3 ReadVector(BinaryReader r) => new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

        private static Texture2D LoadTexture(string path, bool linear)
        {
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, true, linear) { name = Path.GetFileNameWithoutExtension(path) };
            if (!tex.LoadImage(File.ReadAllBytes(path), true)) throw new InvalidDataException("bad image " + path);
            tex.anisoLevel = 8;
            tex.wrapMode = TextureWrapMode.Clamp;
            return tex;
        }

        private const string GameShader = "BaseShaders/sh_amp_Base_Opaque";
        private Material material;
        private Texture2D baseMap, mraoMap, normalMap;

        /// <summary>True while the gun uses the game's own prop shader, with metal and bumps.</summary>
        public bool HasFullMaterial => material != null && material.shader != null && material.shader.name == GameShader;

        public bool MaterialLost => material == null || material.shader == null || material.shader.name == "Hidden/InternalErrorShader";

        /// <summary>
        /// The game's props use its own shader, which is not loaded on the start screen and can be unloaded again
        /// between levels. Returns false if it is not loaded right now.
        /// </summary>
        public static bool TryUpgrade(IEnumerable<WeaponModel> models)
        {
            var donor = Resources.FindObjectsOfTypeAll<Material>().FirstOrDefault(m =>
                m.shader != null && m.shader.name == GameShader && m.shaderKeywords.Length == 0 && !m.name.StartsWith("VrPlus_"));
            if (donor == null) return false;
            foreach (var model in models.Where(m => !m.HasFullMaterial)) model.Use(model.Dress(new Material(donor)));
            Plugin.Log.LogInfo("Weapon materials now based on " + donor.name);
            return true;
        }

        /// <summary>Plain stand-in for when the game's shader is not loaded.</summary>
        public void UseBasic()
        {
            var shader = Shader.Find("HDRP/Lit");
            if (shader == null) throw new InvalidOperationException("the game's HDRP/Lit shader is not loaded");
            var mat = new Material(shader) { name = "VrPlus_" + Root.name };
            mat.SetTexture("_BaseColorMap", baseMap);
            mat.SetFloat("_Metallic", 0.3f);
            mat.SetFloat("_Smoothness", 0.45f);
            Use(mat);
        }

        private void Use(Material mat)
        {
            var old = material;
            material = mat;
            foreach (var r in Root.GetComponentsInChildren<MeshRenderer>(true)) r.sharedMaterial = mat;
            if (old != null) UnityEngine.Object.Destroy(old);
        }

        private void LoadTextures(string dir, string name)
        {
            baseMap = LoadTexture(Path.Combine(dir, name + "_base.png"), false);
            mraoMap = LoadTexture(Path.Combine(dir, name + "_mrao.png"), true);
            normalMap = LoadTexture(Path.Combine(dir, name + "_normal.png"), true);
        }

        private Material Dress(Material mat)
        {
            mat.name = "VrPlus_" + Root.name;
            mat.SetTexture("_MainTex", baseMap);
            mat.SetTexture("_BumpMap", normalMap);
            mat.SetTexture("_SpecGlossMap", mraoMap);
            foreach (var p in new[] { "_MainTex", "_BumpMap", "_SpecGlossMap" })
            {
                mat.SetTextureScale(p, Vector2.one);
                mat.SetTextureOffset(p, Vector2.zero);
            }
            mat.SetColor("_Tint", new Color(1, 1, 1, 0));
            mat.SetFloat("_Saturation", 1);
            mat.SetFloat("_Brightness", 1);
            mat.SetFloat("_NormalStrenght", 1);   // the game's spelling
            mat.SetFloat("_UseDetailNormal", 0);
            mat.SetFloat("_RoughnessGamma", 1);
            foreach (var p in new[] { "_RoughnessLowHigh", "_RoughnessMinMax", "_MetallicMinMax" })
                mat.SetVector(p, new Vector4(0, 1, 0, 0));
            return mat;
        }
    }
}