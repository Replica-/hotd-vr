using System;
using System.Collections.Generic;
using System.IO;
using FMOD;
using FMODUnity;
using UnityEngine;

namespace HotdVrPlus
{
    /// <summary>The sounds of handling a gun with a clip, played through the game's own sound system at the volume set for effects.</summary>
    public static class GunSound
    {
        private static readonly Dictionary<string, Sound> loaded = new Dictionary<string, Sound>();
        // Read by the tests.
        public static readonly List<string> Played = new List<string>();

        /// <summary>What: take, eject, insert, back or forward.</summary>
        public static void Play(HD_Weapon weapon, string what)
        {
            string file = (weapon.WeaponType == WeaponType.Pistol ? "pistol_" : "rifle_") + what;
            try { if (Play(file)) return; }
            catch (Exception e) { Plugin.Log.LogWarning($"Could not play {file}: {e.Message}"); }
            // Without the file, the nearest sound the game has.
            if (what == "insert") WeaponSound.Reload(weapon); else WeaponSound.Handle(weapon);
        }

        private static bool Play(string file)
        {
            if (!loaded.TryGetValue(file, out var sound))
            {
                string path = Path.Combine(Path.Combine(Path.GetDirectoryName(typeof(GunSound).Assembly.Location), "sounds"), file + ".wav");
                if (File.Exists(path)) Worked(RuntimeManager.CoreSystem.createSound(path, MODE._2D | MODE.CREATESAMPLE | MODE.LOOP_OFF, out sound));
                loaded[file] = sound;
            }
            if (!sound.hasHandle()) return false;
            Worked(RuntimeManager.CoreSystem.playSound(sound, default, true, out var channel));
            channel.setVolume(Level("vca:/Master") * Level("vca:/SFX"));
            channel.setPitch(UnityEngine.Random.Range(0.97f, 1.03f));   // never twice exactly the same
            Worked(channel.setPaused(false));
            Played.Add(file);
            if (Played.Count > 50) Played.RemoveAt(0);
            return true;
        }

        private static float Level(string path) => RuntimeManager.GetVCA(path).getVolume(out float volume) == RESULT.OK ? volume : 1f;

        private static void Worked(RESULT result) { if (result != RESULT.OK) throw new Exception(result.ToString()); }
    }
}
