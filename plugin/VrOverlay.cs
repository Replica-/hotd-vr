using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace HotdVrPlus
{
    /// <summary>
    /// Draws the big screen and the pointer into the headset picture after the game has graded the colours of the scene.
    /// Menus have their final colours already; graded again, grey text on black all but disappears.
    /// </summary>
    public class VrOverlay : CustomPass
    {
        private class Item { public Func<bool> On; public Mesh Mesh; public Transform At; public Material Material; }

        /// <summary>False if the game's graphics settings do not allow this. Things then have to draw themselves.</summary>
        public static bool Works { get; private set; }
        private static readonly List<Item> items = new List<Item>();
        private static CustomPassVolume volume;

        /// <summary>A camera only runs passes that are on a layer it takes its scene settings from. Returns the layers it needs.</summary>
        public static LayerMask Join(LayerMask mask)
        {
            if (volume == null) return mask;
            int layer = 0;
            while (layer < 31 && (mask.value & (1 << layer)) == 0) layer++;
            if (mask.value == 0) layer = 0;
            if (volume.gameObject.layer != layer) volume.gameObject.layer = layer;
            return mask.value | (1 << layer);
        }

        public static void Create(GameObject owner)
        {
            items.Clear();
            Works = GraphicsSettings.currentRenderPipeline is HDRenderPipelineAsset asset && asset.currentPlatformRenderPipelineSettings.supportCustomPass;
            if (!Works) { Plugin.Log.LogWarning("Menus are drawn as part of the scene, so they are darker."); return; }
            var go = new GameObject("VrOverlay");
            go.transform.SetParent(owner.transform, false);
            volume = go.AddComponent<CustomPassVolume>();
            volume.isGlobal = true;
            volume.injectionPoint = CustomPassInjectionPoint.AfterPostProcess;
            volume.customPasses.Add(new VrOverlay { name = "VR menus", targetColorBuffer = TargetBuffer.Camera, targetDepthBuffer = TargetBuffer.None });
        }

        /// <summary>Drawn in the order they are added.</summary>
        public static void Add(Mesh mesh, Transform at, Material material, Func<bool> on) =>
            items.Add(new Item { Mesh = mesh, At = at, Material = material, On = on });

        /// <summary>A square like Unity's own, but white.</summary>
        public static Mesh Square()
        {
            var m = new Mesh { name = "VrSquare" };
            m.vertices = new[] { new Vector3(-.5f, -.5f), new Vector3(.5f, -.5f), new Vector3(-.5f, .5f), new Vector3(.5f, .5f) };
            m.uv = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1), new Vector2(1, 1) };
            m.colors = new[] { Color.white, Color.white, Color.white, Color.white };
            m.triangles = new[] { 0, 2, 1, 2, 3, 1 };
            return m;
        }

        /// <summary>How often it has drawn, for the tests.</summary>
        public static int Drawn { get; private set; }

        protected override void Execute(CustomPassContext ctx)
        {
            if (VrRig.Instance == null || ctx.hdCamera.camera != VrRig.Instance.Head) return;
            foreach (var i in items)
                if (i.At != null && i.Mesh != null && i.On()) ctx.cmd.DrawMesh(i.Mesh, i.At.localToWorldMatrix, i.Material, 0, 0);
            Drawn++;
        }
    }
}
