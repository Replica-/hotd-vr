using HarmonyLib;
using MegaPixel.ApplicationManagement;
using TMPro;

namespace HotdVrPlus
{
    /// <summary>One press of B skips a cutscene, the ending or the credits. The game's own way, holding A, still works.</summary>
    public static class SkipButton
    {
        private static readonly AccessTools.FieldRef<HD_Cutscene> Current =
            AccessTools.StaticFieldRefAccess<HD_Cutscene>(AccessTools.Field(typeof(HD_Cutscene), "current"));
        private static HD_Cutscene asked;

        /// <summary>The game does not let go of a cutscene at once, for example while the chapter's title is up. So remember the press until it does.</summary>
        [HarmonyPatch(typeof(HD_CutsceneInputManager), "LateUpdate"), HarmonyPostfix]
        private static void Cutscene()
        {
            if (!HD_Cutscene.IsCutsceneActive) { asked = null; return; }
            if (MP_ApplicationManager.IsPaused) return;
            if (VrPad.BackPressed) asked = Current();
            if (asked != null && asked == Current()) asked.SkipCutscene();
        }

        [HarmonyPatch(typeof(HD_SkipController), "Update"), HarmonyPostfix]
        private static void Ending(ref float ___skipTimer, float ___skipDuration, ref bool ___skipInputReceived)
        {
            if (!VrPad.BackPressed) return;
            ___skipTimer = ___skipDuration;
            ___skipInputReceived = true;
        }

        [HarmonyPatch(typeof(HD_CutsceneUI), "updateSkipHintText"), HarmonyPostfix]
        private static void CutsceneHint(TMP_Text ___skipHint) => Hint(___skipHint);

        [HarmonyPatch(typeof(HD_SkipView), "updateSkipHintText"), HarmonyPostfix]
        private static void EndingHint(TMP_Text ___skipHint) => Hint(___skipHint);

        private static void Hint(TMP_Text text) { if (VrPad.Active) text.text = "Press B to skip"; }
    }
}
