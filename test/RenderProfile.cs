using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine.Experimental.Rendering.RenderGraphModule;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace HotdVrPlus.Test
{
    /// <summary>Times the renderer's own methods, since the profiler is not available in a released game.</summary>
    public static class RenderProfile
    {
        private class Entry { public long Ticks; public int Calls; }
        private static readonly Dictionary<MethodBase, Entry> entries = new Dictionary<MethodBase, Entry>();
        public static bool On;

        public static string Start()
        {
            var harmony = new Harmony("HotdVrPlus.Profile");
            var pre = new HarmonyMethod(typeof(RenderProfile), nameof(Pre));
            var post = new HarmonyMethod(typeof(RenderProfile), nameof(Post));
            int ok = 0, bad = 0;
            const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var hdrp = typeof(HDRenderPipeline).Assembly;
            var types = new[] { typeof(HDRenderPipeline), typeof(VolumeManager), typeof(RenderGraph), typeof(HDCamera), typeof(ScriptableRenderContext), typeof(CullingResults) }
                .Concat(new[] { "HDShadowManager", "DecalSystem", "PostProcessSystem", "HDAdditionalLightData", "SkyManager", "CustomPassVolume", "HDProbeSystem", "GPULightType" }
                    .Select(n => hdrp.GetType("UnityEngine.Rendering.HighDefinition." + n))).Where(t => t != null);
            foreach (var m in types.SelectMany(t => t.GetMethods(all)))
            {
                var body = m.IsGenericMethod || m.ContainsGenericParameters ? null : m.GetMethodBody();
                if (body == null || body.GetILAsByteArray().Length < 60) continue;
                try { harmony.Patch(m, pre, post); entries[m] = new Entry(); ok++; }
                catch { bad++; }
            }
            return $"{ok} methods timed, {bad} could not be";
        }

        /// <summary>The per-frame methods of every script in the game and its mods.</summary>
        public static string StartScripts()
        {
            var harmony = new Harmony("HotdVrPlus.Profile");
            var pre = new HarmonyMethod(typeof(RenderProfile), nameof(Pre));
            var post = new HarmonyMethod(typeof(RenderProfile), nameof(Post));
            var names = new HashSet<string> { "Update", "LateUpdate", "FixedUpdate", "OnBeforeRender", "OnGUI", "OnWillRenderObject", "OnAnimatorIK", "PlaceForRender" };
            int ok = 0, bad = 0;
            foreach (var type in AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic).SelectMany(a => { try { return a.GetTypes(); } catch { return new Type[0]; } })
                .Where(t => typeof(UnityEngine.MonoBehaviour).IsAssignableFrom(t) && !t.ContainsGenericParameters && t != typeof(TestPlugin)))
                foreach (var m in type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (!names.Contains(m.Name) || m.ContainsGenericParameters || m.GetMethodBody() == null) continue;
                    try { harmony.Patch(m, pre, post); entries[m] = new Entry(); ok++; }
                    catch { bad++; }
                }
            return $"{ok} script methods timed, {bad} could not be";
        }

        private static void Pre(out long __state) => __state = On ? Stopwatch.GetTimestamp() : 0;
        private static void Post(long __state, MethodBase __originalMethod)
        {
            if (__state == 0 || !entries.TryGetValue(__originalMethod, out var e)) return;
            e.Ticks += Stopwatch.GetTimestamp() - __state;
            e.Calls++;
        }

        public static void Clear() { foreach (var e in entries.Values) { e.Ticks = 0; e.Calls = 0; } }

        public static IEnumerable<string> Report(int frames) => entries.Where(e => e.Value.Calls > 0).OrderByDescending(e => e.Value.Ticks).Take(60)
            .Select(e => $"SPEED {e.Value.Ticks * 1000.0 / Stopwatch.Frequency / frames,6:0.00} ms {(float)e.Value.Calls / frames,6:0.0}x  {e.Key.DeclaringType.Name}.{e.Key.Name}");
    }
}
