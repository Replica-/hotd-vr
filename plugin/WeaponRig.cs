using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using MegaPixel.ApplicationManagement;
using UnityEngine;

namespace HotdVrPlus
{
    /// <summary>
    /// Holds the gun in the player's hand: aim, two-handed steadying, gestures, recoil and moving parts.
    /// Aim lives on this transform. Recoil is applied to a child, so it never moves the aim.
    /// </summary>
    public class WeaponRig : MonoBehaviour
    {
        private class Feel
        {
            public string File;
            public float Kick, Climb, Strength, Seconds;
        }

        private static readonly Dictionary<WeaponType, Feel> Feels = new Dictionary<WeaponType, Feel>
        {
            [WeaponType.Pistol] = new Feel { File = "pistol", Kick = .022f, Climb = 9f, Strength = .65f, Seconds = .06f },
            [WeaponType.AssaultRifle] = new Feel { File = "assaultrifle", Kick = .012f, Climb = 1.8f, Strength = .45f, Seconds = .04f },
            [WeaponType.Crossbow] = new Feel { File = "crossbow", Kick = .010f, Climb = 2f, Strength = .5f, Seconds = .05f },
            [WeaponType.GrenadeLauncher] = new Feel { File = "grenadelauncher", Kick = .050f, Climb = 13f, Strength = 1f, Seconds = .18f },
            [WeaponType.StakeGun] = new Feel { File = "stakegun", Kick = .035f, Climb = 6f, Strength = .85f, Seconds = .12f },
        };

        /// <summary>The first one is the one you start with.</summary>
        public static readonly Dictionary<WeaponType, string[]> Versions = new Dictionary<WeaponType, string[]>
        {
            [WeaponType.Pistol] = new[] { "black", "standard", "compact", "hunter" },
            [WeaponType.AssaultRifle] = new[] { "black", "standard", "cqb", "marksman" },
            [WeaponType.Crossbow] = new[] { "standard", "scout", "tactical" },
            [WeaponType.GrenadeLauncher] = new[] { "black", "standard", "sawnoff", "heavy" },
            [WeaponType.StakeGun] = new[] { "black", "standard", "silver", "industrial" },
        };

        public static WeaponRig Instance;

        // Read by the tests.
        public WeaponType Shown { get; private set; } = WeaponType.Pistol;
        public WeaponModel Model => models.TryGetValue(Shown, out var m) ? m : null;
        public bool TwoHandHeld { get; private set; }
        public ClipReload Clips { get; private set; }
        public ShotEffects Effects { get; private set; }
        public OffHand Glove { get; private set; }
        public Ray AimRay { get; private set; }
        /// <summary>True while an eye is lined up behind the sights.</summary>
        public bool Sighted { get; private set; }
        /// <summary>What the sights are pointing at.</summary>
        public Vector3 SightPoint { get; private set; }

        public const float GrabRadius = 0.16f;
        private readonly Dictionary<WeaponType, WeaponModel> models = new Dictionary<WeaponType, WeaponModel>();
        private readonly Dictionary<WeaponType, string> loaded = new Dictionary<WeaponType, string>();
        private Transform recoil;
        private LineRenderer beam;
        private Transform dot;
        private Material laserMaterial;

        private Quaternion settled = Quaternion.identity, previousSettled = Quaternion.identity;
        private bool hasPose;
        private int filterFrame = -1;
        private float twoHandBlend, kick, climb, slide, slideShown, reloadTime = 1f, drumAngle, drumTarget;
        private bool wasReloading;
        private int lastAmmo;
        private float nextMaterialTry;

        public static void Create(Transform holder)
        {
            Instance = new GameObject("VrPlusRig").AddComponent<WeaponRig>();
            Instance.transform.SetParent(holder, false);
            Instance.Init();
        }

        private void Init()
        {
            Clips = new ClipReload(this);
            recoil = new GameObject("Recoil").transform;
            recoil.SetParent(transform, false);
            foreach (var type in Feels.Keys) LoadVersion(type);
            Effects = new ShotEffects(Plugin.ModelDir, recoil);
            try { Glove = new OffHand(this, Plugin.ModelDir); }
            catch (Exception e) { Plugin.Log.LogWarning("No hand to show: " + e.Message); }
            CreateLaser();
            Application.onBeforeRender += PlaceForRender;
            Plugin.Log.LogInfo($"Ready with {models.Count} of {Feels.Count} new weapon models.");
        }

        /// <summary>Loads the version chosen in the settings. Only one per weapon is kept in memory.</summary>
        private void LoadVersion(WeaponType type)
        {
            string version = Plugin.Version[type].Value;
            loaded[type] = version;   // also when it fails, so a missing file is not retried every frame
            string file = Feels[type].File + (version == "standard" ? "" : "_" + version);
            try
            {
                var model = WeaponModel.Load(Plugin.ModelDir, file, recoil);
                model.Root.SetActive(false);
                if (models.TryGetValue(type, out var old)) old.Destroy();
                models[type] = model;
                nextMaterialTry = 0;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Could not load {file}, keeping the gun as it was: {e.Message}");
            }
        }

        private void OnDestroy()
        {
            Clips.Cancel();
            Effects.Destroy();
            Glove?.Destroy();
            Application.onBeforeRender -= PlaceForRender;
            if (Instance == this) Instance = null;
        }

        // ---------------------------------------------------------------- per frame

        /// <summary>The guns, the empty shells and the glove.</summary>
        private IEnumerable<WeaponModel> AllModels => models.Values.Concat(Effects.Models).Concat(Glove != null ? Glove.Models : new WeaponModel[0]);

        private static HD_Player Player => HD_Player.Player1;
        public static HD_Weapon Current =>
            Player != null && Player.WeaponHolder != null ? Player.WeaponHolder.CurrentWeapon : null;

        /// <summary>True only while the player can actually shoot; menus and cutscenes keep their normal controls.</summary>
        public static bool InPlay =>
            Current != null && HD_GameManager.Instance != null && HD_GameManager.PlayerInputEnabled
            && !MP_ApplicationManager.IsPaused && !HD_Cutscene.IsCutsceneActive && HD_ReadyCheckPanel.PlayersReady
            && Player.HealthScript != null && !Player.HealthScript.HasDied;

        private void Update()
        {
            var hand = HandInput.Hand(HandInput.GunIsLeft);
            if (transform.parent != hand) transform.SetParent(hand, false);   // changed to the other hand
            var weapon = Current;
            var type = weapon != null ? Player.WeaponHolder.CurrentWeaponType : WeaponType.Pistol;
            if (loaded.TryGetValue(type, out var version) && version != Plugin.Version[type].Value) LoadVersion(type);
            Show(type);

            // Checked once a second: the game can unload its shader between levels, and searching for it is slow.
            if (Model != null && Time.unscaledTime > nextMaterialTry)
            {
                nextMaterialTry = Time.unscaledTime + 1f;
                if (!Model.HasFullMaterial && !WeaponModel.TryUpgrade(AllModels) && Model.MaterialLost)
                    foreach (var m in AllModels) m.UseBasic();
            }

            Bindings.Sample();
            UpdateOffHand(weapon);
            Animate(weapon, HandInput.Read(HandInput.GunIsLeft).Trigger);
        }

        private void LateUpdate()
        {
            Place();
            UpdateLaser();
            var weapon = Current;
            var head = HandInput.Head();
            Effects.Update(head != null ? head.position : transform.position, weapon != null ? weapon.TargetLayer.Mask : Physics.DefaultRaycastLayers);
        }

        private void PlaceForRender()
        {
            if (this == null) return;
            Place();          // the controllers are re-read just before rendering
            UpdateLaser();
        }

        private void Show(WeaponType type)
        {
            if (type == Shown && (Model == null || Model.Root.activeSelf)) return;
            foreach (var pair in models) pair.Value.Root.SetActive(pair.Key == type);
            Shown = type;
            Effects.Hide();
            TwoHandHeld = false;
            kick = climb = slide = slideShown = 0;
            reloadTime = 1f;
            wasReloading = false;
        }

        // ---------------------------------------------------------------- aim

        /// <summary>How a gun, or a clip, sits in this hand. Guns point along the hand's -up axis.</summary>
        public static Quaternion GunRotation(Transform hand) => hand.rotation * Quaternion.Euler(90f - Plugin.GripAngle.Value, 0f, 0f);

        public bool HasPart(WeaponType type, string part) => models.TryGetValue(type, out var m) && m.Part(part) != null;

        /// <summary>Metres from a point in the world to a point on the gun.</summary>
        public float DistanceTo(string anchor, Vector3 point) =>
            Vector3.Distance(point, transform.TransformPoint(Model.Anchor(anchor))) / transform.lossyScale.y;

        private void Place()
        {
            var hand = transform.parent;
            if (hand == null) return;
            Quaternion target = GunRotation(hand);

            var off = HandInput.Hand(!HandInput.GunIsLeft);
            float dt = Time.unscaledDeltaTime;
            bool newFrame = filterFrame != Time.frameCount;
            if (newFrame) twoHandBlend = Mathf.MoveTowards(twoHandBlend, TwoHandHeld ? 1f : 0f, dt / 0.12f);

            if (twoHandBlend > 0f && off != null && Model != null)
            {
                Vector3 fore = Model.Anchor("foregrip");
                Vector3 toOff = off.position - hand.position;
                // Pistols are cupped, not steered: the hands are too close together to give a direction.
                if (fore.z > 0.12f && toOff.sqrMagnitude > 0.01f)
                {
                    var steered = Quaternion.FromToRotation(target * fore, toOff) * target;
                    if (Quaternion.Angle(steered, target) < 60f)
                        target = Quaternion.Slerp(target, steered, twoHandBlend);
                }
            }

            // Filter from the same starting point for both passes of a frame, so it is applied once.
            if (newFrame) { previousSettled = settled; filterFrame = Time.frameCount; }
            float smoothing = Mathf.Clamp01(Plugin.Smoothing.Value * (1f + 0.5f * twoHandBlend + (Sighted ? 0.6f : 0f)));
            if (!hasPose || smoothing <= 0f) settled = target;
            else
            {
                float speed = Mathf.InverseLerp(0.3f, 4f, Quaternion.Angle(previousSettled, target));
                float rate = Mathf.Lerp(Mathf.Lerp(60f, 9f, smoothing), 150f, speed);
                settled = Quaternion.Slerp(previousSettled, target, 1f - Mathf.Exp(-rate * dt));
            }
            hasPose = true;

            transform.SetPositionAndRotation(hand.position, settled);
            recoil.localPosition = new Vector3(0, 0, -kick);
            recoil.localRotation = Quaternion.Euler(-climb, 0, 0);
            Vector3 muzzle = Model != null ? Model.Anchor("muzzle") : Vector3.zero;
            Vector3 from = transform.TransformPoint(muzzle);
            Sighted = Plugin.SightAim.Value && Model != null && EyeBehindSights();
            AimRay = new Ray(from, Sighted ? SightedDirection(from, muzzle.z) : transform.forward);
            Glove?.Place(Current, slideShown, newFrame);
        }

        private bool EyeBehindSights()
        {
            Vector3 sight = Model.Anchor("sight");
            float reach = Sighted ? 0.045f : 0.03f;   // easier to stay lined up than to become lined up
            foreach (var eye in HandInput.Eyes())
            {
                Vector3 p = transform.InverseTransformPoint(eye) - sight;
                if (p.z < -0.02f && p.z > -0.75f && new Vector2(p.x, p.y).magnitude < reach) return true;
            }
            return false;
        }

        /// <summary>The sights sit above the barrel, so turn the shot slightly to land where they point.</summary>
        private Vector3 SightedDirection(Vector3 from, float muzzleZ)
        {
            var line = new Ray(transform.TransformPoint(Model.Anchor("sight")), transform.forward);
            float distance = 40f;
            var weapon = Current;
            if (weapon != null && Physics.Raycast(line, out var hit, weapon.Range, weapon.TargetLayer.Mask, QueryTriggerInteraction.Ignore))
                distance = hit.distance;
            SightPoint = line.GetPoint(distance);
            // Something touching the muzzle would need an absurd angle; shoot straight instead.
            float clear = (muzzleZ - Model.Anchor("sight").z) * transform.lossyScale.z + 0.3f;
            return distance > clear ? (SightPoint - from).normalized : transform.forward;
        }

        /// <summary>The ray for a shot. Starts further back when an enemy is already closer than the muzzle.</summary>
        public Ray ShotRay(HD_Weapon weapon)
        {
            var ray = AimRay;
            Vector3 muzzle = Model != null ? Model.Anchor("muzzle") : Vector3.zero;
            Vector3 behind = transform.TransformPoint(new Vector3(muzzle.x, muzzle.y, -0.25f));
            float length = Vector3.Distance(behind, ray.origin) + 0.02f;
            if (Physics.Raycast(behind, ray.direction, out var hit, length, weapon.TargetLayer.Mask, QueryTriggerInteraction.Ignore)
                && HD_HitPoint.FindAttackable(hit.collider) != null)
                ray.origin = behind;
            return ray;
        }

        // ---------------------------------------------------------------- gestures

        /// <summary>Everything the buttons do while playing. Called from the game's own input update.</summary>
        public void HandleButtons(HD_Player player, Func<bool> autoReloadDue)
        {
            var weapon = Current;
            bool vr = Bindings.Down(VrAction.VrOptions);
            if (vr || Bindings.Down(VrAction.Pause)) { if (HD_GameManager.Pause()) { VrPad.IgnoreHeld(); StartCoroutine(OpenOptions(vr)); } return; }

            bool offScreen = PointsOffScreen();
            bool shared = Bindings.Get(VrAction.Reload) == Bindings.Get(VrAction.Fire);
            bool clips = Clips.Handles(weapon);
            // On a shared button, off screen means reload and on screen means fire.
            bool mayFire = !shared || !offScreen;
            if (Bindings.Down(VrAction.Reload) && (offScreen || (clips && !shared)))
            {
                if (clips) Clips.Eject(weapon);
                else if (NeedsReload(weapon)) Reload();
            }
            else if (!clips && autoReloadDue()) player.HandleReloading();
            if (clips && Bindings.Down(VrAction.ReleaseSlide)) Clips.ReleaseSlide(weapon);

            bool shoot = player.HasAutoFire() ? Bindings.Held(VrAction.Fire) : Bindings.Down(VrAction.Fire);
            if (shoot && mayFire) player.HandleShooting();
            else player.HandleNotShooting();

            if (Bindings.Down(VrAction.NextWeapon)) Switch(() => player.HandleWeaponSwitching(1));
            else if (Bindings.Down(VrAction.PreviousWeapon)) Switch(() => player.HandleWeaponSwitching(-1));
            else if (Bindings.Down(VrAction.NextVersion)) Switch(NextVersion);
            else if (Bindings.Down(VrAction.SelectPistol)) Switch(() => player.HandleWeaponSelection(WeaponType.Pistol));
            else if (Bindings.Down(VrAction.SelectAssaultRifle)) Switch(() => player.HandleWeaponSelection(WeaponType.AssaultRifle));
            else if (Bindings.Down(VrAction.SelectCrossbow)) Switch(() => player.HandleWeaponSelection(WeaponType.Crossbow));
            else if (Bindings.Down(VrAction.SelectGrenadeLauncher)) Switch(() => player.HandleWeaponSelection(WeaponType.GrenadeLauncher));
            else if (Bindings.Down(VrAction.SelectStakeGun)) Switch(() => player.HandleWeaponSelection(WeaponType.StakeGun));
            if (Bindings.Down(VrAction.Flashlight)) player.ToggleFlashlight();
        }

        /// <summary>Straight to the options. Going back from there leads to the pause menu.</summary>
        private static IEnumerator OpenOptions(bool vr)
        {
            float until = Time.unscaledTime + 4;
            while (Time.unscaledTime < until && MP_ApplicationManager.IsPaused)
            {
                yield return null;
                // The menu opens itself first; before that it ignores requests.
                if (!MP_MenuNavigationManager.IsMainMenuOpened() || MP_MenuNavigationManager.GetOpenedMenu().State != MP_Menu.MenuState.Open) continue;
                var options = MP_MenuNavigationManager.GetOpenedMenu().NavigationManager.GetComponentInChildren<HD_OptionsMenu>(true);
                if (options == null) yield break;
                options.Open();
                // The options open on the tab used last. Asking again in the middle of a change starts that over, so give it time.
                while (vr && Time.unscaledTime < until && MP_ApplicationManager.IsPaused && !VrMenu.Shown(options))
                {
                    bool asked = VrMenu.Show(options);
                    for (float wait = Time.unscaledTime + (asked ? 0.6f : 0.05f); Time.unscaledTime < wait && !VrMenu.Shown(options);) yield return null;
                }
                yield break;
            }
        }

        private static void Switch(Action how)
        {
            how();
            HandInput.Pulse(HandInput.GunIsLeft, 0.3f, 0.03f);
        }

        private void NextVersion()
        {
            if (Model == null) return;
            var all = Versions[Shown];
            Plugin.Version[Shown].Value = all[(Array.IndexOf(all, Plugin.Version[Shown].Value) + 1) % all.Length];   // also saves the choice
        }

        /// <summary>The cabinet's "shoot outside the screen": the gun points well away from where you look.</summary>
        public bool PointsOffScreen()
        {
            var head = HandInput.Head();
            return head != null && Vector3.Angle(transform.forward, head.forward) > Plugin.OffScreenAngle.Value;
        }

        private void UpdateOffHand(HD_Weapon weapon)
        {
            var off = HandInput.Hand(!HandInput.GunIsLeft);
            bool holding = Bindings.Grabbing;
            if (!InPlay || off == null || Model == null) { TwoHandHeld = false; Clips.Cancel(); return; }
            if (!holding) TwoHandHeld = false;
            else if (Bindings.GrabDown && !Clips.TryGrab(weapon, off))
            {
                if (Plugin.TwoHanded.Value && DistanceTo("foregrip", off.position) < GrabRadius)
                {
                    TwoHandHeld = true;
                    HandInput.Pulse(!HandInput.GunIsLeft, 0.25f, 0.03f);
                }
                else if (Plugin.EitherHand.Value && !Clips.HoldingClip && HandInput.Read(!HandInput.GunIsLeft).Trigger > 0.55f)
                {
                    Plugin.LeftHanded.Value = !Plugin.LeftHanded.Value;
                    return;
                }
            }
            Clips.Update(weapon, off, holding, !TwoHandHeld);
        }

        private static bool NeedsReload(HD_Weapon w) => w != null && !w.IsReloading && w.Ammo < w.MagazineSize;

        private void Reload()
        {
            Player.HandleReloading();
            HandInput.Pulse(!HandInput.GunIsLeft, 0.4f, 0.05f);
        }

        // ---------------------------------------------------------------- feel

        public void OnFired(HD_Weapon weapon)
        {
            Clips.OnFired(weapon);
            if (!Feels.TryGetValue(weapon.WeaponType, out var feel)) return;
            float brace = TwoHandHeld ? 0.6f : 1f;
            kick = Mathf.Min(kick + feel.Kick * brace * Plugin.RecoilAmount.Value, feel.Kick * 2f);
            climb = Mathf.Min(climb + feel.Climb * brace * Plugin.RecoilAmount.Value, feel.Climb * 2f);
            slide = 1f;
            drumTarget += 60f;
            if (Model != null && Shown == weapon.WeaponType) Effects.Fire(Shown, Model);
            if (!Plugin.HapticsOn.Value) return;
            HandInput.Pulse(HandInput.GunIsLeft, feel.Strength, feel.Seconds);
            if (TwoHandHeld) HandInput.Pulse(!HandInput.GunIsLeft, feel.Strength * 0.6f, feel.Seconds);
        }

        public void OnDryFire()
        {
            if (Plugin.HapticsOn.Value) HandInput.Pulse(HandInput.GunIsLeft, 0.2f, 0.015f);
        }

        private void Animate(HD_Weapon weapon, float trigger)
        {
            float dt = Time.deltaTime;
            kick = Mathf.Lerp(kick, 0f, 1f - Mathf.Exp(-14f * dt));
            climb = Mathf.Lerp(climb, 0f, 1f - Mathf.Exp(-11f * dt));
            slide = Mathf.MoveTowards(slide, 0f, dt / 0.09f);
            drumAngle = Mathf.MoveTowards(drumAngle, drumTarget, 500f * dt);
            if (drumAngle >= 360f && drumTarget >= 360f) { drumAngle -= 360f; drumTarget -= 360f; }

            bool reloading = weapon != null && weapon.IsReloading;
            if (reloading && !wasReloading)
            {
                reloadTime = 0f;
                if (Model != null) Effects.Reload(Shown, Model);
            }
            // A gun that is refilled at once never says it is reloading.
            int ammo = weapon != null ? weapon.Ammo : 0;
            if (ammo > lastAmmo && Model != null) Effects.Reload(Shown, Model);
            lastAmmo = ammo;
            wasReloading = reloading;
            float length = weapon != null ? Mathf.Max(weapon.ReloadTime, 0.1f) : 1f;
            reloadTime = reloading ? Mathf.Min(reloadTime + dt / length, 0.98f) : 1f;

            var model = Model;
            if (model == null) return;
            bool empty = weapon != null && weapon.Ammo <= 0;

            Rotate(model, "trigger", Quaternion.Euler(Mathf.Clamp01(trigger) * 18f, 0, 0));
            // The slide and bolt stay locked back while the gun is empty.
            bool clips = Clips.Handles(weapon);
            slideShown = Mathf.MoveTowards(slideShown, empty ? 1f : Clips.SlideShown(weapon), dt / 0.05f);
            float back = Mathf.Max(slide, slideShown);
            Shift(model, "slide", new Vector3(0, 0, -0.034f * back));
            Shift(model, "bolt", new Vector3(0, 0, -0.045f * back));
            Rotate(model, "hammer", Quaternion.Euler(-28f * back, 0, 0));
            Rotate(model, "drum", Quaternion.Euler(0, 0, drumAngle));
            Rotate(model, "gauge", Quaternion.Euler(-120f + 240f * Fill(weapon), 0, 0));

            // Magazine drops out in the first half of the reload and is pushed home in the second.
            float gone = reloadTime >= 1f ? 0f : 1f - Mathf.Abs(reloadTime * 2f - 1f);
            Shift(model, "mag", new Vector3(0, -0.16f * Mathf.SmoothStep(0, 1, gone), -0.03f * gone));
            var clip = model.Part("mag");
            if (clip != null) clip.gameObject.SetActive(!clips || Clips.ClipIn(Shown));

            // The bolt or stake is only there while one is loaded and ready.
            bool chambered = weapon == null || (weapon.Ammo > 0 && weapon.IsReady && !reloading);
            var round = model.Part("round");
            if (round != null) round.gameObject.SetActive(chambered);
            var cord = model.Part("string");
            if (cord != null) cord.localScale = new Vector3(1, 1, chambered ? 1f : 0.05f);
        }

        private static float Fill(HD_Weapon w) => w == null || w.MagazineSize <= 0 ? 1f : (float)w.Ammo / w.MagazineSize;

        private static void Shift(WeaponModel m, string part, Vector3 by)
        {
            var t = m.Part(part);
            if (t != null) t.localPosition = m.Pivots[part] + by;
        }

        private static void Rotate(WeaponModel m, string part, Quaternion by)
        {
            var t = m.Part(part);
            if (t != null) t.localRotation = by;
        }

        // ---------------------------------------------------------------- laser

        private void CreateLaser()
        {
            var shader = Shader.Find("HDRP/Unlit") ?? Shader.Find("Sprites/Default") ?? Shader.Find("UI/Default");
            if (shader == null) { Plugin.Log.LogWarning("No unlit shader found, so the laser is off."); return; }
            laserMaterial = new Material(shader) { name = "VrPlus_Laser" };
            var red = new Color(1f, 0.04f, 0.03f, 1f);
            foreach (var p in new[] { "_UnlitColor", "_Color", "_BaseColor" })
                if (laserMaterial.HasProperty(p)) laserMaterial.SetColor(p, red);

            var beamObject = new GameObject("LaserBeam");
            beamObject.transform.SetParent(transform, false);
            beam = beamObject.AddComponent<LineRenderer>();
            beam.sharedMaterial = laserMaterial;
            beam.startColor = beam.endColor = red;
            beam.startWidth = beam.endWidth = 0.002f;
            beam.positionCount = 2;
            beam.useWorldSpace = true;
            beam.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

            var ball = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Destroy(ball.GetComponent<Collider>());
            ball.name = "LaserDot";
            ball.transform.SetParent(transform, false);
            var r = ball.GetComponent<MeshRenderer>();
            r.sharedMaterial = laserMaterial;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            dot = ball.transform;
        }

        private void UpdateLaser()
        {
            if (VrRig.Instance != null && VrPanel.Instance != null) Patches.MoveCrosshair(Plugin.Laser.Value == LaserMode.Normal && InPlay && !Sighted, AimedAt());
            if (beam == null) return;
            var mode = Plugin.Laser.Value;
            var weapon = Current;
            if (Sighted && InPlay)
            {
                // Down the sights the laser would only be in the way. Optics get their aiming dot instead.
                beam.enabled = false;
                bool optic = Model.Anchors.ContainsKey("optic");
                dot.gameObject.SetActive(optic);
                if (optic) PlaceDot(SightPoint, transform.forward, 0.009f);
                return;
            }
            bool on = (mode == LaserMode.Dot || mode == LaserMode.Beam) && InPlay;
            Vector3 end = AimRay.GetPoint(40f);
            bool landed = on && Physics.Raycast(AimRay, out var hit, weapon.Range, weapon.TargetLayer.Mask, QueryTriggerInteraction.Ignore)
                          && Use(hit.point, ref end);
            dot.gameObject.SetActive(landed);
            beam.enabled = on && mode == LaserMode.Beam;
            if (landed) PlaceDot(end, AimRay.direction, 0.010f);
            if (beam.enabled) { beam.SetPosition(0, AimRay.origin); beam.SetPosition(1, end); }
        }

        private Vector3 AimedAt()
        {
            var weapon = Current;
            return weapon != null && Physics.Raycast(AimRay, out var hit, weapon.Range, weapon.TargetLayer.Mask, QueryTriggerInteraction.Ignore) ? hit.point : AimRay.GetPoint(40f);
        }

        private void PlaceDot(Vector3 at, Vector3 direction, float apparent)
        {
            dot.position = at - direction * 0.01f;
            // Same apparent size at any range.
            float size = Mathf.Clamp(Vector3.Distance(AimRay.origin, at) * apparent, 0.004f, 0.2f);
            Vector3 s = transform.lossyScale;
            dot.localScale = new Vector3(size / s.x, size / s.y, size / s.z);
        }

        private static bool Use(Vector3 point, ref Vector3 end) { end = point; return true; }
    }
}
