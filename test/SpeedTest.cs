using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace HotdVrPlus.Test
{
    /// <summary>
    /// How fast the game can run with both eyes drawn at headset size. With no window Unity draws nothing by itself, so this
    /// draws the eyes, and lets two frames overlap as in real play. Nothing holds the frame rate back, and the headset's own
    /// software is not included.
    /// </summary>
    public static class SpeedTest
    {
        private static readonly List<Camera> eyes = new List<Camera>();
        private static float last, main;
        private static bool turns;
        private static Camera[] others = new Camera[0];

        private static string Result => $"{last:0.0} ms = {1000 / last:0} fps (main thread draws for {main:0.0} ms)";

        public static IEnumerator Run(Action<string> note, Transform head)
        {
            var size = Environment.GetEnvironmentVariable("HOTD_TEST_EYE");
            int full = string.IsNullOrEmpty(size) ? 2450 : int.Parse(size);
            if (Environment.GetEnvironmentVariable("HOTD_TEST_SHADOWS") != null) { yield return Shadows(note, head, full); Eyes(head, 0); yield break; }
            var own = Camera.allCameras.Where(c => c.name != "TestCamera" && c != VrRig.Instance.Head).ToArray();
            var player = head.GetComponent<Camera>();
            Eyes(head, 64);
            foreach (var e in eyes) e.gameObject.SetActive(false);
            yield return Measure(null, false);
            note($"SPEED game without drawing: {Result}");
            Eyes(head, full);
            yield return Measure(null);
            note($"SPEED only the eyes: {Result}");

            // Complete frames, as in play: the VR mod leaves the game's camera drawing into a hidden corner.
            others = own;
            var rect = player.rect;
            player.pixelRect = new Rect(0, 0, 10, 10);
            yield return Measure(null);
            note($"SPEED complete frame before: {Result}");
            foreach (var c in own) TestPlugin.Picture(c.targetTexture, $"speed_{c.name}_before.png");
            foreach (var c in own) { Performance.Hide(c, true); Performance.Lighten(c); yield return Measure(null); note($"SPEED   lighter {c.name}: {Result}"); }
            foreach (var c in own) TestPlugin.Picture(c.targetTexture, $"speed_{c.name}_after.png");
            turns = true;
            yield return Measure(null);
            note($"SPEED   menu and icons take turns: {Result}");
            for (int i = 0; i < 2; i++)
            {
                Performance.TakeTurns(true);
                foreach (var c in own) c.Render();
                foreach (var c in own) TestPlugin.Picture(c.targetTexture, $"speed_{c.name}_turn{i}.png");
                yield return null;
            }
            foreach (float scale in new[] { 1f, 0.7f })
                foreach (var detail in new[] { VrDetail.Full, VrDetail.Fast, VrDetail.Fastest })
                {
                    Eyes(head, (int)(full * scale));
                    foreach (var e in eyes) Performance.Apply(e, detail);
                    turns = detail != VrDetail.Full;
                    yield return Measure(null);
                    note($"SPEED complete frame, {(int)(full * scale)} pixels, {detail}: {Result}");
                    if (scale == 1f) TestPlugin.Picture(eyes[0].targetTexture, $"speed_{detail}.png");
                }
            yield return Shadows(note, head, full);
            foreach (var e in eyes) Performance.Apply(e, VrDetail.Fastest);
            float lod = QualitySettings.lodBias;
            QualitySettings.lodBias = lod * 0.5f;
            yield return Measure(null);
            note($"SPEED   and simpler distant objects: {Result}");
            QualitySettings.lodBias = lod;
            player.rect = rect;
            others = new Camera[0];
            if (Environment.GetEnvironmentVariable("HOTD_TEST_EFFECTS") == null) { Eyes(head, 0); yield break; }

            Eyes(head, full);
            var fields = new[] { "ShadowMaps", "ContactShadows", "SSR", "SSAO", "Volumetrics", "AtmosphericScattering", "SubsurfaceScattering",
                "MotionVectors", "Decals", "TransparentPrepass", "TransparentPostpass", "LowResTransparent", "CustomPass", "RoughDistortion", "Antialiasing", "CustomPostProcess", "AfterPostprocess", "PlanarProbe", "LightLayers", "SkyReflection", "Transmission", "Refraction", "Distortion", "Postprocess", "Bloom", "ReflectionProbe" };
            float basis = 0;
            for (int i = 0; i < fields.Length; i++)
            {
                if (i % 5 == 0) { yield return Measure(null); basis = last; note($"SPEED all effects: {Result}"); }
                if (!Enum.TryParse(fields[i], out FrameSettingsField f)) { note($"SPEED no {fields[i]}"); continue; }
                yield return Measure(new[] { f });
                note($"SPEED without {fields[i]}: {last - basis:+0.0;-0.0} ms");
            }
            Eyes(head, 0);
        }

        private static IEnumerator Shadows(Action<string> note, Transform head, int full)
        {
            for (int i = 0; i < 8; i++)
            {
                bool share = i % 2 == 1;
                Eyes(head, full);
                foreach (var e in eyes) Performance.Apply(e, VrDetail.Fast);
                SharedShadows.Enabled = share;
                SharedShadows.Kept = SharedShadows.Redrawn = 0;
                yield return Measure(null);
                note($"SPEED Fast, shadows {(share ? "shared" : "drawn twice")}: {Result}; maps kept {SharedShadows.Kept}, drawn {SharedShadows.Redrawn} ({SharedShadows.Why})");
                TestPlugin.Picture(eyes[1].targetTexture, $"speed_shadows_{(share ? "shared" : "twice")}.png");
            }
        }

        /// <summary>Where the main thread's drawing time goes, for two eyes.</summary>
        public static IEnumerator Profile(Action<string> note, Transform head, bool scripts)
        {
            Eyes(head, 2450);
            yield return Measure(null);
            note($"SPEED before timing: {Result}");
            note($"SPEED lights: {UnityEngine.Object.FindObjectsOfType<Light>().Count(l => l.isActiveAndEnabled)} on, "
                + $"{UnityEngine.Object.FindObjectsOfType<Light>().Count(l => l.isActiveAndEnabled && l.shadows != LightShadows.None)} with shadows; "
                + $"renderers: {UnityEngine.Object.FindObjectsOfType<Renderer>().Count(r => r.enabled)}; volumes: {UnityEngine.Object.FindObjectsOfType<Volume>().Length}; "
                + $"probes: {UnityEngine.Object.FindObjectsOfType<HDProbe>().Length}; graphics jobs: {SystemInfo.renderingThreadingMode}; processors: {SystemInfo.processorCount}");
            note("SPEED " + (scripts ? RenderProfile.StartScripts() : RenderProfile.Start()));
            yield return Measure(null, !scripts);
            RenderProfile.Clear();
            RenderProfile.On = true;
            int from = Time.frameCount;
            yield return Measure(null, !scripts);
            RenderProfile.On = false;
            note($"SPEED while timing: {Result}");
            foreach (var line in RenderProfile.Report(Time.frameCount - from)) note(line);
            Eyes(head, 0);
        }

        private static void Eyes(Transform head, int size)
        {
            foreach (var e in eyes) { var rt = e.targetTexture; e.targetTexture = null; UnityEngine.Object.Destroy(rt); UnityEngine.Object.Destroy(e.gameObject); }
            eyes.Clear();
            if (size == 0) return;
            for (int i = 0; i < 2; i++)
            {
                var go = new GameObject("TestCamera");
                go.transform.SetParent(head, false);
                go.transform.localPosition = new Vector3(i * 0.064f - 0.032f, 0, 0);
                var cam = go.AddComponent<Camera>();
                // Left on: the renderer throws away the buffers of a camera that is off, and rebuilding them is slow.
                cam.fieldOfView = 100; cam.nearClipPlane = 0.1f; cam.farClipPlane = head.GetComponent<Camera>().farClipPlane;
                cam.cullingMask = head.GetComponent<Camera>().cullingMask | 1;
                cam.targetTexture = new RenderTexture(size, size, 24);
                eyes.Add(cam);
            }
        }

        private static IEnumerator Measure(FrameSettingsField[] off, bool draw = true)
        {
            if (off != null) foreach (var e in eyes) { Performance.Apply(e, VrDetail.Full); Performance.TurnOff(e, off); }
            var waiting = new Queue<AsyncGPUReadbackRequest>();
            var clock = new System.Diagnostics.Stopwatch();
            int frames = 0;
            float from = Time.realtimeSinceStartup;
            bool warm = false;   // the graphics card needs a moment at full load to reach its full speed
            while (true)
            {
                float now = Time.realtimeSinceStartup;
                if (!warm && now - from > 0.6f) { warm = true; from = now; frames = 0; clock.Reset(); }
                else if (warm && now - from > 1.4f) break;
                Performance.TakeTurns(turns);
                clock.Start();
                if (draw) { foreach (var e in eyes) e.Render(); foreach (var c in others) c.Render(); }
                clock.Stop();
                if (draw) waiting.Enqueue(AsyncGPUReadback.Request(eyes[1].targetTexture, 0, 0, 1, 0, 1, 0, 1));
                if (waiting.Count > 2) waiting.Dequeue().WaitForCompletion();
                yield return null;
                frames++;
            }
            last = (Time.realtimeSinceStartup - from) * 1000 / frames;
            main = (float)clock.Elapsed.TotalMilliseconds / frames;
            while (waiting.Count > 0) waiting.Dequeue().WaitForCompletion();
            if (off != null) foreach (var e in eyes) Performance.Apply(e, VrDetail.Full);
        }
    }
}
