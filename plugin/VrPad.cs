using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using MegaPixel.ApplicationManagement;
using Rewired;
using UnityEngine;

namespace HotdVrPlus
{
    /// <summary>
    /// Lets the controllers work the game's menus as an Xbox gamepad would, using the game's own gamepad layout.
    /// Right A and B, left X and Y, grips are the shoulder buttons. Nothing has to be installed in Windows for it.
    /// </summary>
    public static class VrPad
    {
        private static readonly Guid Xbox360 = new Guid("d74a350e-fe8b-4e9e-bbcd-efff16d34115");

        private struct Part { public string Element; public int Category; public float Sign; public AxisRange Range; }

        private static Dictionary<int, List<Part>> parts;
        private static readonly Dictionary<string, float> now = new Dictionary<string, float>(), before = new Dictionary<string, float>();
        private static int frame = -1;

        public static bool Active => VrRig.Instance != null && HandInput.Present();
        public static int KnownActions { get { Load(); return parts.Count; } }

        private static void Load()
        {
            if (parts != null || !ReInput.isReady) return;
            parts = new Dictionary<int, List<Part>>();
            foreach (var category in ReInput.mapping.MapCategories)
                foreach (var layout in ReInput.mapping.JoystickLayouts.OrderBy(l => l.id))
                {
                    var map = ReInput.mapping.GetJoystickMapInstance(Xbox360, category.id, layout.id);
                    if (map == null) continue;
                    foreach (var m in map.AllMaps)
                    {
                        if (!parts.TryGetValue(m.actionId, out var list)) parts[m.actionId] = list = new List<Part>();
                        float sign = m.elementType == ControllerElementType.Axis && m.axisRange == AxisRange.Full
                            ? (m.invert ? -1 : 1) : m.axisContribution == Pole.Negative ? -1 : 1;
                        list.Add(new Part { Element = m.elementIdentifierName, Category = category.id, Sign = sign, Range = m.elementType == ControllerElementType.Axis ? m.axisRange : AxisRange.Full });
                    }
                    break;   // the second layout is the same with A and B swapped
                }
            Plugin.Log.LogInfo($"Menus: {parts.Count} actions on the gamepad layout.");
        }

        public static IEnumerable<string> Describe()
        {
            Load();
            foreach (var pair in parts)
                foreach (var p in pair.Value)
                    yield return $"{ReInput.mapping.GetAction(pair.Key)?.name} ({pair.Key}) = {p.Element} {p.Range} x{p.Sign} in {ReInput.mapping.GetMapCategory(p.Category)?.name}";
        }

        private static void Sample()
        {
            if (frame == Time.frameCount) return;
            frame = Time.frameCount;
            foreach (var pair in now) before[pair.Key] = pair.Value;
            HandState l = HandInput.Read(true), r = HandInput.Read(false);
            now["A"] = On(r.Lower); now["B"] = On(r.Upper); now["X"] = On(l.Lower); now["Y"] = On(l.Upper);
            now["Left Shoulder"] = On(l.Grip > 0.5f); now["Right Shoulder"] = On(r.Grip > 0.5f);
            now["Left Trigger"] = l.Trigger; now["Right Trigger"] = r.Trigger;
            now["Left Stick Button"] = On(l.StickClick); now["Right Stick Button"] = On(r.StickClick);
            now["Start"] = On(l.Menu);
            now["Left Stick X"] = Dead(l.Stick.x); now["Left Stick Y"] = Dead(l.Stick.y);
            now["Right Stick X"] = Dead(r.Stick.x); now["Right Stick Y"] = Dead(r.Stick.y);
            ignored.RemoveWhere(name => now[name] == 0);
            foreach (var name in ignored) now[name] = 0;
        }

        private static readonly HashSet<string> ignored = new HashSet<string>();

        /// <summary>The button that opened a menu would also work that menu when it is let go. It counts again after that.</summary>
        public static void IgnoreHeld()
        {
            Sample();
            foreach (var name in now.Keys.ToArray())
                if (now[name] != 0) { ignored.Add(name); now[name] = before[name] = 0; }
        }

        /// <summary>B went down this frame.</summary>
        public static bool BackPressed { get { if (!Active) return false; Sample(); return now["B"] > 0.5f && !(before.TryGetValue("B", out float was) && was > 0.5f); } }

        private static float On(bool pressed) => pressed ? 1 : 0;
        private static float Dead(float v) => Mathf.Abs(v) < 0.2f ? 0 : v;

        private static float Value(Player player, int action, Dictionary<string, float> frame)
        {
            float sum = 0;
            if (parts.TryGetValue(action, out var list))
                foreach (var p in list)
                {
                    if (!frame.TryGetValue(p.Element, out float v) || v == 0 || !InUse(player, p.Category)) continue;
                    if (p.Range == AxisRange.Positive) v = Mathf.Max(v, 0);
                    else if (p.Range == AxisRange.Negative) v = Mathf.Max(-v, 0);
                    sum += v * p.Sign;
                }
            return Mathf.Clamp(sum, -1, 1);
        }

        /// <summary>The game switches groups of buttons on and off, for example between a menu and the level. Its keyboard tells which.</summary>
        private static bool InUse(Player player, int category)
        {
            bool any = false;
            foreach (var map in player.controllers.maps.GetAllMapsInCategory(category, ControllerType.Keyboard)) { if (map.enabled) return true; any = true; }
            return !any;
        }

        private const int SystemPlayer = 9999999;
        private static bool Mine(Player p) { if (!Active || p.id != 0 && p.id != SystemPlayer) return false; Load(); if (parts == null) return false; Sample(); return true; }

        private static float Now(Player p, int action) => Value(p, action, now);
        private static float Before(Player p, int action) => Value(p, action, before);
        private static bool Any(Dictionary<string, float> frame) { foreach (float v in frame.Values) if (Mathf.Abs(v) > 0.5f) return true; return false; }

        // Going back, changing tabs, popups and the title screen do not ask for buttons: they wait to be told.
        // The game's input system does not know about ours, so remember who waits for what and tell them.

        private class Listener { public Player Player; public Action<InputActionEventData> Tell; public InputActionEventType When; public int Action; }

        private const int AnyAction = -1;
        private static readonly List<Listener> listeners = new List<Listener>();

        /// <summary>Once per frame, before the game's own scripts.</summary>
        public static void TellListeners()
        {
            KeepToWindow();
            foreach (var l in listeners.ToArray())
            {
                if (!Mine(l.Player)) continue;
                bool held = l.Action == AnyAction ? Any(now) : Now(l.Player, l.Action) > 0.5f;
                bool was = l.Action == AnyAction ? Any(before) : Before(l.Player, l.Action) > 0.5f;
                bool tell = l.When == InputActionEventType.ButtonPressed ? held : l.When == InputActionEventType.ButtonJustPressed ? held && !was : was && !held;
                // Someone told earlier this frame may have closed the menu this one belongs to.
                if (!tell || !listeners.Contains(l)) continue;
                try { l.Tell(default); }
                catch (Exception e) { Plugin.Log.LogError("A menu could not handle a button: " + e); }
            }
        }

        /// <summary>Whether the game's window is the active one. The tests have no window, and Unity then always says yes.</summary>
        public static Func<bool> Focused = () => Application.isFocused;

        /// <summary>The game keeps running behind other windows in VR, so what is typed or clicked in those must not reach it.</summary>
        private static void KeepToWindow()
        {
            if (!ReInput.isReady) return;
            var keyboard = ReInput.controllers.Keyboard; var mouse = ReInput.controllers.Mouse;
            bool ours = Focused();
            if (keyboard != null && keyboard.enabled != ours) keyboard.enabled = ours;
            if (mouse != null && mouse.enabled != ours) mouse.enabled = ours;
        }

        private static void Listen(Player player, Action<InputActionEventData> tell, InputActionEventType when, int action)
        {
            if (when != InputActionEventType.ButtonPressed && when != InputActionEventType.ButtonJustPressed && when != InputActionEventType.ButtonJustReleased) return;
            listeners.Add(new Listener { Player = player, Tell = tell, When = when, Action = action });
        }

        public static class Patches
        {
            [HarmonyPatch(typeof(Player), "AddInputEventDelegate", typeof(Action<InputActionEventData>), typeof(UpdateLoopType), typeof(InputActionEventType)), HarmonyPostfix]
            private static void Add(Player __instance, Action<InputActionEventData> callback, InputActionEventType eventType) => Listen(__instance, callback, eventType, AnyAction);
            [HarmonyPatch(typeof(Player), "AddInputEventDelegate", typeof(Action<InputActionEventData>), typeof(UpdateLoopType), typeof(InputActionEventType), typeof(int)), HarmonyPostfix]
            private static void AddAction(Player __instance, Action<InputActionEventData> callback, InputActionEventType eventType, int actionId) => Listen(__instance, callback, eventType, actionId);
            [HarmonyPatch(typeof(Player), "RemoveInputEventDelegate", typeof(Action<InputActionEventData>)), HarmonyPostfix]
            private static void Remove(Player __instance, Action<InputActionEventData> callback) => listeners.RemoveAll(l => l.Player == __instance && l.Tell == callback);
            [HarmonyPatch(typeof(Player), "RemoveInputEventDelegate", typeof(Action<InputActionEventData>), typeof(UpdateLoopType), typeof(InputActionEventType)), HarmonyPostfix]
            private static void RemoveType(Player __instance, Action<InputActionEventData> callback, InputActionEventType eventType) =>
                listeners.RemoveAll(l => l.Player == __instance && l.Tell == callback && l.When == eventType);
            [HarmonyPatch(typeof(Player), "RemoveInputEventDelegate", typeof(Action<InputActionEventData>), typeof(UpdateLoopType), typeof(InputActionEventType), typeof(int)), HarmonyPostfix]
            private static void RemoveAction(Player __instance, Action<InputActionEventData> callback, InputActionEventType eventType, int actionId) =>
                listeners.RemoveAll(l => l.Player == __instance && l.Tell == callback && l.When == eventType && l.Action == actionId);

            // With VR controllers it does not matter that a gamepad went away, and the message would stop the game.
            [HarmonyPatch(typeof(MP_ControllerDisconnectedPopup), "UpdatePopupState"), HarmonyPrefix]
            private static bool NoGamepadNeeded(MP_ControllerDisconnectedPopup __instance)
            {
                if (!Active || HD_SaveDataHandler.PlaythroughState.IsMultiplayer) return true;
                if (__instance.gameObject.activeSelf) __instance.gameObject.SetActive(false);
                return false;
            }

            // Text fields ask what kind of device it was. Our news comes without an action.
            [HarmonyPatch(typeof(MP_InputFieldTMPro), "isCurrentInputSourceSupported"), HarmonyPrefix]
            private static bool OursIsGamepad(InputActionEventData _data, ref bool __result)
            {
                if (_data.actionId != 0 || !Active) return true;
                __result = true;
                return false;
            }

            private const float Press = 0.5f;
            private static int Id(string name) => ReInput.mapping.GetActionId(name);

            [HarmonyPatch(typeof(Player), "GetButton", typeof(int)), HarmonyPostfix]
            private static void Held(Player __instance, int actionId, ref bool __result) { if (!__result && Mine(__instance)) __result = Now(__instance, actionId) > Press; }
            [HarmonyPatch(typeof(Player), "GetButton", typeof(string)), HarmonyPostfix]
            private static void HeldName(Player __instance, string actionName, ref bool __result) { if (!__result && Mine(__instance)) __result = Now(__instance, Id(actionName)) > Press; }

            [HarmonyPatch(typeof(Player), "GetButtonDown", typeof(int)), HarmonyPostfix]
            private static void Down(Player __instance, int actionId, ref bool __result) { if (!__result && Mine(__instance)) __result = Now(__instance, actionId) > Press && Before(__instance, actionId) <= Press; }
            [HarmonyPatch(typeof(Player), "GetButtonDown", typeof(string)), HarmonyPostfix]
            private static void DownName(Player __instance, string actionName, ref bool __result) => Down(__instance, Id(actionName), ref __result);

            [HarmonyPatch(typeof(Player), "GetButtonUp", typeof(int)), HarmonyPostfix]
            private static void Up(Player __instance, int actionId, ref bool __result) { if (!__result && Mine(__instance)) __result = Now(__instance, actionId) <= Press && Before(__instance, actionId) > Press; }
            [HarmonyPatch(typeof(Player), "GetButtonUp", typeof(string)), HarmonyPostfix]
            private static void UpName(Player __instance, string actionName, ref bool __result) => Up(__instance, Id(actionName), ref __result);

            [HarmonyPatch(typeof(Player), "GetNegativeButton", typeof(int)), HarmonyPostfix]
            private static void Negative(Player __instance, int actionId, ref bool __result) { if (!__result && Mine(__instance)) __result = Now(__instance, actionId) < -Press; }
            [HarmonyPatch(typeof(Player), "GetNegativeButton", typeof(string)), HarmonyPostfix]
            private static void NegativeName(Player __instance, string actionName, ref bool __result) => Negative(__instance, Id(actionName), ref __result);

            [HarmonyPatch(typeof(Player), "GetNegativeButtonDown", typeof(int)), HarmonyPostfix]
            private static void NegativeDown(Player __instance, int actionId, ref bool __result) { if (!__result && Mine(__instance)) __result = Now(__instance, actionId) < -Press && Before(__instance, actionId) >= -Press; }
            [HarmonyPatch(typeof(Player), "GetNegativeButtonDown", typeof(string)), HarmonyPostfix]
            private static void NegativeDownName(Player __instance, string actionName, ref bool __result) => NegativeDown(__instance, Id(actionName), ref __result);

            [HarmonyPatch(typeof(Player), "GetAxis", typeof(int)), HarmonyPostfix]
            private static void Axis(Player __instance, int actionId, ref float __result) { if (__result == 0 && Mine(__instance)) __result = Now(__instance, actionId); }
            [HarmonyPatch(typeof(Player), "GetAxis", typeof(string)), HarmonyPostfix]
            private static void AxisName(Player __instance, string actionName, ref float __result) => Axis(__instance, Id(actionName), ref __result);
            [HarmonyPatch(typeof(Player), "GetAxisRaw", typeof(int)), HarmonyPostfix]
            private static void AxisRaw(Player __instance, int actionId, ref float __result) => Axis(__instance, actionId, ref __result);
            [HarmonyPatch(typeof(Player), "GetAxisRaw", typeof(string)), HarmonyPostfix]
            private static void AxisRawName(Player __instance, string actionName, ref float __result) => Axis(__instance, Id(actionName), ref __result);

            [HarmonyPatch(typeof(Player), "GetAxis2D", typeof(int), typeof(int)), HarmonyPostfix]
            private static void Axis2D(Player __instance, int xAxisActionId, int yAxisActionId, ref Vector2 __result)
            {
                if (__result == Vector2.zero && Mine(__instance)) __result = new Vector2(Now(__instance, xAxisActionId), Now(__instance, yAxisActionId));
            }
            [HarmonyPatch(typeof(Player), "GetAxis2DRaw", typeof(int), typeof(int)), HarmonyPostfix]
            private static void Axis2DRaw(Player __instance, int xAxisActionId, int yAxisActionId, ref Vector2 __result) => Axis2D(__instance, xAxisActionId, yAxisActionId, ref __result);

            [HarmonyPatch(typeof(Player), "GetAnyButton"), HarmonyPostfix]
            private static void AnyHeld(Player __instance, ref bool __result) { if (!__result && Mine(__instance)) __result = Any(now); }
            [HarmonyPatch(typeof(Player), "GetAnyButtonDown"), HarmonyPostfix]
            private static void AnyDown(Player __instance, ref bool __result) { if (!__result && Mine(__instance)) __result = Any(now) && !Any(before); }

            // Shows gamepad buttons in hints, and keeps a menu item selected, which the game does not do for a mouse.
            [HarmonyPatch(typeof(MP_ApplicationManager), "GetCurrentInputDevice"), HarmonyPostfix]
            private static void Device(int _playerID, ref InputDevice __result)
            {
                if (_playerID == 0 && Active && (__result == InputDevice.Keyboard || __result == InputDevice.Unknown)) __result = InputDevice.Xbox;
            }
        }
    }
}
