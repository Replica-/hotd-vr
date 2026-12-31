using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Experimental.Rendering.RenderGraphModule;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace HotdVrPlus
{
    /// <summary>
    /// Shadows are the same for both eyes, but the game's renderer draws all of them again for the second one.
    /// This keeps the first eye's shadow maps when the second eye asks for exactly the same ones.
    /// </summary>
    public static class SharedShadows
    {
        private struct Request { public Matrix4x4 View, Projection; public Rect Place; }
        private class Drawn { public int Frame = -1; public readonly List<Request> Requests = new List<Request>(); }

        public static bool Enabled = true;
        /// <summary>Counted for the tests.</summary>
        public static int Kept, Redrawn;
        public static string Why = "";

        private static readonly System.Type Atlas = AccessTools.TypeByName("UnityEngine.Rendering.HighDefinition.HDShadowAtlas");
        private static readonly System.Type One = AccessTools.TypeByName("UnityEngine.Rendering.HighDefinition.HDShadowRequest");
        private static readonly AccessTools.FieldRef<object, RTHandle> Texture = AccessTools.FieldRefAccess<RTHandle>(Atlas, "m_Atlas");
        private static readonly AccessTools.FieldRef<object, bool> IsCache = AccessTools.FieldRefAccess<bool>(Atlas, "m_IsACacheForShadows");
        private static readonly AccessTools.FieldRef<object, Matrix4x4> View = AccessTools.FieldRefAccess<Matrix4x4>(One, "view");
        private static readonly AccessTools.FieldRef<object, Matrix4x4> Projection = AccessTools.FieldRefAccess<Matrix4x4>(One, "projection");
        private static readonly AccessTools.FieldRef<object, Rect> Place = AccessTools.FieldRefAccess<Rect>(One, "dynamicAtlasViewport");
        private static readonly AccessTools.FieldRef<object, bool> Mixed = AccessTools.FieldRefAccess<bool>(One, "isMixedCached");
        private static readonly FieldInfo Requests = AccessTools.Field(Atlas, "m_ShadowRequests"), Blur = AccessTools.Field(Atlas, "m_BlurAlgorithm");

        private static readonly Dictionary<object, Drawn> atlases = new Dictionary<object, Drawn>();
        private static readonly List<Request> wanted = new List<Request>();
        private static Matrix4x4 toWorld;

        public static void Patch(Harmony harmony)
        {
            var manager = AccessTools.TypeByName("UnityEngine.Rendering.HighDefinition.HDShadowManager");
            harmony.Patch(AccessTools.FirstMethod(manager, m => m.Name == "RenderShadows" && m.GetParameters()[0].ParameterType == typeof(RenderGraph)),
                new HarmonyMethod(typeof(SharedShadows), nameof(BeforeEye)));
            harmony.Patch(AccessTools.FirstMethod(Atlas, m => m.Name == "RenderShadows" && m.GetParameters()[0].ParameterType == typeof(RenderGraph)),
                new HarmonyMethod(typeof(SharedShadows), nameof(BeforeAtlas)));
        }

        private static void BeforeEye(HDCamera hdCamera) => toWorld = Matrix4x4.Translate(-EyePosition(hdCamera));

        private static Vector3 EyePosition(HDCamera eye) => eye.mainViewConstants.worldSpaceCameraPos;

        private static bool BeforeAtlas(object __instance, RenderGraph renderGraph, ref TextureHandle result)
        {
            if (!Enabled || IsCache(__instance)) return true;
            var requests = (IList)Requests.GetValue(__instance);
            if (requests.Count == 0) return true;
            if (!atlases.TryGetValue(__instance, out var drawn)) atlases[__instance] = drawn = new Drawn();

            wanted.Clear();
            bool simple = (int)Blur.GetValue(__instance) == 0;
            for (int i = 0; i < requests.Count; i++)
            {
                object r = requests[i];
                simple &= !Mixed(r);
                // The renderer measures from the eye, so take that out again before comparing.
                wanted.Add(new Request { View = View(r) * toWorld, Projection = Projection(r), Place = Place(r) });
            }
            if (simple && drawn.Frame == Time.frameCount && Same(drawn.Requests, wanted))
            {
                result = renderGraph.ImportTexture(Texture(__instance));
                Kept++;
                return false;
            }
            Redrawn++;
            if (drawn.Frame == Time.frameCount) Why = !simple ? "cached lights" : Difference(drawn.Requests, wanted);
            drawn.Frame = simple ? Time.frameCount : -1;
            drawn.Requests.Clear();
            drawn.Requests.AddRange(wanted);
            return true;
        }

        private static bool Same(List<Request> a, List<Request> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (a[i].Place != b[i].Place || !Near(a[i].View, b[i].View, 2e-3f) || !Near(a[i].Projection, b[i].Projection, 1e-4f)) return false;
            return true;
        }

        private static string Difference(List<Request> a, List<Request> b)
        {
            if (a.Count != b.Count) return $"{a.Count} and {b.Count} shadows";
            int places = 0, views = 0, projections = 0; float most = 0;
            for (int i = 0; i < a.Count; i++)
            {
                if (a[i].Place != b[i].Place) places++;
                if (!Near(a[i].Projection, b[i].Projection, 1e-4f)) projections++;
                if (!Near(a[i].View, b[i].View, 2e-3f)) views++;
                for (int k = 0; k < 16; k++) most = Mathf.Max(most, Mathf.Abs(a[i].View[k] - b[i].View[k]));
            }
            return $"of {a.Count}: {places} places, {views} views (by {most}), {projections} projections";
        }

        private static bool Near(Matrix4x4 a, Matrix4x4 b, float by)
        {
            for (int i = 0; i < 16; i++) if (Mathf.Abs(a[i] - b[i]) > by) return false;
            return true;
        }
    }
}
