using UnityEngine;
using UnityEngine.UI;

namespace HotdVrPlus
{
    /// <summary>
    /// The game draws its row of option tabs as one picture, made for five or six tabs. This shows the same picture cut
    /// into single tabs, so that there can be one more. The last tab's artwork is used twice.
    /// </summary>
    public class TabStrip : MonoBehaviour
    {
        private const int Parts = 6;
        private Image[] tabs;
        private Sprite[,] pieces;   // which tab is raised in the picture, which piece of it

        /// <summary>Returns false, changing nothing, if the artwork cannot be cut up.</summary>
        public static bool TryAdd(MP_TabButtonsHighlighter owner, MP_TabButtonsHighlighter.SpriteSetup art, int count)
        {
            var original = owner.GetComponent<Image>();
            for (int i = 0; i < Parts; i++)
            {
                var s = art.GetSprite(i);
                if (s == null || (s.packed && s.packingMode == SpritePackingMode.Tight)) return false;
            }

            var strip = owner.gameObject.AddComponent<TabStrip>();
            strip.pieces = new Sprite[Parts, Parts];
            for (int raised = 0; raised < Parts; raised++)
            {
                var whole = art.GetSprite(raised);
                var r = whole.textureRect;
                float width = r.width / Parts, trim = width * 0.02f;   // a raised tab leans a little over its neighbours
                for (int p = 0; p < Parts; p++)
                    strip.pieces[raised, p] = Sprite.Create(whole.texture, new Rect(r.x + width * p + trim, r.y, width - 2 * trim, r.height),
                        new Vector2(0.5f, 0.5f), whole.pixelsPerUnit, 0, SpriteMeshType.FullRect);
            }

            strip.tabs = new Image[count];
            for (int t = 0; t < count; t++)
            {
                var go = new GameObject("img_VrPlusTab" + t, typeof(RectTransform)) { layer = owner.gameObject.layer };
                var rect = (RectTransform)go.transform;
                rect.SetParent(owner.transform, false);
                rect.SetSiblingIndex(t);   // behind the labels
                rect.anchorMin = new Vector2((float)t / count, 0);
                rect.anchorMax = new Vector2((float)(t + 1) / count, 1);
                rect.offsetMin = rect.offsetMax = Vector2.zero;
                go.AddComponent<LayoutElement>().ignoreLayout = true;
                var image = strip.tabs[t] = go.AddComponent<Image>();
                image.color = original.color;
                image.material = original.material;
                image.raycastTarget = false;
            }
            original.enabled = false;
            strip.Show(0);
            return true;
        }

        public void Show(int raised)
        {
            const int last = Parts - 1;
            for (int t = 0; t < tabs.Length; t++)
            {
                int piece = Mathf.Min(t, last), from;
                if (t == raised) from = piece;
                else if (raised < last) from = raised;
                else from = piece < last ? last : 0;   // a picture in which this tab is not the raised one
                tabs[t].sprite = pieces[from, piece];
            }
        }

        private void OnDestroy()
        {
            if (pieces != null) foreach (var s in pieces) Destroy(s);
        }
    }
}
