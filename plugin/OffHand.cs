using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace HotdVrPlus
{
    /// <summary>
    /// The hand without the gun, in a leather glove. It is there for reloading: it follows the controller,
    /// closes round a clip and pulls the slide. It is not shown while it only steadies the gun. Also the pouch with spare clips at the waist.
    /// </summary>
    public class OffHand
    {
        private class Grip { public Vector3[] Points, Normals; public Vector4[] Tangents; }

        private static readonly string[] Names = { "open", "clip", "slide", "fore" };
        private readonly WeaponRig rig;
        private readonly WeaponModel model;
        private readonly Grip[] grips;
        private readonly float[] amount = { 1, 0, 0, 0 };
        private readonly Transform hand, pouch;
        private readonly Mesh mesh;
        private readonly MeshFilter spare;
        private readonly Vector3[] points, normals;
        private readonly Vector4[] tangents;
        private string doing = "";
        private Vector3 fromPlace, shownPlace;
        private Quaternion fromTurn = Quaternion.identity, shownTurn = Quaternion.identity;
        private float eased = 1, waistYaw;
        private bool waistKnown;

        // Read by the rig and the tests.
        public IEnumerable<WeaponModel> Models => new[] { model };
        public string Doing => doing;
        public Transform Hand => hand;
        public Transform Pouch => pouch;

        public OffHand(WeaponRig rig, string dir)
        {
            this.rig = rig;
            model = WeaponModel.Load(dir, "glove", null, true);
            UnityEngine.Object.DontDestroyOnLoad(model.Root);
            grips = Names.Select(n =>
            {
                var m = model.Part(n).GetComponent<MeshFilter>().sharedMesh;
                return new Grip { Points = m.vertices, Normals = m.normals, Tangents = m.tangents };
            }).ToArray();
            foreach (var n in Names.Skip(1)) model.Part(n).gameObject.SetActive(false);
            hand = model.Part("open");
            mesh = hand.GetComponent<MeshFilter>().sharedMesh;
            mesh.MarkDynamic();
            mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 0.4f);   // fits every grip
            points = mesh.vertices; normals = mesh.normals; tangents = mesh.tangents;
            pouch = model.Part("pouch");
            var clip = new GameObject("SpareClip");
            clip.transform.SetParent(pouch.parent, false);
            spare = clip.AddComponent<MeshFilter>();
            clip.AddComponent<MeshRenderer>();
            model.Root.SetActive(false);
        }

        public void Destroy()
        {
            if (spare != null) spare.sharedMesh = null;   // that one belongs to the gun
            model.Destroy();
        }

        /// <summary>Every time the gun is placed. The first time in a frame also moves things along.</summary>
        public void Place(HD_Weapon weapon, float slideBack, bool newFrame)
        {
            var off = HandInput.Hand(!HandInput.GunIsLeft);
            // Only for changing clips: an arcade reload needs no second hand.
            bool show = WeaponRig.InPlay && off != null && rig.Model != null && rig.Clips.Handles(weapon);
            if (model.Root.activeSelf != show) model.Root.SetActive(show);
            if (!show) { doing = ""; waistKnown = false; return; }

            float dt = newFrame ? Time.unscaledDeltaTime : 0;
            Vector3 scale = off.lossyScale;
            string now = Where(weapon, off, slideBack, out var place, out var turn, out int grip);
            if (now != doing)
            {
                // Slide over from where it was, instead of jumping.
                eased = doing == "" ? 1 : 0;
                fromPlace = off.InverseTransformPoint(shownPlace); fromTurn = Quaternion.Inverse(off.rotation) * shownTurn;
                doing = now;
            }
            eased = Mathf.MoveTowards(eased, 1, dt / 0.12f);
            float s = Mathf.SmoothStep(0, 1, eased);
            shownPlace = Vector3.Lerp(off.TransformPoint(fromPlace), place, s);
            shownTurn = Quaternion.Slerp(off.rotation * fromTurn, turn, s);
            hand.SetPositionAndRotation(shownPlace, shownTurn);
            // The glove is a left one. Its mirror image is a right one.
            hand.localScale = Vector3.Scale(scale, new Vector3(HandInput.GunIsLeft ? -1 : 1, 1, 1));
            if (newFrame) Bend(grip, dt);
            // No hands on the gun itself, not even the one that steadies it.
            bool seen = doing != "gun";
            if (hand.gameObject.activeSelf != seen) hand.gameObject.SetActive(seen);
            PlacePouch(weapon, scale, dt);
        }

        private static Vector3 Mirror(Vector3 v) => HandInput.GunIsLeft ? new Vector3(-v.x, v.y, v.z) : v;
        private static Quaternion Facing(Vector3 fingers, Vector3 thumb) => Quaternion.LookRotation(Mirror(fingers), Mirror(thumb));

        /// <summary>What the hand is doing, and with that where it is seen and which grip it has.</summary>
        private string Where(HD_Weapon weapon, Transform off, float slideBack, out Vector3 place, out Quaternion turn, out int grip)
        {
            var gun = rig.transform;
            var clips = rig.Clips;
            if (clips.PullingSlide)
            {
                Vector3 at = rig.Model.Anchor("rack");
                grip = 2;
                bool top = Mathf.Abs(at.x) < 0.01f;
                if (top)
                {
                    // Over the top of the slide: palm down, fingers down the far side, thumb towards you.
                    at += Mirror(new Vector3(-0.020f, 0.006f, 0.012f)) + new Vector3(0, 0, -0.034f * slideBack);
                    turn = gun.rotation * Facing(new Vector3(0.96f, 0.14f, 0.20f), new Vector3(0.20f, 0, -0.96f));
                }
                else
                {
                    // A handle on the right side: from underneath, with the fingers hooked over it.
                    at += new Vector3(0.012f, -0.045f, -0.012f - 0.045f * slideBack);
                    turn = gun.rotation * (HandInput.GunIsLeft ? Quaternion.LookRotation(new Vector3(0, .85f, .5f), new Vector3(0, -.5f, .85f))
                        : Quaternion.LookRotation(new Vector3(0, .85f, .5f), new Vector3(0, -.5f, .85f)));
                }
                place = gun.TransformPoint(at);
                return top ? "slide" : "bolt";
            }
            if (rig.TwoHandHeld)
            {
                Vector3 at = rig.Model.Anchor("foregrip");
                grip = 3;
                bool pistol = at.z <= 0.12f;
                if (pistol) turn = gun.rotation;   // cupped round the grip
                else
                {
                    at += new Vector3(0, 0.020f, 0);   // from underneath
                    turn = gun.rotation * Facing(new Vector3(0.80f, 0, 0.60f), new Vector3(-0.60f, 0, 0.80f));
                }
                place = gun.TransformPoint(at);
                return "gun";
            }
            if (clips.Carried != null)
            {
                // Low on the clip, so its top is free to go in.
                Vector3 half = Vector3.Scale(clips.ClipSize, off.lossyScale) * 0.5f;
                turn = clips.Carried.rotation;
                float side = HandInput.GunIsLeft ? -1 : 1;
                place = off.position + turn * new Vector3((0.022f * off.lossyScale.x - half.x) * side, -half.y * 0.6f, half.z - 0.036f * off.lossyScale.z);
                grip = 1;
                return "clip";
            }
            place = off.position;
            turn = WeaponRig.GunRotation(off);
            grip = Bindings.Grabbing ? 3 : 0;
            return "free";
        }

        private void Bend(int grip, float dt)
        {
            bool changed = false;
            for (int i = 0; i < amount.Length; i++)
            {
                float to = Mathf.MoveTowards(amount[i], i == grip ? 1 : 0, dt / 0.10f);
                changed |= to != amount[i];
                amount[i] = to;
            }
            if (!changed) return;
            float all = amount.Sum();
            for (int p = 0; p < points.Length; p++)
            {
                Vector3 at = Vector3.zero, up = Vector3.zero; Vector4 along = Vector4.zero;
                for (int i = 0; i < amount.Length; i++)
                {
                    float w = amount[i] / all;
                    if (w == 0) continue;
                    var g = grips[i];
                    at += g.Points[p] * w; up += g.Normals[p] * w; along += g.Tangents[p] * w;
                }
                along.w = grips[0].Tangents[p].w;
                points[p] = at; normals[p] = up; tangents[p] = along;
            }
            mesh.SetVertices(points); mesh.SetNormals(normals); mesh.SetTangents(tangents);
        }

        /// <summary>Hangs at the hip on the side of this hand, in the middle of where a clip can be taken.</summary>
        private void PlacePouch(HD_Weapon weapon, Vector3 scale, float dt)
        {
            var head = HandInput.Head();
            bool show = head != null && rig.Clips.Handles(weapon);
            if (pouch.gameObject.activeSelf != show) { pouch.gameObject.SetActive(show); spare.gameObject.SetActive(show); }
            if (!show) return;

            // Hips follow the head only when it turns far, and looking down does not turn them.
            Vector3 way = Vector3.ProjectOnPlane(head.forward + head.up * Mathf.Clamp(-head.forward.y, 0, 1), Vector3.up);
            float yaw = Quaternion.LookRotation(way.sqrMagnitude > 1e-4f ? way : head.up).eulerAngles.y;
            if (!waistKnown) { waistYaw = yaw; waistKnown = true; }
            float apart = Mathf.DeltaAngle(waistYaw, yaw);
            if (Mathf.Abs(apart) > 30) waistYaw = Mathf.LerpAngle(waistYaw, yaw - Mathf.Sign(apart) * 30, 1 - Mathf.Exp(-8 * dt));
            var hips = Quaternion.Euler(0, waistYaw, 0);
            Vector3 at = head.position + hips * Vector3.Scale(Mirror(new Vector3(-0.17f, -Plugin.WaistDrop.Value, 0.14f)), scale);

            var part = rig.Model.Part("mag");
            var clip = part.GetComponent<MeshFilter>().sharedMesh;
            if (spare.sharedMesh != clip) spare.sharedMesh = clip;
            var look = part.GetComponent<MeshRenderer>().sharedMaterial;
            var r = spare.GetComponent<MeshRenderer>();
            if (r.sharedMaterial != look) r.sharedMaterial = look;
            Vector3 size = clip.bounds.size;
            pouch.SetPositionAndRotation(at, hips * Quaternion.Euler(-8, 0, 0));
            // Made for a pistol clip of 30 x 109 x 62 mm.
            pouch.localScale = Vector3.Scale(scale, Mirror(new Vector3(1, Mathf.Max(1, size.y / 0.125f), Mathf.Max(1, size.z / 0.064f))));
            var t = spare.transform;
            t.localScale = scale;
            t.rotation = pouch.rotation;
            t.position = at + pouch.rotation * Vector3.Scale(new Vector3(0, size.y * 0.22f, 0) - clip.bounds.center, scale);
            bool full = rig.Clips.Carried == null;
            if (spare.gameObject.activeSelf != full) spare.gameObject.SetActive(full);
        }
    }
}
