using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using BepInEx.Configuration;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace HotdVrPlus
{
    /// <summary>Adds a "VR" tab to the game's options menu, built from copies of its own tab and rows.</summary>
    public static class VrMenu
    {
        public class Row
        {
            public string Label;
            public string[] Options;
            public Func<int> Get;
            public Action<int> Set;
            public MP_DropdownTMPro Dropdown;
        }

        private const float RowHeight = 45f;

        /// <summary>Works for the main menu and the pause menu, which each have their own copy of the options.</summary>
        public static void AddTo(HD_OptionsMenu options)
        {
            var source = options.GetComponentInChildren<HD_DisplaySettingsMenu>(true);
            var tabs = options.GetComponentInChildren<MP_TabButtonsHighlighter>(true);
            var rowSource = options.GetComponentsInChildren<HD_AimStickDropdownOptionsCreator>(true).FirstOrDefault();
            if (source == null || tabs == null || rowSource == null) throw new MissingMemberException("the options menu is not laid out as expected");

            var page = AddPage(options, source);
            var tab = AddTab(tabs, page);
            var content = page.GetComponentInChildren<ScrollRect>(true).content;
            var rows = Rows();
            foreach (var row in rows) AddRow(row, rowSource.gameObject, content, rows);
            Link(rows, tab);
            page.SetDefaultSelection(rows[0].Dropdown);
        }

        public static bool Shown(HD_OptionsMenu options) => options.ChildMenus.Any(m => m != null && m.name == "group_VrPlusOptions" && m.State == MP_Menu.MenuState.Open);

        /// <summary>Asks for the VR tab of options that are open. False while they are still opening.</summary>
        public static bool Show(HD_OptionsMenu options)
        {
            var now = MP_MenuNavigationManager.GetOpenedMenu();
            var tab = options.GetComponentsInChildren<MP_Button>(true).FirstOrDefault(b => b.name == "btn_VrPlus");
            if (tab == null || now == null || now == options || now.State != MP_Menu.MenuState.Open || !now.GetPathToRoot().Contains(options)) return false;
            tab.onClick.Invoke();
            return true;
        }

        // ---------------------------------------------------------------- page, tab and rows

        private static MP_Menu AddPage(HD_OptionsMenu options, HD_DisplaySettingsMenu source)
        {
            bool was = source.gameObject.activeSelf;
            source.gameObject.SetActive(false);   // so that nothing in the copy starts up yet
            var copy = UnityEngine.Object.Instantiate(source.gameObject, source.transform.parent);
            source.gameObject.SetActive(was);
            copy.name = "group_VrPlusOptions";
            UnityEngine.Object.DestroyImmediate(copy.GetComponent<HD_DisplaySettingsMenu>());

            var page = copy.AddComponent<MP_Menu>();
            foreach (var f in typeof(MP_Menu).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                if (!typeof(UnityEventBase).IsAssignableFrom(f.FieldType) && f.Name != "canvasGroup") f.SetValue(page, f.GetValue(source));
            page.ParentMenu = options;
            page.ChildMenus = new List<MP_Menu>();
            page.SetNewSelectionButtonsToSave(new MP_Button[0]);
            page.Initialize();
            page.NavigationManager = options.NavigationManager;
            page.State = MP_Menu.MenuState.Closed;
            page.DisableCanvasGroup();
            options.ChildMenus.Add(page);

            var content = copy.GetComponentInChildren<ScrollRect>(true).content;
            for (int i = content.childCount - 1; i >= 0; i--) UnityEngine.Object.DestroyImmediate(content.GetChild(i).gameObject);
            foreach (var c in new Component[] { content.GetComponent<MP_AspectRatioSetter>(), content.GetComponent<AspectRatioFitter>() })
                if (c != null) UnityEngine.Object.DestroyImmediate(c);
            var layout = content.GetComponent<VerticalLayoutGroup>();
            layout.childControlHeight = layout.childControlWidth = layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;
            content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            content.anchorMin = new Vector2(0, 1);
            content.anchorMax = content.pivot = new Vector2(1, 1);
            content.offsetMin = new Vector2(0, content.offsetMin.y);
            content.offsetMax = Vector2.zero;
            return page;
        }

        private static MP_Button AddTab(MP_TabButtonsHighlighter tabs, MP_Menu page)
        {
            var list = Traverse.Create(tabs).Field("buttons");
            var setups = list.GetValue<MP_TabButtonsHighlighter.ButtonSetup[]>();
            var model = setups.Last();
            var copy = UnityEngine.Object.Instantiate(model.Button.gameObject, model.Button.transform.parent);
            copy.name = "btn_VrPlus";
            RemoveTranslation(copy);
            foreach (var text in copy.GetComponentsInChildren<TMP_Text>(true)) text.text = "VR";
            var button = copy.GetComponent<MP_Button>();
            button.onClick = new Button.ButtonClickedEvent();
            button.OnSelected = new UnityEvent();
            button.OnDeselected = new UnityEvent();
            button.OnSubmitted = new UnityEvent();
            // The button adds its own handler when it wakes up; if it already has, that went with the old event.
            if (copy.activeInHierarchy) button.onClick.AddListener((UnityAction)Delegate.CreateDelegate(typeof(UnityAction), button, AccessTools.Method(typeof(MP_Button), "onClickAction")));
            button.onClick.AddListener(page.Open);
            list.SetValue(setups.Concat(new[] { new MP_TabButtonsHighlighter.ButtonSetup
            {
                Button = button,
                TopLabel = copy.transform.Find(model.TopLabel.name).gameObject,
                BottomLabel = copy.transform.Find(model.BottomLabel.name).gameObject,
            } }).ToArray());
            // The tabs may already have been set up without the new one.
            Traverse.Create(tabs).Method("removeActionsFromButtons").GetValue();
            Traverse.Create(tabs).Method("addActionsToButtons").GetValue();
            var art = Traverse.Create(tabs).Field("spriteSetups").GetValue<MP_TabButtonsHighlighter.SpriteSetup[]>()
                .FirstOrDefault(s => s.GetSprite(5) != null);
            if (art == null || !TabStrip.TryAdd(tabs, art, setups.Length + 1)) Plugin.Log.LogWarning("The option tabs keep their original picture.");
            return button;
        }

        private static void AddRow(Row row, GameObject source, RectTransform content, List<Row> all)
        {
            var copy = UnityEngine.Object.Instantiate(source, content);   // the page is closed, so this stays asleep
            copy.name = "drdw_" + row.Label;
            copy.SetActive(true);
            UnityEngine.Object.DestroyImmediate(copy.GetComponent<HD_AimStickDropdownOptionsCreator>());
            RemoveTranslation(copy);
            copy.AddComponent<LayoutElement>().preferredHeight = RowHeight;

            var dropdown = row.Dropdown = copy.GetComponent<MP_DropdownTMPro>();
            var inner = Traverse.Create(dropdown);
            inner.Field("explicitNavigator").SetValue(new MP_SelectableExplicitNavigator());
            inner.Field("onDropdownValueChangedHolder").SetValue(new MegaPixel.EventSystem.MP_ParametrizedGameEventHolder[0]);
            copy.GetComponentsInChildren<TMP_Text>(true).First(t => t != dropdown.captionText && t != dropdown.itemText).text = row.Label;

            dropdown.interactable = true;
            dropdown.onValueChanged = new TMP_Dropdown.DropdownEvent();
            dropdown.ClearOptions();
            dropdown.AddOptions(row.Options.ToList());
            dropdown.SetValueWithoutNotify(row.Get());
            dropdown.onValueChanged.AddListener(i =>
            {
                row.Set(i);
                foreach (var r in all) r.Dropdown.SetValueWithoutNotify(r.Get());   // a swap or reset changes other rows too
            });
        }

        private static void Link(List<Row> rows, Selectable top)
        {
            for (int i = 0; i < rows.Count; i++)
                rows[i].Dropdown.navigation = new Navigation
                {
                    mode = Navigation.Mode.Explicit,
                    selectOnUp = i == 0 ? top : rows[i - 1].Dropdown,
                    selectOnDown = i + 1 < rows.Count ? rows[i + 1].Dropdown : null,
                };
        }

        private static void RemoveTranslation(GameObject root)
        {
            foreach (var c in root.GetComponentsInChildren<MonoBehaviour>(true).Where(c => c != null && c.GetType().Name.Contains("Localize")))
                UnityEngine.Object.DestroyImmediate(c);
        }

        // ---------------------------------------------------------------- what is on the page

        private static string Words(object name) => Regex.Replace(name.ToString(), "(?<=[a-z])(?=[A-Z])", " ");
        private static string Sentence(object name) { var w = Words(name); return w.Substring(0, 1) + w.Substring(1).ToLowerInvariant(); }

        private static readonly LaserMode[] Crosshairs = { LaserMode.Normal, LaserMode.Dot, LaserMode.Beam, LaserMode.Off };
        private static readonly int[] Lines = { 0, 1080, 1440 };

        public static List<Row> Rows()
        {
            var hands = new[] { "Right", "Left", "The one that fires" };
            var rows = new List<Row>();
            foreach (var pair in WeaponRig.Versions)
            {
                var entry = Plugin.Version[pair.Key];
                rows.Add(new Row
                {
                    Label = Sentence(pair.Key),
                    Options = pair.Value.Select(v => v == "cqb" ? "CQB" : v.Substring(0, 1).ToUpperInvariant() + v.Substring(1)).ToArray(),
                    Get = () => Array.IndexOf(pair.Value, entry.Value),
                    Set = i => entry.Value = pair.Value[i],
                });
            }
            // Then the VR options of The Typing of the Dead's mod, in the same order.
            rows.AddRange(new[]
            {
                Choice("Reload", Plugin.Reloading),
                new Row
                {
                    Label = "Crosshair", Options = new[] { "Normal", "On the target", "Laser pointer", "Off" },
                    Get = () => Array.IndexOf(Crosshairs, Plugin.Laser.Value), Set = i => Plugin.Laser.Value = Crosshairs[i],
                },
                OnOff("Muzzle flash", Plugin.MuzzleFlash),
                OnOff("Steady camera", Plugin.SteadyCamera),
                new Row
                {
                    Label = "Gun hand", Options = hands,
                    Get = () => Plugin.EitherHand.Value ? 2 : Plugin.LeftHanded.Value ? 1 : 0,
                    Set = i => { Plugin.EitherHand.Value = i == 2; if (i < 2) Plugin.LeftHanded.Value = i == 1; },
                },
                Number("Belt height below head", Plugin.WaistDrop, "0.00 m", .4f, .45f, .5f, .55f, .6f, .65f, .7f, .75f, .8f),
                Number("In-game display distance", Plugin.DisplayDistance, "0 m", 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12),
                new Row
                {
                    Label = "Menu and display resolution", Options = new[] { "As the game", "1080p", "1440p" },
                    Get = () => Array.IndexOf(Lines, Plugin.DisplayLines.Value), Set = i => { Plugin.DisplayLines.Value = Lines[i]; VrPanel.UseLines(); },
                },
                OnOff("Vibration", Plugin.HapticsOn),
                new Row { Label = "Recentre view", Options = new[] { "No", "Recentre now" }, Get = () => 0, Set = i => { if (i == 1 && VrRig.Instance != null) VrRig.Instance.Recentre(); } },
            });
            foreach (var action in Bindings.AllActions)
                rows.Add(new Row
                {
                    Label = Name(action),
                    Options = Bindings.AllButtons.Select(b => Sentence(b)).ToArray(),
                    Get = () => (int)Bindings.Get(action),
                    Set = i => Bindings.Set(action, (VrButton)i),
                });
            rows.Add(Number("Off-screen angle", Plugin.OffScreenAngle, "0'°'", 25, 30, 35, 40, 45, 50, 60, 70));
            rows.Add(Number("Gun angle in hand", Plugin.GripAngle, "+0'°';-0'°';0'°'", -60, -50, -40, -30, -25, -20, -15, -10, -5, 0, 5, 10, 15, 20, 25, 30, 40, 50, 60));
            rows.Add(Number("Steadiness", Plugin.Smoothing, "0%", 0, .1f, .2f, .3f, .4f, .5f, .6f, .7f, .8f, .9f, 1));
            rows.Add(OnOff("Two-handed aiming", Plugin.TwoHanded));
            rows.Add(OnOff("Aim down sights", Plugin.SightAim));
            rows.Add(Number("Recoil", Plugin.RecoilAmount, "0%", 0, .25f, .5f, .75f, 1, 1.25f, 1.5f, 2));
            rows.Add(Choice("Graphics detail", Plugin.Detail));
            rows.Add(Number("Sharpness", Plugin.Sharpness, "0%", .5f, .6f, .7f, .75f, .8f, .85f, .9f, .95f, 1, 1.1f, 1.2f, 1.3f, 1.4f, 1.5f));
            rows.Add(new Row { Label = "Reset buttons", Options = new[] { "No", "Reset now" }, Get = () => 0, Set = i => { if (i == 1) Bindings.ResetAll(); } });
            return rows;
        }

        private static string Name(VrAction action)
        {
            switch (action)
            {
                case VrAction.Reload: return "Reload / eject clip";
                case VrAction.ReleaseSlide: return "Cock gun";
                case VrAction.Pause: return "Pause / options";
                case VrAction.VrOptions: return "VR options";
                case VrAction.Grab: return "Grab with other hand";
                case VrAction.NextVersion: return "Change gun version";
                default: return Sentence(action);
            }
        }

        private static Row OnOff(string label, ConfigEntry<bool> entry) => new Row
        {
            Label = label, Options = new[] { "Off", "On" }, Get = () => entry.Value ? 1 : 0, Set = i => entry.Value = i == 1,
        };

        private static Row Choice<T>(string label, ConfigEntry<T> entry) where T : struct
        {
            var values = (T[])Enum.GetValues(typeof(T));
            return new Row
            {
                Label = label, Options = values.Select(v => Sentence(v)).ToArray(),
                Get = () => Array.IndexOf(values, entry.Value), Set = i => entry.Value = values[i],
            };
        }

        private static Row Number(string label, ConfigEntry<float> entry, string format, params float[] steps) => new Row
        {
            Label = label,
            Options = steps.Select(s => s.ToString(format, System.Globalization.CultureInfo.InvariantCulture).Replace(" %", "%")).ToArray(),
            // A value typed into the settings file may fall between two steps.
            Get = () => Array.IndexOf(steps, steps.OrderBy(s => Mathf.Abs(s - entry.Value)).First()),
            Set = i => entry.Value = steps[i],
        };
    }
}
