using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace HotdVrPlus
{
    /// <summary>
    /// The game writes its options in half-bright letters that fade to nearly black at the bottom. That is readable on
    /// a monitor, but not with a headset's coarser pixels, so this makes the letters lighter.
    /// </summary>
    public static class BrightMenu
    {
        private const float Row = 0.8f, Foot = 0.75f;   // rows other than the chosen one; the lower edge of letters

        public static void Apply(HD_OptionsMenu options)
        {
            foreach (var g in Resources.FindObjectsOfTypeAll<TMP_ColorGradient>())
            {
                g.bottomLeft = Lift(g.bottomLeft, Foot);
                g.bottomRight = Lift(g.bottomRight, Foot);
            }
            foreach (var l in Resources.FindObjectsOfTypeAll<MP_SelectableLayout>()) l.NormalColor = Lift(l.NormalColor, Row);
            foreach (var s in options.GetComponentsInChildren<Selectable>(true))
            {
                var c = s.colors;
                c.normalColor = Lift(c.normalColor, Row);
                if (c.normalColor != s.colors.normalColor) s.colors = c;
            }
            foreach (var t in options.GetComponentsInChildren<TMP_Text>(true)) t.color = Lift(t.color, Row);
            // Letters that are already on show keep their old shades until they are drawn again.
            foreach (var t in Resources.FindObjectsOfTypeAll<TMP_Text>()) if (t.gameObject.scene.IsValid()) t.SetAllDirty();
        }

        /// <summary>Only greys: black letters on paper and coloured ones stay as they are.</summary>
        private static Color Lift(Color c, float to)
        {
            if (c.r < 0.1f || c.r >= to || Mathf.Abs(c.r - c.g) > 0.02f || Mathf.Abs(c.r - c.b) > 0.02f) return c;
            return new Color(to, to, to, Mathf.Max(c.a, 0.95f));
        }
    }
}
