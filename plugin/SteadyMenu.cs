using HarmonyLib;
using UnityEngine;

namespace HotdVrPlus
{
    /// <summary>
    /// After ten seconds without a button the game fades its main menu away behind "Press start", to show a film.
    /// Aiming at the menu is not a button, so that happens while choosing. Worse, the game keeps the menu away for as
    /// long as its tutorial film is the current one, and if that film never starts no button brings the menu back.
    /// In VR the menu stays, whatever the film does.
    /// </summary>
    [HarmonyPatch(typeof(HD_MainMenuMovieController))]
    public static class SteadyMenu
    {
        private static bool choosing;

        [HarmonyPatch("Update"), HarmonyPrefix]
        private static void Awake(ref float ___timeWithoutInputs) { if (VrRig.Instance != null) ___timeWithoutInputs = 0; }

        [HarmonyPatch("setMenuState"), HarmonyPrefix]
        private static void Before(ref bool _hidden)
        {
            if (VrRig.Instance == null) return;
            _hidden = false;
            choosing = true;
        }

        [HarmonyPatch("setMenuState"), HarmonyFinalizer]
        private static void After() => choosing = false;

        /// <summary>Only the question whether the menu may show gets another answer. The films themselves still change as before.</summary>
        [HarmonyPatch("isCurrentlyDisplayingTutorial", MethodType.Getter), HarmonyPostfix]
        private static void Tutorial(ref bool __result) { if (choosing) __result = false; }
    }
}
