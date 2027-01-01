"""Builds one weapon: models it, bakes PBR textures, renders a preview, exports for the plugin.

blender -b --factory-startup -P build_weapons.py -- <weapon> <outdir> [--variant name] [--preview-only] [--size 2048]

Blender axes: +Y is the barrel direction, +Z is up, the origin is the middle of the grip. Metres.
"""
import json
import math
import os
import struct
import sys

import bmesh
import bpy
from mathutils import Matrix, Vector

argv = sys.argv[sys.argv.index("--") + 1:]
WEAPON, OUT = argv[0], argv[1]
PREVIEW_ONLY = "--preview-only" in argv
VARIANT = argv[argv.index("--variant") + 1] if "--variant" in argv else "standard"
NAME = WEAPON if VARIANT == "standard" else f"{WEAPON}_{VARIANT}"
SIZE = int(argv[argv.index("--size") + 1]) if "--size" in argv else 2048
os.makedirs(OUT, exist_ok=True)

bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene
PARTS = {}    # part name -> list of objects
PIVOTS = {}   # part name -> pivot
ANCHORS = {}  # name -> (x, y, z)


# ---------------------------------------------------------------- materials
def make_material(name, color, metallic, rough, wear_color=None, wear=0.0, noise=0.12,
                  scale=60.0, bump=0.02, stretch=(1, 1, 1), color2=None, emit=0.0):
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    nt = m.node_tree
    nt.nodes.clear()
    N, L = nt.nodes.new, nt.links.new
    out = N("ShaderNodeOutputMaterial"); out.name = "OUT"
    bsdf = N("ShaderNodeBsdfPrincipled"); bsdf.name = "BSDF"
    coord = N("ShaderNodeTexCoord")
    mp = N("ShaderNodeMapping"); mp.inputs["Scale"].default_value = stretch
    L(coord.outputs["Object"], mp.inputs["Vector"])
    tex = N("ShaderNodeTexNoise")
    tex.inputs["Scale"].default_value = scale
    tex.inputs["Detail"].default_value = 6
    L(mp.outputs["Vector"], tex.inputs["Vector"])

    base = N("ShaderNodeMix"); base.data_type = "RGBA"
    c2 = color2 or tuple(c * (1 - noise * 2.5) for c in color)
    base.inputs[6].default_value = (*c2, 1)
    base.inputs[7].default_value = (*color, 1)
    ramp = N("ShaderNodeMapRange")
    ramp.inputs["From Min"].default_value = 0.38
    ramp.inputs["From Max"].default_value = 0.62
    L(tex.outputs["Fac"] if "Fac" in tex.outputs else tex.outputs[0], ramp.inputs["Value"])
    L(ramp.outputs["Result"], base.inputs[0])

    # Edge wear: how far the rounded normal leans away from the real one.
    bev = N("ShaderNodeBevel"); bev.samples = 8; bev.inputs["Radius"].default_value = 0.0016
    geo = N("ShaderNodeNewGeometry")
    dot = N("ShaderNodeVectorMath"); dot.operation = "DOT_PRODUCT"
    L(bev.outputs["Normal"], dot.inputs[0]); L(geo.outputs["Normal"], dot.inputs[1])
    edge = N("ShaderNodeMapRange")
    edge.inputs["From Min"].default_value = 0.995
    edge.inputs["From Max"].default_value = 0.93
    L(dot.outputs["Value"], edge.inputs["Value"])
    scratch = N("ShaderNodeMath"); scratch.operation = "MULTIPLY"
    L(edge.outputs["Result"], scratch.inputs[0]); L(ramp.outputs["Result"], scratch.inputs[1])
    amount = N("ShaderNodeMath"); amount.operation = "MULTIPLY"
    amount.inputs[1].default_value = wear
    L(scratch.outputs["Value"], amount.inputs[0])

    worn = N("ShaderNodeMix"); worn.data_type = "RGBA"
    L(amount.outputs["Value"], worn.inputs[0])
    L(base.outputs[2], worn.inputs[6])
    worn.inputs[7].default_value = (*(wear_color or color), 1)

    rmix = N("ShaderNodeMapRange")
    rmix.inputs["To Min"].default_value = min(1, rough + noise)
    rmix.inputs["To Max"].default_value = max(0.05, rough - noise)
    L(ramp.outputs["Result"], rmix.inputs["Value"])

    bmp = N("ShaderNodeBump")
    bmp.inputs["Strength"].default_value = min(1.0, bump * 8)
    bmp.inputs["Distance"].default_value = 0.0004
    L(tex.outputs["Fac"] if "Fac" in tex.outputs else tex.outputs[0], bmp.inputs["Height"])
    L(bev.outputs["Normal"], bmp.inputs["Normal"])

    L(worn.outputs[2], bsdf.inputs["Base Color"])
    bsdf.inputs["Metallic"].default_value = metallic
    L(rmix.outputs["Result"], bsdf.inputs["Roughness"])
    L(bmp.outputs["Normal"], bsdf.inputs["Normal"])
    if emit:
        bsdf.inputs["Emission Color"].default_value = (*color, 1)
        bsdf.inputs["Emission Strength"].default_value = emit
    L(bsdf.outputs["BSDF"], out.inputs["Surface"])

    met = N("ShaderNodeValue"); met.outputs[0].default_value = metallic
    em = N("ShaderNodeEmission"); em.name = "EMIT"
    m["bake"] = json.dumps({"color": [worn.name, 2], "metal": [met.name, 0], "rough": [rmix.name, 0]})
    return m


STEEL = (0.55, 0.55, 0.56)
M = {
    "gunmetal": make_material("gunmetal", (0.045, 0.05, 0.058), 0.9, 0.38, STEEL, 0.85),
    "steel": make_material("steel", (0.42, 0.43, 0.45), 1.0, 0.3, (0.8, 0.8, 0.8), 0.6, stretch=(1, .15, 1)),
    "polymer": make_material("polymer", (0.02, 0.021, 0.023), 0.0, 0.62, (0.09, 0.09, 0.09), 0.5, scale=400, bump=0.05),
    "olive": make_material("olive", (0.075, 0.085, 0.045), 0.0, 0.6, (0.3, 0.3, 0.27), 0.6, scale=90),
    "wood": make_material("wood", (0.23, 0.095, 0.035), 0.0, 0.42, (0.42, 0.24, 0.12), 0.5, scale=45,
                          bump=0.05, stretch=(4, .35, 4), color2=(0.085, 0.03, 0.012)),
    "palewood": make_material("palewood", (0.52, 0.35, 0.19), 0.0, 0.65, (0.65, 0.5, 0.32), 0.4, scale=50,
                              bump=0.06, stretch=(4, .3, 4), color2=(0.3, 0.18, 0.085)),
    "brass": make_material("brass", (0.62, 0.40, 0.13), 1.0, 0.28, (0.85, 0.65, 0.3), 0.5),
    "red": make_material("red", (0.38, 0.018, 0.012), 0.1, 0.42, STEEL, 0.9),
    "rubber": make_material("rubber", (0.012, 0.012, 0.012), 0.0, 0.85, scale=250, bump=0.08),
    "pewter": make_material("pewter", (0.215, 0.20, 0.172), 0.65, 0.52, (0.55, 0.53, 0.49), 0.9, noise=0.13, scale=75, bump=0.05, color2=(0.125, 0.117, 0.10)),
    "walnut": make_material("walnut", (0.125, 0.046, 0.021), 0.0, 0.58, (0.30, 0.14, 0.07), 0.8, scale=70,
                            bump=0.09, stretch=(2, 2, .6), color2=(0.042, 0.016, 0.009)),
    "slate": make_material("slate", (0.05, 0.053, 0.058), 0.75, 0.46, (0.38, 0.38, 0.39), 0.8, noise=0.08, scale=120, bump=0.03),
    "stipple": make_material("stipple", (0.016, 0.0165, 0.018), 0.0, 0.8, scale=900, bump=0.5),
    "dark": make_material("dark", (0.004, 0.004, 0.004), 0.0, 0.95),
    "glow": make_material("glow", (0.1, 1.0, 0.35), 0.0, 0.4, emit=2.0),
}

WOODGRAIN = dict(scale=45, bump=0.05, stretch=(4, .35, 4))
# weapon -> variant -> materials that replace the standard ones
SKINS = {
    "pistol": {
        "compact": {"steel": ((0.03, 0.032, 0.036), 0.95, 0.34, STEEL, 0.9), "wood": ((0.02, 0.021, 0.023), 0.0, 0.7),
                    "red": ((0.62, 0.40, 0.13), 1.0, 0.28)},
        "hunter": {"steel": ((0.66, 0.65, 0.62), 1.0, 0.18, (0.9, 0.9, 0.9), 0.4, dict(color2=(0.56, 0.55, 0.52))),
                   "wood": ((0.2, 0.035, 0.02), 0.0, 0.32, (0.4, 0.14, 0.08), 0.4, dict(WOODGRAIN, color2=(0.06, 0.01, 0.008))),
                   "red": ((0.75, 0.5, 0.16), 1.0, 0.22)},
    },
    "assaultrifle": {
        "cqb": {"olive": ((0.36, 0.26, 0.15), 0.0, 0.6, (0.5, 0.45, 0.36), 0.6, dict(scale=90)),
                "polymer": ((0.13, 0.09, 0.055), 0.0, 0.62, (0.3, 0.24, 0.17), 0.5, dict(scale=400, bump=0.05))},
        "marksman": {"olive": ((0.5, 0.52, 0.53), 0.0, 0.55, (0.12, 0.12, 0.12), 0.7, dict(scale=30, color2=(0.24, 0.26, 0.28))),
                     "red": ((0.02, 0.12, 0.42), 0.1, 0.4)},
    },
    "crossbow": {
        "scout": {"wood": ((0.45, 0.27, 0.12), 0.0, 0.45, (0.62, 0.45, 0.26), 0.5, dict(WOODGRAIN, color2=(0.24, 0.12, 0.045))),
                  "steel": ((0.34, 0.20, 0.09), 1.0, 0.36, (0.75, 0.5, 0.26), 0.7)},
        "tactical": {"wood": ((0.022, 0.024, 0.027), 0.0, 0.5, (0.12, 0.12, 0.12), 0.5, dict(scale=300, bump=0.05)),
                     "brass": ((0.05, 0.052, 0.058), 0.9, 0.35, STEEL, 0.8),
                     "limb": ((0.38, 0.018, 0.012), 0.1, 0.38, (0.05, 0.05, 0.05), 0.8)},
    },
    "grenadelauncher": {
        "sawnoff": {"olive": ((0.62, 0.36, 0.02), 0.1, 0.5, (0.2, 0.19, 0.18), 1.0, dict(scale=35)),
                    "red": ((0.012, 0.012, 0.012), 0.0, 0.55)},
        "heavy": {"olive": ((0.06, 0.075, 0.095), 0.85, 0.36, STEEL, 0.9)},
    },
    "stakegun": {
        "silver": {"wood": ((0.028, 0.02, 0.017), 0.0, 0.28, (0.13, 0.09, 0.07), 0.5, dict(WOODGRAIN, color2=(0.008, 0.006, 0.005))),
                   "brass": ((0.72, 0.72, 0.70), 1.0, 0.2, (0.92, 0.92, 0.9), 0.5)},
        "industrial": {"wood": ((0.6, 0.33, 0.02), 0.1, 0.5, (0.2, 0.19, 0.18), 1.0, dict(scale=35)),
                       "brass": ((0.36, 0.02, 0.014), 0.2, 0.42, STEEL, 0.9)},
    },
}
# The black guns. Dark grey and not very metallic: the levels are so dim that real black metal shows nothing but its outline.
BLACK = {"slate": ((0.058, 0.060, 0.065), 0.4, 0.46, (0.42, 0.42, 0.43), 0.8, dict(noise=0.08, scale=120, bump=0.03)),
         "gunmetal": ((0.044, 0.046, 0.051), 0.45, 0.40, (0.45, 0.45, 0.46), 0.85, dict(noise=0.08)),
         "polymer": ((0.030, 0.031, 0.033), 0.0, 0.55, (0.11, 0.11, 0.11), 0.6, dict(scale=400, bump=0.05)),
         "rubber": ((0.020, 0.020, 0.021), 0.0, 0.8, dict(scale=250, bump=0.08)),
         "stipple": ((0.024, 0.0245, 0.026), 0.0, 0.75, dict(scale=900, bump=0.5))}
for weapon in ("pistol", "assaultrifle", "grenadelauncher", "stakegun"):
    SKINS[weapon]["black"] = BLACK
M["limb"] = M["steel"]
if VARIANT != "standard":
    for key, spec in SKINS[WEAPON].get(VARIANT, {}).items():
        extra = spec[-1] if isinstance(spec[-1], dict) else {}
        M[key] = make_material(f"{key}_{VARIANT}", *(s for s in spec if not isinstance(s, dict)), **extra)


# ---------------------------------------------------------------- modelling helpers
def finish(bm, name, mat, part, bevel, segments=2):
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me); bm.free()
    ob = bpy.data.objects.new(name, me)
    scene.collection.objects.link(ob)
    me.materials.append(M[mat])
    ob["bevel"] = bevel
    ob["segments"] = segments
    PARTS.setdefault(part, []).append(ob)
    return ob


def prof(pts, width, mat, part="body", x=0.0, bevel=0.0015, segments=2):
    """Side profile given as (y, z) points, extruded across x."""
    bm = bmesh.new()
    a = [bm.verts.new((x - width / 2, y, z)) for y, z in pts]
    b = [bm.verts.new((x + width / 2, y, z)) for y, z in pts]
    bm.faces.new(a); bm.faces.new(list(reversed(b)))
    n = len(pts)
    for i in range(n):
        j = (i + 1) % n
        bm.faces.new((a[i], b[i], b[j], a[j]))
    return finish(bm, "prof", mat, part, bevel, segments)


def box(y0, y1, z0, z1, width, mat, part="body", x=0.0, bevel=0.0015, segments=2):
    return prof([(y0, z0), (y1, z0), (y1, z1), (y0, z1)], width, mat, part, x, bevel, segments)


def lathe(rings, mat, part="body", x=0.0, z=0.0, n=40, bevel=0.0, axis="Y", y=0.0):
    """Solid of revolution. rings: (distance along axis, radius)."""
    bm = bmesh.new()
    loops = []
    for d, r in rings:
        loop = []
        for i in range(n):
            t = 2 * math.pi * i / n
            c, s = r * math.cos(t), r * math.sin(t)
            p = {"Y": (x + c, y + d, z + s), "X": (x + d, y + c, z + s), "Z": (x + c, y + s, z + d)}[axis]
            loop.append(bm.verts.new(p))
        loops.append(loop)
    for a, b in zip(loops, loops[1:]):
        for i in range(n):
            bm.faces.new((a[i], a[(i + 1) % n], b[(i + 1) % n], b[i]))
    bm.faces.new(loops[0]); bm.faces.new(loops[-1])
    ob = finish(bm, "lathe", mat, part, bevel)
    return ob


def cyl(y0, y1, z, r, mat, part="body", x=0.0, n=40, chamfer=0.0008):
    c = min(chamfer, r * 0.4, abs(y1 - y0) * 0.3)
    return lathe([(y0, r - c), (y0 + c, r), (y1 - c, r), (y1, r - c)], mat, part, x, z, n)


def barrel(y0, y1, z, r, bore, mat, part="body", x=0.0, n=40, depth=0.05):
    c = min(0.0012, (r - bore) * 0.4)
    lathe([(y0, r), (y1 - c, r), (y1, r - c), (y1, bore + c * .5), (y1 - c, bore), (y1 - depth, bore)],
          mat, part, x, z, n)
    lathe([(y1 - depth, bore * 1.001), (y1 - depth + 0.0005, bore * 1.001)], "dark", part, x, z, n)


def cut(ob, cutter):
    for objs in PARTS.values():
        if cutter in objs:
            objs.remove(cutter)
    mod = ob.modifiers.new("cut", "BOOLEAN")
    mod.operation = "DIFFERENCE"; mod.object = cutter; mod.solver = "EXACT"
    apply_modifiers(ob)
    bpy.data.objects.remove(cutter)


def apply_modifiers(ob):
    dg = bpy.context.evaluated_depsgraph_get()
    me = bpy.data.meshes.new_from_object(ob.evaluated_get(dg))
    ob.modifiers.clear()
    ob.data = me


def screws(points, side, r=0.0028, mat="steel", part="body"):
    for y, z in points:
        for s in (-1, 1):
            lathe([(0, r), (s * 0.0009, r), (s * 0.0014, r * 0.8)], mat, part, s * side, z, 16, axis="X", y=y)
            box(y - r * .7, y + r * .7, z - .0004, z + .0004, 0.0004, "dark", part, s * (side + .0014), 0)


def rail(y0, y1, z, mat="gunmetal", part="body", width=0.021):
    """Accessory rail with cross slots."""
    box(y0, y1, z, z + 0.004, width * 0.72, mat, part, bevel=0.0005)
    n = int((y1 - y0) / 0.010)
    for i in range(n):
        y = y0 + 0.0025 + i * 0.010
        prof([(y, z + 0.0035), (y + 0.0052, z + 0.0035), (y + 0.0052, z + 0.0085), (y, z + 0.0085)],
             width, mat, part, bevel=0.0008)


def grip(mat="polymer", w=0.031, rake=0.030, top=0.045, bottom=-0.062, depth=0.026, inserts="rubber"):
    """Pistol grip around the origin, raked back at the bottom."""
    d = depth
    prof([(-d, top), (d, top), (d * 0.86, top - .018), (d * .97 - rake * .30, 0.010),
          (d * .78 - rake * .58, -0.016), (d * .92 - rake * .85, -0.040), (d - rake, bottom),
          (-d - rake, bottom), (-d * 1.1 - rake * .8, bottom + .012), (-d * .98 - rake * .45, -0.010),
          (-d * .84 - rake * .15, 0.020), (-d * 1.15, top - .009)],
         w, mat, bevel=0.0065, segments=4)
    for s in (-1, 1):
        prof([(-d * .66, top - .022), (d * .55, top - .022), (d * .50 - rake * .55, -0.018),
              (d * .66 - rake * .9, bottom + .012), (-d * .72 - rake * .85, bottom + .012), (-d * .66 - rake * .42, -0.010)],
             0.0032, inserts, x=s * (w / 2 + .0004), bevel=0.0011)
        for i in range(8):
            z = top - .031 - i * .0085
            yc = -rake * (top - .02 - z) / (top - bottom) * .95
            box(yc - d * .5, yc + d * .42, z, z + .0028, 0.0012, "dark", x=s * (w / 2 + .0022), bevel=0)


def trigger(y=0.045, z=0.040, mat="steel", guard="polymer", reach=0.040):
    PIVOTS["trigger"] = (0, y, z + .010)
    prof([(y - .004, z + .012), (y + .005, z + .012), (y + .004, z), (y + .0075, z - .013), (y + .004, z - .015),
          (y - .001, z - .003)], 0.0075, mat, "trigger", bevel=0.0012)
    a, b = y - .021, y + reach - .012
    outer = [(a, z + .010), (a, z - .018), (a + .009, z - .026), (b - .010, z - .026), (b, z - .016), (b + .002, z + .010)]
    t = .0042
    g = prof(outer, 0.013, guard, bevel=0.0012)
    c = prof([(a + t, z + .02), (a + t, z - .016), (a + .011, z - .026 + t), (b - .012, z - .026 + t),
              (b - t, z - .014), (b - t + .002, z + .02)], 0.05, guard)
    cut(g, c)


def sight(y_rear, y_front, z, part="body", front_base=None):
    """Iron sights. The front post can stand on something lower than the rear sight."""
    for s in (-1, 1):
        box(y_rear - .005, y_rear + .005, z, z + .011, .006, "gunmetal", part, s * .0065, .0008)
        cyl(y_rear - .0055, y_rear - .0045, z + .0075, .0014, "glow", part, s * .0065, 12, .0001)
    box(y_rear - .005, y_rear + .005, z, z + .0035, .019, "gunmetal", part, bevel=.0006)
    base = z if front_base is None else front_base
    if front_base is not None:
        box(y_front - .012, y_front + .010, base - .004, base + .004, .016, "gunmetal", part, bevel=.001)
    prof([(y_front - .008, base), (y_front + .005, base), (y_front + .003, z + .0105), (y_front - .002, z + .0105)],
         .0036, "gunmetal", part, bevel=.0005)
    # The post leans, so work out where its back face is at the height of the dot.
    face = y_front - .008 + .006 * (z + .0078 - base) / (z + .0105 - base)
    cyl(face - .0012, face + .0010, z + .0078, .0014, "glow", part, 0, 12, .0001)
    ANCHORS["sight"] = (0, y_rear, z + .0112)     # the eye looks just over the front post


def reflex(y, z, part="body"):
    """Small open red-dot sight you can see through."""
    box(y - .016, y + .018, z, z + .006, .026, "gunmetal", part, bevel=.0012)
    hood = box(y + .004, y + .013, z + .004, z + .032, .030, "gunmetal", part, bevel=.0022, segments=3)
    cut(hood, box(y - .02, y + .04, z + .0075, z + .0285, .023, "dark", bevel=0))
    ANCHORS["sight"] = ANCHORS["optic"] = (0, y, z + .018)


# ---------------------------------------------------------------- the five weapons
def service_pistol():
    """Chunky compact: pewter slab slide with a dark top and nose, brown grip that reaches up over the frame, black base."""
    def P(*pts):   # measured on the picture this was made after, 0.23 mm to a unit
        return [(y * .00023, z * .00023 + .003) for y, z in pts]

    # frame
    prof(P((-118, 242), (588, 242), (588, 140), (120, 140), (100, 180), (-118, 200)), .0255, "gunmetal", bevel=.0012)
    prof(P((446, 250), (582, 250), (592, 238), (592, 150), (580, 136), (446, 136), (430, 152), (430, 215)), .0292, "gunmetal", bevel=.0022, segments=3)
    prof(P((120, 145), (594, 145), (594, 122), (582, 112), (120, 112)), .0225, "polymer", bevel=.0012)
    prof(P((120, 116), (424, 116), (408, 96), (120, 96)), .0190, "polymer", bevel=.0010)
    for i in range(3):
        box(*[v * .00023 for v in (462 + i * 38, 478 + i * 38)], .0278, .0305, .0235, "dark", bevel=0)
    for s in (-1, 1):
        prof(P((296, 234), (424, 234), (424, 212), (438, 152), (296, 152)), .0018, "pewter", x=s * .0135, bevel=.0005)

    # grip: a brown core, and plates on it with the seams left open between them
    prof(P((-128, 236), (285, 236), (285, 156), (150, 150), (140, 85), (118, -40), (82, -150), (66, -250), (-196, -250),
           (-178, -120), (-118, 0), (-98, 70), (-100, 130), (-128, 176), (-168, 206), (-166, 222)),
         .0270, "walnut", bevel=.0055, segments=4)
    outline = ((-112, 230), (0, 230), (93, 134), (246, 230), (279, 230), (279, 162), (146, 156), (126, 75), (104, -45), (66, -160),
               (56, -236), (46, -236), (36, -180), (-4, 20), (-88, -118), (-104, -128), (-158, -116), (-100, 5), (-82, 70), (-84, 134), (-110, 182))
    for s in (-1, 1):
        prof(P((-84, 226), (272, 226), (272, 166), (136, 160), (112, 70), (88, -50), (46, -232), (-70, -232), (-96, -130), (-140, -116), (-84, 5), (-68, 70), (-72, 140)),
             .0006, "dark", x=s * .0135, bevel=0)
        side = s * .0143
        prof(P(*outline), .0022, "walnut", x=side, bevel=.0007)
        prof(P((18, 230), (228, 230), (93, 146)), .0022, "walnut", x=side, bevel=.0007)
        prof(P((-4, 4), (28, -180), (38, -236), (-72, -236), (-96, -130), (-82, -122)), .0022, "walnut", x=side, bevel=.0007)
    prof(P((-190, -108), (-108, -128), (-82, -236), (40, -242), (76, -234), (84, -256), (62, -302), (-196, -302), (-224, -250)),
         .0335, "polymer", bevel=.0026, segments=3)
    for s in (-1, 1):
        prof(P((-176, -140), (-122, -150), (-100, -248), (-190, -240)), .0012, "gunmetal", x=s * .0168, bevel=.0004)
    screws(P((237, 184), (34, 74)), .0153, r=.0037, mat="gunmetal")
    screws(P((16, -276), (-122, -226)), .0170, r=.0019, mat="gunmetal")

    # slide
    z = .0715
    PIVOTS["slide"] = (0, 0, z)
    slab = prof(P((-133, 243), (458, 243), (488, 258), (602, 258), (612, 268), (612, 326), (602, 338), (-122, 338), (-133, 326)),
                .0300, "pewter", "slide", bevel=.0014, segments=2)
    for i in range(6):                                                               # deep grooves to pull it back by
        y = -62 + i * 33
        for s in (-1, 1):
            cut(slab, prof(P((y, 250), (y + 15, 250), (y + 15, 345), (y, 345)), .0026, "dark", x=s * .0150, bevel=0))
            prof(P((y - 1, 250), (y + 16, 250), (y + 16, 337), (y - 1, 337)), .0004, "dark", "slide", s * .01385, 0)
    cap = prof(P((-126, 334), (596, 334), (590, 372), (330, 376), (316, 366), (-112, 366), (-126, 352)), .0235, "gunmetal", "slide", bevel=.0030, segments=3)
    cut(cap, box(.033, .068, .0790, .10, .020, "dark", x=.009, bevel=0))               # ejection port
    box(.033, .068, .0785, .0796, .0135, "steel", "slide", x=.0045, bevel=.0003)
    prof(P((-136, 250), (-130, 250), (-130, 330), (-136, 326)), .022, "gunmetal", "slide", bevel=.0006)   # back plate
    for s in (-1, 1):
        for y, zz in ((522, 322), (452, 322)):
            lathe([(0, .0011), (s * .0004, .0011)], "dark", "slide", s * .0149, zz * .00023 + .003, 12, axis="X", y=y * .00023)
    prof(P((462, 368), (524, 390), (576, 390), (594, 368)), .0150, "gunmetal", "slide", bevel=.0014)    # front sight stands on a ramp
    sight(-.018, .1260, .0835, "slide")
    barrel(.100, .1445, z, .0078, .0056, "gunmetal", depth=.04)
    cyl(.020, .1400, z, .0076, "steel")
    cyl(.060, .1362, .0578, .0030, "steel")

    # trigger, thin square guard with a hooked corner
    PIVOTS["trigger"] = (0, .053, .034)
    prof([(.048, .037), (.058, .037), (.0565, .024), (.0585, .012), (.0555, .0085), (.0515, .010), (.0515, .023)], .0070, "gunmetal", "trigger", bevel=.0011)
    guard = prof([(.026, .030), (.0285, .004), (.034, -.0022), (.0745, -.0022), (.0790, .0025), (.0765, .030)], .0105, "gunmetal", bevel=.0009)
    cut(guard, prof([(.0285, .034), (.0320, .0065), (.0355, .0010), (.0730, .0010), (.0755, .0040), (.0733, .034)], .05, "dark", bevel=0))
    for i in range(3):
        box(.0655 + i * .0042, .0675 + i * .0042, -.0042, -.0012, .0090, "gunmetal", bevel=.0004)

    # A hammer that hardly shows, level with the back of the slide.
    PIVOTS["hammer"] = (0, -.028, .056)
    prof([(-.0330, .0570), (-.0285, .0570), (-.0285, .0660), (-.0345, .0690), (-.0360, .0655)], .0065, "gunmetal", "hammer", bevel=.0009)

    PIVOTS["mag"] = (0, -.017, -.066)
    prof(P((-196, -298), (62, -298), (54, -322), (-184, -322)), .0320, "gunmetal", "mag", bevel=.0016)
    prof([(-.014, .040), (.013, .040), (.0035, -.0665), (-.0335, -.0665)], .019, "steel", "mag", bevel=.001)
    prof(P((60, 244), (150, 244), (142, 254), (70, 256)), .0030, "gunmetal", x=-.0150, bevel=.0007)        # slide catch
    ANCHORS.update(rack=(0, -.008, .078), muzzle=(0, .1465, z), foregrip=(0, .010, -.045), mag=(0, -.017, -.076), eject=(.014, .050, .088))


def pistol():
    """Heavy long-slide service pistol, slab sides, ported barrel, red trim."""
    if VARIANT == "black":
        return black_pistol()
    if VARIANT == "standard":
        return service_pistol()
    d = {"compact": -.040, "hunter": .035}.get(VARIANT, 0)                           # length of the front end
    grip("wood", inserts="wood", w=.029)
    z = .076
    prof([(-.040, .044), (-.034, .058), (.168 + d, .058), (.172 + d, .052), (.166 + d, .042), (.082, .040), (.030, .040)],
         .026, "gunmetal", bevel=.0022)                                             # frame
    prof([(-.052, .058), (-.030, .060), (-.030, .050), (-.047, .046), (-.060, .050)], .020, "gunmetal", bevel=.003)
    slide = prof([(-.043, .059), (.170 + d, .059), (.175 + d, .066), (.175 + d, .086), (.168 + d, .094), (-.036, .094), (-.043, .087)],
                 .030, "steel", "slide", bevel=.0028, segments=3)
    PIVOTS["slide"] = (0, 0, z)
    cut(slide, box(.045, .092, .078, .11, .020, "dark", x=.008, bevel=0))             # ejection port
    for i in range({"compact": 0, "hunter": 5}.get(VARIANT, 3)):
        cut(slide, box(.112 + i * .017, .120 + i * .017, .082, .11, .012, "dark", bevel=0))
    for i in range(7):                                                               # serrations
        for s in (-1, 1):
            prof([(-.035 + i * .006, .063), (-.032 + i * .006, .063), (-.029 + i * .006, .088), (-.032 + i * .006, .088)],
                 .0014, "dark", "slide", s * .0148, 0)
    for s in (-1, 1):
        box(.050, .165 + d, .0655, .0695, .001, "red", "slide", s * .0151, .0002)
    cyl(.030, .172 + d, z, .0085, "gunmetal")
    tip = .186 + d
    if VARIANT == "hunter":                                                          # compensator, rail and red dot
        tip += .034
        comp = box(.1765 + d, .216 + d, .0585, .0935, .029, "gunmetal", bevel=.003, segments=3)
        for i in range(2):
            cut(comp, box(.186 + d + i * .013, .193 + d + i * .013, .080, .11, .018, "dark", bevel=0))
        prof([(.090, .043), (.190, .043), (.187, .034), (.093, .034)], .020, "gunmetal", bevel=.001)
        for i in range(6):
            box(.100 + i * .014, .105 + i * .014, .0335, .037, .0205, "dark", bevel=0)
    barrel(.150 + d, tip, z, .0088, .0056, "gunmetal")
    cyl(.090, .1715 + d, .0635, .0035, "steel")
    sight(-.030, .160 + d, .0935, "slide")
    if VARIANT == "hunter":
        reflex(.002, .0935, "slide")
    trigger()
    PIVOTS["hammer"] = (0, -.044, .062)
    prof([(-.047, .058), (-.040, .060), (-.044, .078), (-.055, .086), (-.060, .082), (-.052, .072)], .008, "steel",
         "hammer", bevel=.0012)
    PIVOTS["mag"] = (0, -.028, -.060)
    prof([(-.050, -.060), (-.008, -.060), (-.004, -.069), (-.052, -.071)], .030, "gunmetal", "mag", bevel=.002)
    prof([(-.016, .038), (.010, .038), (-.017, -.061), (-.047, -.061)], .019, "steel", "mag", bevel=.001)
    prof([(-.018, .052), (.006, .052), (.006, .056), (-.018, .057)], .0035, "steel", x=-.0145, bevel=.0008)
    prof([(.028, .050), (.060, .050), (.058, .056), (.030, .057)], .0035, "steel", x=-.0145, bevel=.0008)
    screws([(-.012, .030), (-.026, -.046)], .0162, mat="brass")
    ANCHORS.update(rack=(0, -.030, .080), muzzle=(0, tip + .002, z), foregrip=(0, .010, -.045), mag=(0, -.028, -.075), eject=(.016, .066, .088))


def rifle():
    """Compact bullnose assault rifle: olive furniture, vented handguard, curved magazine."""
    if VARIANT == "black":
        return black_rifle()
    d = {"cqb": -.090, "marksman": .110}.get(VARIANT, 0)                             # length of the front end
    f = {"cqb": -.045, "marksman": .060}.get(VARIANT, 0)                             # foregrip position
    grip("polymer")
    z = .088
    recv = prof([(-.105, .050), (.020, .044), (.128, .044), (.135, .052), (.135, .104), (.120, .110), (-.092, .110),
                 (-.108, .100)], .038, "gunmetal", bevel=.003, segments=3)
    cut(recv, box(.022, .082, .080, .098, .010, "dark", x=.019, bevel=0))
    box(.024, .080, .081, .097, .006, "steel", "bolt", x=.0130, bevel=.001)
    lathe([(0, .004), (.017, .0045), (.019, .003)], "steel", "bolt", .016, .089, 18, axis="X", y=.074)
    PIVOTS["bolt"] = (0, .05, .089)
    prof([(.058, .046), (.122, .046), (.122, .020), (.114, .016), (.066, .016), (.058, .022)], .032, "gunmetal", bevel=.002)
    hg = prof([(.135, .058), (.350 + d, .062), (.356 + d, .070), (.356 + d, .100), (.348 + d, .108), (.135, .108)], .043, "olive",
              bevel=.007, segments=4)
    for i in range({"cqb": 2, "marksman": 8}.get(VARIANT, 5)):
        y = .158 + i * .037
        cut(hg, prof([(y, .076), (y + .021, .076), (y + .027, .094), (y + .006, .094)], .10, "dark", bevel=0))
    cyl(.130, .352 + d, z, .0125, "gunmetal")
    barrel(.350 + d, .440 + d, z, .0088, .0045, "gunmetal")
    lathe([(.432 + d, .0095), (.436 + d, .0125), (.482 + d, .0125), (.486 + d, .0112)], "steel", z=z)
    barrel(.480 + d, .4885 + d, z, .0112, .0055, "steel", depth=.004)
    for i in range(3):
        for s in (-1, 1):
            box(.442 + d + i * .013, .449 + d + i * .013, z - .0035, z + .0035, .002, "dark", x=s * .0121, bevel=0)
    prof([(.362 + d, .094), (.382 + d, .094), (.378 + d, .124), (.366 + d, .124)], .012, "gunmetal", bevel=.0015)
    rail(-.088, .345 + d, .108)
    # optic
    if VARIANT == "marksman":                                                        # long scope, hollow so you can see through
        for y in (.010, .092):
            box(y, y + .016, .1165, .137, .022, "gunmetal", bevel=.0015)
            cut(cyl(y, y + .016, .152, .0205, "gunmetal"), cyl(y - .01, y + .03, .152, .0160, "dark", chamfer=0))
        scope = lathe([(-.062, .0205), (-.058, .0225), (-.018, .0225), (-.004, .0175), (.118, .0175), (.138, .0265),
                       (.190, .0265), (.194, .0245)], "gunmetal", z=.152)
        for y0, y1, r in ((-.08, .21, .0145), (.140, .21, .0225), (-.08, -.020, .0185)):
            cut(scope, cyl(y0, y1, .152, r, "dark", chamfer=0))
        lathe([(.014, .0085), (.030, .0085), (.032, .0070)], "gunmetal", y=.056, z=.152, n=24, axis="Z")
        lathe([(.014, .0085), (.030, .0085), (.032, .0070)], "gunmetal", y=.056, z=.152, n=24, axis="X")
    elif VARIANT == "cqb":
        reflex(.010, .1165)
    else:
        box(.000, .062, .1165, .124, .026, "gunmetal", bevel=.0015)
        ring = lathe([(-.006, .0205), (-.003, .0225), (.068, .0225), (.071, .0205)], "gunmetal", z=.145)
        cut(ring, cyl(-.02, .09, .145, .0185, "dark"))
        lathe([(0, .006), (.010, .0065), (.012, .005)], "gunmetal", x=.021, z=.147, n=20, axis="X", y=.030)
    if VARIANT != "cqb":
        ANCHORS["sight"] = ANCHORS["optic"] = (0, .000, .152 if VARIANT == "marksman" else .145)
    trigger()
    # stock
    if VARIANT == "cqb":                                                             # no stock: just an end cap and sling loop
        box(-.120, -.102, .056, .106, .034, "gunmetal", bevel=.004, segments=3)
        lathe([(-.003, .011), (.003, .011)], "steel", y=-.124, z=.082, n=28, axis="X")
    else:
        cyl(-.215, -.100, .088, .0145, "gunmetal")
        prof([(-.300, .105), (-.170, .105), (-.160, .096), (-.165, .072), (-.215, .058), (-.268, .010), (-.300, .002)],
             .034, "olive", bevel=.006, segments=4)
        prof([(-.312, .108), (-.299, .108), (-.299, -.002), (-.312, .002)], .036, "rubber", bevel=.004)
        if VARIANT == "marksman":                                                    # cheek rest
            prof([(-.285, .103), (-.180, .103), (-.186, .118), (-.278, .118)], .028, "polymer", bevel=.005, segments=4)
    # curved magazine
    PIVOTS["mag"] = (0, .090, .020)
    length = .105 if VARIANT == "marksman" else .165
    if VARIANT == "cqb":                                                             # drum magazine
        box(.063, .117, -.030, .034, .024, "polymer", "mag", bevel=.0025)
        # The rounds lie along the barrel, so the flat faces of the drum point forwards and back.
        lathe([(-.026, .046), (-.022, .050), (.022, .050), (.026, .046)], "polymer", "mag", y=.090, z=-.062, n=64)
        lathe([(-.028, .034), (.028, .034)], "gunmetal", "mag", y=.090, z=-.062, n=48)
        lathe([(-.0305, .010), (.0305, .010)], "steel", "mag", y=.090, z=-.062, n=24)
        for k in range(8):
            ang = math.radians(45 * k)
            lathe([(-.0290, .0035), (.0290, .0035)], "dark", "mag", x=.024 * math.cos(ang), y=.090, z=-.062 + .024 * math.sin(ang), n=14)
    else:
        front, rear = [], []
        for i in range(9):
            t = i / 8
            ang = math.radians(4 + 24 * t)
            yy = .090 + .075 * t * t * .55 * length / .165 + .012 * t
            zz = .032 - length * t
            front.append((yy + .029 * math.cos(ang), zz + .029 * math.sin(ang)))
            rear.append((yy - .029 * math.cos(ang), zz - .029 * math.sin(ang)))
        prof(front + rear[::-1], .024, "polymer", "mag", bevel=.0025)
        for i in range(2, 8):
            a, b = front[i], rear[i]
            lerp = lambda k: (a[0] + (b[0] - a[0]) * k, a[1] + (b[1] - a[1]) * k)
            p, q = lerp(.12), lerp(.88)
            prof([(p[0], p[1] - .0016), (p[0], p[1] + .0016), (q[0], q[1] + .0016), (q[0], q[1] - .0016)], .0262, "gunmetal",
                 "mag", bevel=.0005)
    # angled foregrip
    prof([(.215 + f, .060), (.285 + f, .061), (.268 + f, .030), (.246 + f, -.014), (.228 + f, -.016), (.224 + f, .020)], .027, "polymer",
         bevel=.006, segments=4)
    screws([(-.078, .072), (-.020, .064), (.112, .064)], .0190)
    for s in (-1, 1):
        box(-.070, -.018, .092, .0945, .0008, "red", x=s * .0192, bevel=.0002)
    ANCHORS.update(rack=(.030, .074, .089), muzzle=(0, .490 + d, z), foregrip=(0, .250 + f, .035), mag=(0, .140, -.085) if not d else (0, .100, -.060), eject=(.022, .052, .089))


def crossbow():
    """Skeletal hunting crossbow: walnut stock, steel limbs, cocked string."""
    grip("wood", inserts="wood", w=.030)
    z = .098
    fore = [(-.060, .098), (.330, .092), (.336, .080), (.318, .066), (.130, .058), (.100, .042), (-.050, .042)]
    if VARIANT == "scout":                                                           # one-handed, no stock
        prof([(-.094, .094)] + fore + [(-.084, .054), (-.100, .066)], .034, "wood", bevel=.006, segments=4)
        prof([(-.106, .092), (-.092, .096), (-.088, .056), (-.102, .064)], .030, "brass", bevel=.003)
    else:
        stock = prof([(-.250, .096)] + fore + [(-.085, .056), (-.160, .046), (-.235, .000), (-.262, .000), (-.266, .090)],
                     .034, "wood", bevel=.006, segments=4)
        if VARIANT == "tactical":                                                    # skeleton stock
            cut(stock, prof([(-.244, .078), (-.118, .080), (-.128, .066), (-.170, .062), (-.232, .022), (-.248, .022)], .1, "wood"))
        prof([(-.277, .098), (-.262, .098), (-.260, -.006), (-.275, -.004)], .036, "rubber", bevel=.004)
    for s in (-1, 1):                                                                # bolt track
        box(-.040, .350, .090, .0965, .010, "steel", x=s * .0085, bevel=.0012)
    box(-.082, -.030, .090, .122, .034, "gunmetal", bevel=.004)                      # latch housing
    rail(-.080, -.034, .121)
    if VARIANT == "tactical":
        reflex(-.058, .129)
    else:
        sight(-.066, .348, .129, front_base=.109)
    prof([(.318, .062), (.356, .066), (.362, .080), (.362, .104), (.350, .110), (.318, .106)], .060, "gunmetal", bevel=.005,
         segments=3)
    # swept steel limbs, built as a chain of tapering blocks
    def limb_point(t):
        span = .140 if VARIANT == "scout" else .215
        sweep = .095 if VARIANT == "scout" else .140
        curl = .055 * max(0, (t - .62) / .38) ** 2 if VARIANT == "tactical" else 0   # recurved tips
        return .024 + span * math.sin(t * 1.25) / math.sin(1.25), .346 - sweep * t ** 1.9 + curl
    n = 14
    for s in (-1, 1):
        bm = bmesh.new()
        rings = []
        for i in range(n + 1):
            t = i / n
            x, y = limb_point(t)
            x2, y2 = limb_point(min(1, t + .02)); x1, y1 = limb_point(max(0, t - .02))
            d = Vector((x2 - x1, y2 - y1, 0)).normalized()
            nrm = Vector((-d.y, d.x, 0))
            th, h = .0052 - .0022 * t, .0155 - .0075 * t
            rings.append([bm.verts.new((s * (x + nrm.x * a * th), y + nrm.y * a * th, .086 + b * h))
                          for a, b in ((-1, -1), (1, -1), (1, 1), (-1, 1))])
        for a, b in zip(rings, rings[1:]):
            for k in range(4):
                bm.faces.new((a[k], a[(k + 1) % 4], b[(k + 1) % 4], b[k]))
        bm.faces.new(rings[0]); bm.faces.new(rings[-1])
        finish(bm, "limb", "limb", "body", .0012)
        tx, ty = limb_point(1)
        lathe([(-.013, .0085), (-.011, .010), (.011, .010), (.013, .0085)], "brass", x=s * (tx - .003), y=ty, z=.086, n=28, axis="Z")
        lathe([(-.018, .0032), (.018, .0032)], "steel", x=s * (tx - .003), y=ty, z=.086, n=14, axis="Z")
    # string: a thin rod from each tip back to the latch
    tx, ty = limb_point(1)
    PIVOTS["string"] = (0, ty, z)
    for s in (-1, 1):
        a, b = Vector((s * (tx - .003), ty, .090)), Vector((s * .004, -.026, z + .003))
        ob = lathe([(0, .0014), ((b - a).length, .0014)], "rubber", "string", n=10)
        ob.data.transform(Matrix.Translation(a) @ Vector((0, 1, 0)).rotation_difference(b - a).to_matrix().to_4x4())
    # loaded bolt
    PIVOTS["round"] = (0, .10, z + .003)
    cyl(-.026, .330, z + .003, .0036, "palewood", "round", n=16)
    lathe([(.326, .0045), (.340, .0062), (.348, .0050), (.378, .0002)], "steel", "round", z=z + .003, n=4)
    for k in range(3):
        ang = math.pi / 2 + k * 2 * math.pi / 3
        ob = prof([(-.018, .003), (.030, .003), (.012, .0135), (-.018, .0135)], .0010, "red", "round", bevel=0)
        ob.data.transform(Matrix.Translation((0, 0, z + .003)) @ Matrix.Rotation(ang - math.pi / 2, 4, "Y"))
    # stirrup
    for s in (-1, 1):
        cyl(.358, .412, .084, .0042, "gunmetal", x=s * .026, n=16)
    lathe([(-.030, .0042), (.030, .0042)], "gunmetal", x=0, y=.412, z=.084, n=16, axis="X")
    trigger(guard="gunmetal")
    screws([(-.040, .070), (.070, .072), (.200, .078)], .0170, .0034, "brass")
    # quiver of spare bolts under the fore-end
    for k in (-1, 0, 1) if VARIANT != "scout" else ():
        cyl(.120, .300, .054, .0033, "palewood", x=k * .0095, n=12)
        lathe([(.300, .0045), (.326, .0003)], "steel", x=k * .0095, z=.054, n=4)
    for y in (.150, .270) if VARIANT != "scout" else ():
        box(y, y + .010, .047, .064, .036, "rubber", bevel=.002)
    ANCHORS.update(muzzle=(0, .385, z + .003), foregrip=(0, .215, .050), mag=(0, -.026, .105), eject=(0, 0, .1))


def launcher():
    """Six-shot drum grenade launcher with a stubby rifled tube and hazard markings."""
    if VARIANT == "black":
        return black_launcher()
    d = {"sawnoff": -.075, "heavy": .070}.get(VARIANT, 0)                            # tube length
    hold = "wood" if VARIANT == "heavy" else "polymer"
    grip(hold, inserts="wood" if VARIANT == "heavy" else "rubber")
    z = .092
    prof([(-.070, .046), (.050, .042), (.058, .050), (.058, .066), (.040, .072), (.040, .140), (.022, .152), (-.050, .148),
          (-.076, .120)], .040, "olive", bevel=.005, segments=3)
    prof([(.040, .150), (.215, .150), (.226, .142), (.226, .134), (.040, .134)], .026, "olive", bevel=.003)
    prof([(.050, .050), (.215, .044), (.226, .050), (.226, .058), (.050, .058)], .026, "olive", bevel=.003)
    box(.206, .228, .046, .148, .040, "olive", bevel=.006, segments=3)
    zc = .096
    PIVOTS["drum"] = (0, .128, zc)
    drum = lathe([(.058, .0520), (.062, .0560), (.196, .0560), (.200, .0520)], "gunmetal", "drum", z=zc, n=72)
    for k in range(6):
        a = math.radians(60 * k + 90)
        cx, cz = .0345 * math.cos(a), zc + .0345 * math.sin(a)
        cut(drum, cyl(.15, .25, cz, .0158, "dark", x=cx, n=32))
        a2 = a + math.radians(30)
        cut(drum, cyl(.075, .183, zc + .0605 * math.sin(a2), .0100, "dark", x=.0605 * math.cos(a2), n=24))
        cyl(.150, .186, cz, .0152, "brass", "drum", cx, 28)
        lathe([(.184, .0142), (.190, .0130), (.196, .0070), (.197, .001)], "red", "drum", cx, cz, 28)
        cyl(.0555, .059, cz, .0145, "brass", "drum", cx, 28)
        cyl(.0545, .056, cz, .0040, "steel", "drum", cx, 16)
    cyl(.048, .212, zc, .0060, "steel")
    bz = zc + .0345
    lathe([(.222, .0235), (.226, .0255), (.244, .0255), (.248, .0215)], "gunmetal", z=bz)
    barrel(.240, .392 + d, bz, .0212, .0170, "gunmetal", depth=.12 + min(d, 0))
    lathe([(.372 + d, .0215), (.375 + d, .0245), (.391 + d, .0245), (.394 + d, .0225)], "red", z=bz)
    barrel(.388 + d, .3960 + d, bz, .0225, .0172, "gunmetal", depth=.004)
    for i in range({"sawnoff": 1, "heavy": 8}.get(VARIANT, 5)):
        lathe([(.258 + i * .020, .0212), (.260 + i * .020, .0228), (.267 + i * .020, .0228), (.269 + i * .020, .0212)],
              "gunmetal", z=bz)
    # foregrip
    box(.238, .300, bz - .034, bz - .020, .024, hold, bevel=.003)
    prof([(.252, bz - .032), (.290, bz - .032), (.286, .040), (.290, .000), (.284, -.008), (.254, -.008), (.250, .002),
          (.255, .040)], .030, hold, bevel=.007, segments=4)
    for i in range(6):
        box(.253, .287, .008 + i * .011, .011 + i * .011, .0316, "rubber", bevel=.001)
    # folding stock
    if VARIANT == "sawnoff":                                                         # no stock
        box(-.088, -.070, .066, .128, .034, "gunmetal", bevel=.004, segments=3)
    elif VARIANT == "heavy":                                                         # solid wooden stock
        prof([(-.290, .138), (-.170, .130), (-.066, .138), (-.066, .062), (-.140, .064), (-.200, .046), (-.255, .012), (-.290, .006)],
             .036, "wood", bevel=.009, segments=4)
        prof([(-.304, .142), (-.288, .141), (-.288, .002), (-.304, .004)], .038, "rubber", bevel=.004)
    else:
        for zz in (.128, .070):
            cyl(-.245, -.066, zz, .0065, "steel", n=20)
        prof([(-.262, .142), (-.242, .142), (-.238, .060), (-.244, .020), (-.262, .018)], .034, "rubber", bevel=.006, segments=4)
        box(-.170, -.140, .062, .136, .016, "gunmetal", bevel=.003)
    trigger()
    rail(-.040, .190, .150)
    sight(-.020, .170, .1580)
    screws([(-.050, .070), (-.045, .125), (.015, .130), (.020, .060)], .0200, .0034)
    screws([(.217, .060), (.217, .138)], .0200, .0028)
    for i in range(4):                                                               # hazard chevrons
        for s in (-1, 1):
            y = -.052 + i * .014
            prof([(y, .088), (y + .007, .088), (y + .015, .106), (y + .008, .106)], .0008, "red", x=s * .0201, bevel=0)
    ANCHORS.update(muzzle=(0, .398 + d, bz), foregrip=(0, .270, .040), mag=(0, .128, .060), eject=(.05, .1, zc))


def stakegun():
    """Pneumatic stake driver: walnut body, twin brass air tanks, pressure gauge, exposed stake."""
    if VARIANT == "black":
        return black_stakegun()
    grip("wood", inserts="wood", w=.031)
    z = .094
    prof([(-.090, .046), (.090, .042), (.104, .056), (.112, .074), (.112, .108), (.096, .118), (-.078, .118), (-.098, .100)],
         .046, "wood", bevel=.008, segments=4)
    box(-.060, .080, .1165, .1225, .030, "brass", bevel=.0018)
    for s in (-1, 1):
        prof([(-.066, .066), (.074, .064), (.086, .078), (.086, .100), (.070, .106), (-.060, .106), (-.074, .092)], .003,
             "gunmetal", x=s * .0235, bevel=.0010)
    screws([(-.056, .078), (-.050, .098), (.070, .074), (.066, .098)], .0250, .0032, "brass")
    # launch tube with a slot along the top showing the stake
    tube = cyl(.100, .372, z, .0200, "steel", n=48)
    cut(tube, cyl(.09, .40, z, .0165, "dark", n=40))
    cut(tube, box(.150, .335, z + .004, z + .04, .016, "dark", bevel=0))
    for y in (.108, .238, .352):
        lathe([(y, .0202), (y + .002, .0238), (y + .016, .0238), (y + .018, .0202)], "brass", z=z, n=48)
    for k in range(4):                                                               # muzzle prongs
        a = math.radians(45 + 90 * k)
        ob = prof([(.362, .0185), (.402, .0170), (.412, .0205), (.404, .0245), (.362, .0245)], .008, "gunmetal", bevel=.001)
        ob.data.transform(Matrix.Translation((0, 0, z)) @ Matrix.Rotation(a, 4, "Y"))
    # stake
    PIVOTS["round"] = (0, .24, z)
    lathe([(.110, .0115), (.114, .0130), (.360, .0122), (.366, .0110)], "palewood", "round", z=z, n=10)
    lathe([(.352, .0126), (.360, .0134), (.372, .0126), (.440, .0004)], "steel", "round", z=z, n=8)
    cyl(.126, .134, z, .0137, "gunmetal", "round", n=16)
    # air tanks
    if VARIANT == "industrial":                                                      # one big tank
        lathe([(.114, .010), (.120, .0180), (.130, .0230), (.280, .0230), (.294, .0175), (.300, .009)], "brass", z=.048, n=44)
        cyl(.298, .318, .048, .0070, "steel", n=20)
        for y in (.146, .254):
            cyl(y, y + .010, .048, .0242, "gunmetal", n=44)
        prof([(.166, .030), (.250, .030), (.246, .002), (.236, -.004), (.180, -.004), (.170, .002)], .040, "rubber", bevel=.007, segments=4)
    else:
        for s in (-1, 1):
            lathe([(.118, .006), (.122, .0125), (.130, .0165), (.262, .0165), (.272, .0125), (.277, .006)], "brass", x=s * .0185,
                  z=.052, n=36)
            cyl(.100, .122, .052, .0055, "steel", x=s * .0185, n=18)
            for y in (.150, .232):
                cyl(y, y + .010, .052, .0175, "gunmetal", x=s * .0185, n=36)
        prof([(.170, .036), (.250, .036), (.244, .016), (.176, .016)], .052, "wood", bevel=.007, segments=4)
    box(.152, .160, .046, .080, .030, "gunmetal", bevel=.002)
    box(.234, .242, .046, .080, .030, "gunmetal", bevel=.002)
    # gauge on the left side of the receiver
    PIVOTS["gauge"] = (-.034, .030, .086)
    lathe([(0, .0150), (-.008, .0150), (-.010, .0135)], "brass", x=-.0245, y=.030, z=.086, n=36, axis="X")
    lathe([(0, .0122), (-.0006, .0122)], "palewood", x=-.0346, y=.030, z=.086, n=32, axis="X")
    prof([(.0292, .0835), (.0308, .0835), (.0303, .0965)], .0006, "red", "gauge", x=-.0356, bevel=0)
    # stock
    if VARIANT == "silver":                                                          # no stock
        prof([(-.112, .102), (-.092, .108), (-.088, .056), (-.106, .064)], .040, "brass", bevel=.004, segments=3)
    elif VARIANT == "industrial":                                                    # tube stock
        for zz in (.098, .066):
            cyl(-.262, -.085, zz, .0070, "steel", n=20)
        prof([(-.280, .116), (-.258, .116), (-.254, .050), (-.260, .006), (-.280, .004)], .036, "rubber", bevel=.006, segments=4)
        box(-.182, -.150, .058, .106, .018, "gunmetal", bevel=.003)
    else:
        prof([(-.300, .108), (-.180, .100), (-.085, .108), (-.082, .064), (-.150, .058), (-.200, .044), (-.262, .000), (-.300, -.006)],
             .036, "wood", bevel=.009, segments=4)
        prof([(-.312, .112), (-.298, .111), (-.298, -.010), (-.312, -.008)], .038, "brass", bevel=.003)
    trigger(mat="brass", guard="gunmetal")
    sight(-.050, .075, .1222)
    ANCHORS.update(muzzle=(0, .415, z), foregrip=(0, .210, .012 if VARIANT == "industrial" else .024), mag=(0, .220, .110), eject=(0, .2, .11))


# The black ones were measured on the pictures they were made after: a scale, and where the middle of the grip is.
def measured(scale, x0, z0, way):
    def P(*pts):
        return [((x - x0) * scale * way, (z0 - z) * scale) for x, z in pts]
    return P, lambda x: (x - x0) * scale * way, lambda z: (z0 - z) * scale


def black_pistol():
    """Full-size black service pistol: plain square slide, plastic frame with finger grooves and a stippled grip."""
    P, Y, Z = measured(.00016, 1041, 540, -1)
    z = Z(112)
    # frame, stepped in where a lamp would slide on
    prof(P((408, 186), (1255, 186), (1255, 250), (850, 306), (800, 306), (480, 290), (408, 286)), .0250, "polymer", bevel=.0016)
    prof(P((48, 186), (420, 186), (420, 234), (48, 234)), .0215, "polymer", bevel=.0006)
    prof(P((46, 240), (380, 240), (380, 285), (205, 283), (66, 278), (46, 262)), .0245, "polymer", bevel=.0012)
    box(Y(400), Y(60), Z(244), Z(230), .0205, "dark", bevel=0)
    box(Y(203), Y(187), Z(288), Z(262), .0250, "dark", bevel=0)
    for s in (-1, 1):
        prof(P((556, 197), (632, 197), (655, 276), (577, 276)), .0012, "polymer", x=s * .0127, bevel=.0004)
        prof(P((592, 208), (604, 208), (618, 262), (606, 262)), .0006, "dark", x=s * .0133, bevel=0)
        for x, zz, rr in ((728, 210, .0017), (716, 257, .0022)):
            lathe([(0, rr + .0004), (s * .0003, rr + .0004)], "dark", x=s * .0125, y=Y(x), z=Z(zz), n=20, axis="X")
            lathe([(0, rr), (s * .0006, rr)], "gunmetal", x=s * .0125, y=Y(x), z=Z(zz), n=20, axis="X")
    prof(P((870, 189), (935, 189), (940, 200), (935, 231), (872, 231)), .0026, "gunmetal", x=-.0137, bevel=.0007)   # slide catch
    for i in range(4):
        box(Y(930), Y(876), Z(200 + i * 8), Z(197 + i * 8), .0006, "dark", x=-.0151, bevel=0)
    box(Y(958), Y(846), Z(244), Z(238), .0006, "dark", x=-.0127, bevel=0)

    # grip
    prof(P((820, 212), (1245, 212), (1182, 325), (1215, 460), (1330, 700), (1378, 815), (1335, 882), (1035, 882), (985, 780), (900, 560), (815, 420)),
         .0295, "polymer", bevel=.0058, segments=4)
    prof(P((1090, 188), (1266, 188), (1284, 222), (1262, 250), (1205, 280), (1172, 335), (1090, 335)), .0215, "polymer", bevel=.0030, segments=3)
    for a in (((965, 555), (905, 558), (882, 592), (906, 608), (985, 628)), ((1012, 668), (950, 671), (926, 705), (950, 720), (1032, 742)),
              ((900, 470), (838, 452), (850, 476), (880, 510), (925, 530))):
        prof(P(*a), .0205, "polymer", bevel=.0016, segments=3)
    for a, b, n in (((872, 512), (900, 556), 4), ((921, 624), (948, 668), 4), ((970, 742), (992, 790), 4)):        # ribs at the front and back
        for i in range(n):
            x, zz = a[0] + (b[0] - a[0]) * i / (n - 1), a[1] + (b[1] - a[1]) * i / (n - 1)
            prof(P((x, zz - 4), (x + 50, zz - 10), (x + 50, zz - 2), (x, zz + 4)), .0150, "polymer", bevel=.0003)
    for i in range(17):
        zz = 508 + i * 17
        x = 1236 + (zz - 508) * .47
        prof(P((x + 8, zz - 4), (x + 8, zz + 4), (x - 50, zz + 12), (x - 50, zz + 4)), .0150, "polymer", bevel=.0003)
    for s in (-1, 1):
        prof(P((925, 424), (1112, 408), (1136, 480), (1282, 745), (1288, 790), (1072, 792), (1046, 740), (1000, 610)), .0009, "stipple", x=s * .01475, bevel=.0003)
        prof(P((1135, 678), (1212, 678), (1218, 740), (1140, 740)), .0008, "polymer", x=s * .0153, bevel=.0003)
        prof(P((925, 384), (1085, 378), (1098, 396), (915, 404)), .0008, "polymer", x=s * .0148, bevel=.0003)

    # slide
    PIVOTS["slide"] = (0, 0, z)
    slab = prof(P((42, 182), (42, 48), (1256, 46), (1256, 182)), .0255, "slate", "slide", bevel=.0021, segments=3)
    cut(slab, box(Y(760), Y(572), Z(104), Z(20), .0190, "dark", x=.0085, bevel=0))                                # ejection port
    box(Y(758), Y(574), Z(110), Z(47), .0150, "gunmetal", "slide", x=.0044, bevel=.0005)
    for i in range(7):
        x = 980 + i * 32
        for s in (-1, 1):
            cut(slab, box(Y(x + 13), Y(x), Z(176), Z(58), .0024, "dark", x=s * .0128, bevel=0))
            box(Y(x + 14), Y(x - 1), Z(177), Z(57), .0003, "dark", "slide", x=s * .01165, bevel=0)
    box(Y(1262), Y(1254), Z(178), Z(56), .0190, "polymer", "slide", bevel=.0006)
    prof(P((520, 184), (560, 174), (640, 172), (646, 184)), .0258, "dark", "slide", bevel=0)
    sight(Y(1186), Y(88), Z(47), "slide")
    barrel(Y(300), Y(20), z, .0069, .0046, "gunmetal", depth=.04)
    cyl(Y(900), Y(60), z, .0067, "steel")
    cyl(Y(700), Y(32), Z(205), .0029, "gunmetal")

    # trigger and guard
    PIVOTS["trigger"] = (0, Y(745), Z(306))
    prof(P((703, 296), (785, 296), (768, 338), (740, 395), (694, 440), (668, 446), (650, 420), (690, 396), (708, 350)), .0076, "polymer", "trigger", bevel=.0011)
    prof(P((700, 340), (712, 345), (694, 398), (656, 428), (648, 416), (684, 392)), .0026, "gunmetal", "trigger", bevel=.0003)
    guard = prof(P((470, 282), (497, 318), (492, 400), (482, 474), (740, 487), (795, 470), (850, 430), (870, 282)), .0120, "polymer", bevel=.0014)
    cut(guard, prof(P((560, 302), (535, 332), (533, 424), (558, 454), (735, 457), (786, 434), (810, 394), (800, 342), (745, 312)), .05, "dark", bevel=0))
    for i in range(9):
        box(Y(505), Y(489), Z(349 + i * 12), Z(344 + i * 12), .0090, "polymer", bevel=.0003)

    PIVOTS["mag"] = (0, Y(1160), Z(884))
    prof(P((1030, 886), (1278, 886), (1297, 924), (1280, 937), (1046, 937), (1030, 916)), .0285, "polymer", "mag", bevel=.0016)
    prof(P((862, 250), (1105, 250), (1290, 888), (1050, 888)), .0200, "gunmetal", "mag", bevel=.001)
    ANCHORS.update(rack=(0, Y(1085), .0765), muzzle=(0, Y(20) + .0012, z), foregrip=(0, .010, -.045), mag=(0, Y(1165), Z(925)), eject=(.014, Y(665), .0775))


def black_rifle():
    """Long black battle rifle: carry handle you look through, riveted box receiver, slotted handguard, fixed stock."""
    P, Y, Z = measured(.00045, 1345, 367, -1)
    z = Z(162)
    upper = prof(P((938, 97), (1404, 97), (1424, 122), (1424, 187), (938, 187)), .0400, "slate", bevel=.0022, segments=3)
    cut(upper, box(.022, .082, .093, .110, .012, "dark", x=.020, bevel=0))
    box(.024, .080, .094, .109, .006, "steel", "bolt", x=.0150, bevel=.001)
    lathe([(0, .004), (.017, .0045), (.019, .003)], "gunmetal", "bolt", .018, .1015, 18, axis="X", y=.074)
    PIVOTS["bolt"] = (0, .05, .1015)
    prof(P((950, 183), (1432, 183), (1432, 272), (1000, 272), (964, 236)), .0370, "slate", bevel=.0020, segments=3)
    box(Y(1424), Y(942), Z(190), Z(185), .0404, "dark", bevel=0)
    for s in (-1, 1):
        for x0, x1, zz in ((1012, 1125, 192), (1012, 1075, 238)):
            box(Y(x1), Y(x0), Z(zz + 3), Z(zz - 3), .0006, "dark", x=s * .0186, bevel=0)
        for x, zz in ((960, 160), (960, 132), (960, 108), (1025, 160), (1160, 162), (1260, 162), (1382, 162)):
            lathe([(0, .0024), (s * .0008, .0021), (s * .0011, .0010)], "gunmetal", x=s * .0200, y=Y(x), z=Z(zz), n=16, axis="X")
        for x, zz in ((985, 204), (1385, 204), (1385, 232), (1410, 246), (1210, 244)):
            lathe([(0, .0030), (s * .0008, .0027), (s * .0011, .0012)], "gunmetal", x=s * .0185, y=Y(x), z=Z(zz), n=16, axis="X")
        prof(P((1080, 206), (1166, 206), (1166, 236), (1092, 236)), .0024, "gunmetal", x=s * .0194, bevel=.0006)
        lathe([(0, .0100), (s * .0022, .0100), (s * .0030, .0090)], "gunmetal", x=s * .0184, y=Y(1282), z=Z(222), n=32, axis="X")     # selector
        prof(P((1272, 216), (1318, 222), (1318, 232), (1276, 230)), .0022, "steel", x=s * .0216, bevel=.0005)

    # Carry handle. Both legs have a window, so the sights can be used through it.
    for s in (-1, 1):
        side = prof(P((916, 25), (1330, 25), (1348, 72), (1392, 102), (936, 102)), .0042, "slate", x=s * .0094, bevel=.0012)
        cut(side, prof(P((990, 50), (1236, 50), (1262, 76), (1262, 96), (966, 96), (970, 66)), .06, "dark", bevel=0))
    prof(P((918, 25), (1328, 25), (1337, 50), (925, 50)), .0220, "slate", bevel=.0014)
    sight(Y(1392), Y(300), Z(98) + .0008, "body")
    for s in (-1, 1):                                                                # wings either side of the front sight
        prof(P((288, 108), (316, 108), (313, 68), (294, 68)), .0024, "gunmetal", x=s * .0080, bevel=.0007)
    prof(P((280, 92), (330, 92), (332, 198), (306, 198), (282, 160)), .0190, "gunmetal", bevel=.0014)

    # barrel, gas tube, handguard
    cyl(Y(945), Y(226), Z(118), .0072, "gunmetal")
    for x in (228, 345):
        cyl(Y(x + 28), Y(x), Z(118), .0084, "gunmetal")
    cyl(Y(945), Y(90), z, .0074, "gunmetal")
    for x0, x1, rr in ((252, 216, .0098), (400, 330, .0100)):
        cyl(Y(x0), Y(x1), z, rr, "gunmetal")
    lathe([(0, .0085), (.003, .0104), (.008, .0104), (.009, .0092), (.026, .0092), (.027, .0104), (.033, .0104)], "gunmetal", y=Y(96), z=z)
    barrel(Y(96) + .030, Y(96) + .0345, z, .0100, .0054, "gunmetal", depth=.0035)
    for s in (-1, 1):
        box(Y(82), Y(42), z - .0018, z + .0018, .002, "dark", x=s * .0088, bevel=0)
    hg = prof(P((560, 101), (942, 101), (942, 181), (560, 181)), .0450, "polymer", bevel=.0070, segments=4)
    for x in (625, 688, 750, 813):
        cut(hg, box(Y(x + 36), Y(x), Z(130), Z(122), .10, "dark", bevel=0))
        box(Y(x + 40), Y(x - 4), Z(134), Z(118), .0300, "dark", bevel=0)
    for s in (-1, 1):
        box(Y(935), Y(600), Z(170), Z(164), .0020, "polymer", x=s * .0222, bevel=.0005)
    box(Y(590), Y(570), Z(104), Z(93), .0180, "gunmetal", bevel=.0010)
    low = prof(P((384, 186), (942, 184), (942, 226), (610, 226), (556, 236), (446, 234), (392, 216)), .0380, "polymer", bevel=.0055, segments=4)
    for x in (668, 728, 790):
        cut(low, box(Y(x + 28), Y(x), Z(222), Z(212), .10, "dark", bevel=0))
    box(Y(700 + 130), Y(664), Z(224), Z(210), .0270, "dark", bevel=0)
    prof(P((340, 176), (392, 176), (392, 212), (366, 244), (346, 242), (340, 206)), .0110, "gunmetal", bevel=.0012)   # folded bipod foot

    # fixed stock
    prof(P((1422, 140), (1466, 138), (1512, 160), (1962, 160), (1968, 370), (1912, 374), (1502, 254), (1424, 250)), .0350, "polymer", bevel=.0062, segments=4)
    prof(P((1905, 152), (1962, 152), (1974, 372), (1916, 378)), .0365, "polymer", bevel=.0040, segments=3)
    prof(P((1950, 154), (1966, 154), (1978, 372), (1962, 377)), .0355, "rubber", bevel=.0030)
    for s in (-1, 1):
        box(Y(1891), Y(1882), Z(296), Z(214), .0010, "dark", x=s * .0182, bevel=0)

    # grip and trigger
    prof(P((1262, 262), (1382, 262), (1374, 304), (1462, 410), (1370, 448), (1300, 326), (1260, 306)), .0300, "polymer", bevel=.0060, segments=4)
    for i in range(10):
        x, zz = 1342 + i * 8.6, 318 + i * 11
        for s in (-1, 1):
            prof(P((x - 30, zz + 9), (x + 34, zz - 12), (x + 36, zz - 8), (x - 28, zz + 13)), .0012, "rubber", x=s * .0151, bevel=.0003)
    trigger(mat="gunmetal", guard="gunmetal", reach=.058)

    # magazine: steel, pressed ribs, leaning forwards
    PIVOTS["mag"] = (0, Y(1077), Z(300))
    front = P((1016, 240), (1015, 300), (1010, 360), (998, 420), (976, 480))
    rear = P((1142, 240), (1140, 300), (1134, 370), (1118, 440), (1094, 510))
    prof(front + rear[::-1], .0225, "slate", "mag", bevel=.0016)
    for k in (.12, .36, .60, .84):
        line = [(a[0] + (b[0] - a[0]) * k, a[1] + (b[1] - a[1]) * k) for a, b in zip(front, rear)]
        prof([(y + .0020, zz) for y, zz in line] + [(y - .0020, zz) for y, zz in line][::-1], .0245, "gunmetal", "mag", bevel=.0006)
    prof(P((970, 476), (1098, 508), (1092, 522), (966, 490)), .0255, "gunmetal", "mag", bevel=.0010)
    ANCHORS.update(rack=(.031, .074, .1015), muzzle=(0, Y(96) + .036, z), foregrip=(0, .275, .058), mag=(0, Y(1050), Z(480)), eject=(.024, .052, .1015))


def black_launcher():
    """Black six-shot revolver launcher: big open drum, tube sight on a riser, railed barrel, upright front grip."""
    P, Y, Z = measured(.00039, 590, 661, 1)
    zc = Z(545)
    orbit = .0425
    bz = zc + orbit
    prof(P((516, 492), (800, 376), (826, 376), (826, 546), (575, 548), (540, 546)), .0360, "slate", bevel=.0028, segments=3)
    lathe([(0, .0600), (.002, .0630), (.009, .0630), (.011, .0610)], "slate", y=Y(806), z=zc, n=72)                 # plate behind the drum
    PIVOTS["drum"] = (0, Y(1000), zc)
    drum = lathe([(0, .0600), (.003, .0625), (.120, .0625), (.126, .0600)], "slate", "drum", y=Y(838), z=zc, n=72)
    for k in range(6):
        a = math.radians(60 * k + 90)
        cx, cz = orbit * math.cos(a), zc + orbit * math.sin(a)
        cut(drum, cyl(Y(838) + .100, Y(838) + .15, cz, .0182, "dark", x=cx, n=32))
        a2 = a + math.radians(30)
        cut(drum, cyl(Y(838) + .010, Y(838) + .15, zc + .0695 * math.sin(a2), .0150, "dark", x=.0695 * math.cos(a2), n=32))
        cyl(Y(838) + .098, Y(838) + .112, cz, .0176, "brass", "drum", cx, 28)
        lathe([(.111, .0165), (.117, .0150), (.122, .0080), (.123, .001)], "red", "drum", cx, cz, 28, y=Y(838))
        cyl(Y(838) - .0015, Y(838) + .002, cz, .0170, "brass", "drum", cx, 28)
    ring = lathe([(0, .0655), (.002, .0675), (.016, .0675), (.030, .0640), (.036, .0560)], "gunmetal", y=Y(1160), z=zc, n=72)
    cut(ring, cyl(Y(1160) - .01, Y(1160) + .012, zc, .0640, "dark", n=72))
    for k in range(12):
        a = math.radians(30 * k + 15)
        lathe([(-.0015, .0016), (.0015, .0016)], "steel", x=.0670 * math.cos(a), y=Y(1180), z=zc + .0670 * math.sin(a), n=10)
    prof(P((808, 690), (835, 690), (1000, 712), (1265, 700), (1265, 748), (1090, 752), (980, 738), (815, 730)), .0300, "gunmetal", bevel=.0022)

    # top tube that joins the back to the front
    cyl(Y(716), Y(1200), Z(313), .0128, "slate")
    lathe([(0, .0125), (.002, .0148), (.011, .0148), (.012, .0135)], "gunmetal", y=Y(712), z=Z(313))
    lathe([(0, .0130), (.001, .0134), (.003, .0134), (.004, .0130)], "steel", y=Y(890), z=Z(313))
    prof(P((1186, 264), (1276, 264), (1292, 284), (1292, 440), (1214, 440), (1200, 372), (1186, 350)), .0340, "gunmetal", bevel=.0026, segments=3)
    prof(P((690, 346), (826, 330), (826, 400), (760, 404), (690, 392)), .0300, "gunmetal", bevel=.0024)
    for s in (-1, 1):
        lathe([(0, .0045), (s * .002, .0045), (s * .003, .0035)], "steel", x=s * .0168, y=Y(1222), z=Z(330), n=20, axis="X")

    # tube sight on its riser, hollow so you can look through
    oz = Z(152)
    prof(P((910, 262), (1148, 262), (1148, 296), (910, 296)), .0300, "gunmetal", bevel=.0014)
    prof(P((950, 196), (1146, 196), (1146, 266), (932, 266)), .0270, "slate", bevel=.0018)
    body = prof([(Y(890), oz - .0205), (Y(1212), oz - .0205), (Y(1212), oz + .0205), (Y(890), oz + .0205)], .0440, "slate", bevel=.0045, segments=3)
    mod = body.modifiers.new("b", "BEVEL")                                           # rounded first: with the hole in it that goes wrong
    mod.width, mod.segments, mod.limit_method = body["bevel"], body["segments"], "ANGLE"
    apply_modifiers(body)
    body["bevel"] = 0
    cut(body, cyl(Y(860), Y(1240), oz, .0160, "dark"))
    eye = lathe([(0, .0165), (.002, .0180), (.016, .0180)], "rubber", y=Y(852), z=oz)
    cut(eye, cyl(Y(830), Y(910), oz, .0140, "dark"))
    rail(Y(890), Y(1205), oz + .0190, "gunmetal")
    for s in (-1, 1):
        for i in range(11):
            y = Y(905) + i * .0112
            box(y, y + .0060, oz - .0090, oz + .0090, .0050, "gunmetal", x=s * .0238, bevel=.0008)
        box(Y(1060), Y(1200), Z(236), Z(204), .0040, "gunmetal", x=s * .0150, bevel=.0010)
    lathe([(0, .0065), (.008, .0065), (.009, .0055)], "gunmetal", x=-.0235, y=Y(915), z=Z(222), n=20, axis="X")
    ANCHORS["sight"] = ANCHORS["optic"] = (0, Y(900), oz)

    # barrel with rails all round
    cyl(Y(1240), Y(1345), bz, .0205, "gunmetal")
    shroud = box(Y(1332), Y(1700), bz - .0240, bz + .0240, .0480, "slate", bevel=.0085, segments=3)
    for i in range(4):
        y = Y(1392 + i * 76)
        for k in (0, 1):
            cut(shroud, prof([(y + k * .0095, bz + .0060), (y + .0055 + k * .0095, bz + .0060), (y + .0055 + k * .0095, bz + .0180), (y + k * .0095, bz + .0180)],
                             .10, "dark", bevel=0))
        box(y - .002, y + .017, bz + .0050, bz + .0190, .0380, "dark", bevel=0)
    rail(Y(1332), Y(1680), bz + .0228)
    for s in (-1, 1):
        for i in range(13):
            y = Y(1380) + i * .0100
            box(y, y + .0055, bz - .0105, bz + .0035, .0050, "gunmetal", x=s * .0255, bevel=.0008)
    for i in range(12):
        y = Y(1400) + i * .0100
        box(y, y + .0055, bz - .0310, bz - .0225, .0210, "gunmetal", bevel=.0008)
    barrel(Y(1690), Y(1768), bz, .0235, .0178, "gunmetal", depth=.03)

    # front grip
    gy = Y(1525)
    box(gy - .030, gy + .030, bz - .0410, bz - .0290, .0300, "polymer", bevel=.0024, segments=3)
    top, rings = bz - .039, [(0, .0165), (.004, .0178)]
    for i in range(8):
        rings += [(.010 + i * .0118, .0178), (.0125 + i * .0118, .0160), (.0160 + i * .0118, .0160), (.0185 + i * .0118, .0178)]
    rings += [(.110, .0178), (.114, .0155)]
    lathe([(top - .114 + d, rr) for d, rr in rings], "polymer", y=gy, n=32, axis="Z")

    # adjustable stock, sloping down to the back
    prof(P((535, 352), (702, 334), (706, 394), (535, 424)), .0260, "gunmetal", bevel=.0040, segments=3)
    lathe([(-.016, .0060), (.016, .0060)], "steel", y=Y(664), z=Z(378), n=20, axis="X")
    prof(P((70, 402), (534, 348), (556, 408), (520, 492), (112, 540), (50, 446)), .0380, "polymer", bevel=.0070, segments=4)
    prof(P((96, 520), (440, 492), (430, 548), (300, 556), (326, 628), (318, 660), (205, 728), (150, 700)), .0260, "polymer", bevel=.0036, segments=3)
    prof(P((24, 428), (66, 396), (112, 520), (222, 712), (200, 734), (150, 722), (104, 668)), .0390, "rubber", bevel=.0040, segments=3)
    for s in (-1, 1):
        for i in range(12):                                                          # the scalloped edge along the side
            x = 92 + i * 36
            zz = 470 - (x - 92) * .135
            prof(P((x, zz), (x + 22, zz - 3), (x + 30, zz - 14), (x + 34, zz - 14), (x + 25, zz + 3), (x + 1, zz + 6)), .0008, "dark", x=s * .0191, bevel=0)
        lathe([(0, .0060), (s * .0018, .0060), (s * .0018, .0038)], "steel", x=s * .0130, y=Y(196), z=Z(583), n=28, axis="X")
        for i in range(4):
            lathe([(0, .0028), (s * .0004, .0028)], "dark", x=s * .0131, y=Y(165 + i * 41), z=Z(541 - i * 4), n=16, axis="X")

    # grip and trigger
    prof(P((574, 540), (676, 540), (674, 604), (652, 656), (606, 776), (468, 748), (556, 594)), .0310, "polymer", bevel=.0064, segments=4)
    for s in (-1, 1):
        prof(P((592, 604), (652, 604), (632, 658), (594, 754), (500, 734), (560, 640)), .0010, "stipple", x=s * .0155, bevel=.0003)
    trigger(y=Y(740), z=.0365, mat="steel", guard="gunmetal", reach=.041)
    screws([(Y(650), Z(470)), (Y(770), Z(420)), (Y(780), Z(520))], .0180, .0030, mat="gunmetal")
    ANCHORS.update(muzzle=(0, Y(1768) + .002, bz), foregrip=(0, gy, .020), mag=(0, Y(1000), Z(640)), eject=(.055, Y(900), zc))


def black_stakegun():
    """Long flat stake driver in black steel: thumbhole stock with a shoulder hook, a row of holes that show the stake."""
    P, Y, Z = measured(.00032, 840, 440, 1)
    z = Z(221)
    beam = prof(P((880, 194), (2130, 188), (2188, 204), (2188, 240), (2050, 262), (2020, 270), (1140, 270), (930, 262)), .0340, "slate", bevel=.0018)
    cut(beam, cyl(Y(1360), Y(2260), z, .0075, "dark", n=32))
    for i in range(9):
        cut(beam, lathe([(-.03, .0034), (.03, .0034)], "dark", y=Y(1410 + i * 70), z=z, n=20, axis="X"))
    for s in (-1, 1):
        box(Y(1060), Y(2030), Z(266), Z(261), .0008, "dark", x=s * .0170, bevel=0)
        prof(P((902, 198), (1010, 198), (1030, 240), (940, 240)), .0016, "gunmetal", x=s * .0172, bevel=.0005)
    lathe([(0, .0104), (.003, .0104), (.004, .0094)], "gunmetal", y=Y(2186), z=z, n=32)
    cut(PARTS["body"][-1], cyl(Y(2100), Y(2260), z, .0075, "dark", n=32))

    # the stake
    PIVOTS["round"] = (0, Y(1700), z)
    lathe([(0, .0055), (.002, .0066), (.250, .0066), (.252, .0060)], "palewood", "round", y=Y(1385), z=z, n=14)
    lathe([(0, .0066), (.004, .0071), (.014, .0071), (.050, .0003)], "steel", "round", y=Y(2143), z=z, n=14)

    # sighting rail held off the beam, with hooks at the front
    box(Y(1066), Y(2012), Z(176), Z(168), .0120, "gunmetal", bevel=.0006)
    for x in (1066, 1380, 1690, 1988):
        box(Y(x), Y(x + 20), Z(194), Z(174), .0100, "gunmetal", bevel=.0005)
    for x in (2034, 2092):
        prof(P((x, 192), (x + 8, 168), (x + 46, 168), (x + 46, 176), (x + 15, 176), (x + 12, 192)), .0120, "gunmetal", bevel=.0005)
    box(Y(905), Y(960), Z(200), Z(169), .0200, "gunmetal", bevel=.0010)
    sight(Y(932), Y(1935), Z(169.5))

    # fore-end, and the housing in front of the trigger
    prof(P((1300, 268), (2036, 268), (2000, 302), (1720, 336), (1440, 372), (1392, 364), (1312, 312)), .0400, "polymer", bevel=.0042, segments=3)
    prof(P((1306, 276), (2022, 276), (2010, 288), (1312, 292)), .0420, "slate", bevel=.0008)
    prof(P((972, 246), (1140, 246), (1164, 284), (1300, 284), (1300, 322), (1198, 330), (1142, 412), (1040, 412), (1040, 286), (976, 272)), .0300, "slate", bevel=.0018)
    prof(P((1052, 286), (1136, 286), (1136, 372), (1052, 372)), .0330, "gunmetal", bevel=.0014)
    for s in (-1, 1):
        prof(P((1000, 254), (1086, 254), (1092, 274), (1006, 268)), .0012, "gunmetal", x=s * .0153, bevel=.0004)
    prof(P((905, 352), (975, 376), (1046, 376), (1046, 406), (970, 406), (895, 392)), .0120, "slate", bevel=.0012)

    # stock and grip in one piece
    prof(P((292, 236), (366, 195), (884, 195), (936, 264), (604, 264), (338, 398), (292, 386)), .0300, "polymer", bevel=.0040, segments=3)
    prof(P((690, 240), (900, 236), (956, 300), (936, 372), (884, 456), (852, 520), (880, 584), (752, 564), (746, 508), (806, 396), (806, 332)), .0310, "polymer", bevel=.0060, segments=4)
    for s in (-1, 1):
        prof(P((400, 212), (560, 262), (560, 270), (392, 356), (322, 372), (322, 244)), .0010, "slate", x=s * .0150, bevel=.0003)
        prof(P((836, 400), (884, 400), (846, 470), (826, 540), (772, 540), (776, 506)), .0010, "stipple", x=s * .0155, bevel=.0003)
    # hinge and shoulder hook
    prof(P((238, 198), (262, 182), (300, 188), (316, 236), (292, 268), (292, 390), (260, 390), (260, 268), (238, 232)), .0340, "slate", bevel=.0016)
    prof(P((254, 386), (340, 386), (364, 420), (342, 458), (300, 470), (262, 442)), .0360, "slate", bevel=.0024)
    for s in (-1, 1):
        for x, zz, rr in ((270, 212, .0042), (308, 426, .0040), (150, 236, .0046)):
            lathe([(0, rr), (s * .0012, rr), (s * .0016, rr * .8)], "gunmetal", x=s * .0172, y=Y(x), z=Z(zz), n=24, axis="X")
        for zz in (244, 428):
            cyl(Y(130), Y(280), Z(zz), .0034, "steel", x=s * .0095, n=18)
    prof(P((94, 238), (150, 180), (226, 232), (222, 252), (156, 296), (156, 508), (192, 540), (180, 556), (106, 516), (110, 296), (94, 270)), .0340, "rubber", bevel=.0026, segments=3)

    trigger(y=Y(980), z=Z(318), mat="steel", guard="slate", reach=.030)
    ANCHORS.update(muzzle=(0, Y(2200), z), foregrip=(0, Y(1500), .034), mag=(0, Y(1094), Z(370)), eject=(0, Y(1700), Z(190)))


BUILD = {"pistol": pistol, "assaultrifle": rifle, "crossbow": crossbow, "grenadelauncher": launcher, "stakegun": stakegun}
BUILD[WEAPON]()


# ---------------------------------------------------------------- finish: bevel, join, unwrap
part_names = list(PARTS)
everything = []
for idx, name in enumerate(part_names):
    for ob in PARTS[name]:
        if ob["bevel"] > 0:
            mod = ob.modifiers.new("b", "BEVEL")
            mod.width = ob["bevel"]; mod.segments = ob["segments"]
            mod.limit_method = "ANGLE"; mod.angle_limit = math.radians(32)
            mod.use_clamp_overlap = True
            apply_modifiers(ob)
        attr = ob.data.attributes.new("part", "INT", "FACE")
        attr.data.foreach_set("value", [idx] * len(ob.data.polygons))
        everything.append(ob)

bpy.ops.object.select_all(action="DESELECT")
for ob in everything:
    ob.select_set(True)
gun = everything[0]
bpy.context.view_layer.objects.active = gun
bpy.ops.object.join()
gun.name = NAME
bpy.ops.object.mode_set(mode="EDIT")
bpy.ops.mesh.select_all(action="SELECT")
bpy.ops.mesh.remove_doubles(threshold=1e-6)
bpy.ops.mesh.quads_convert_to_tris()
bpy.ops.object.mode_set(mode="OBJECT")
bpy.ops.object.shade_smooth_by_angle(angle=math.radians(38))
for mod in list(gun.modifiers):
    apply_modifiers(gun)
    break
tris = len(gun.data.polygons)
dims = [round(d, 3) for d in gun.dimensions]

# Aiming down the sights only works if nothing is in the way.
eye_line = Vector(ANCHORS["sight"])
for back in (.12, .25, .40):
    hit, where, _, _ = gun.ray_cast(eye_line - Vector((0, back, 0)), Vector((0, 1, 0)))
    if hit:
        print(f"BLOCKED {NAME}: the sight line hits the gun at {tuple(round(c, 4) for c in where)}")
        sys.exit(1)


# ---------------------------------------------------------------- preview
def gpu():
    if "--cpu" in argv:   # when something else fills the graphics card
        scene.render.engine = "CYCLES"
        return "CPU"
    scene.render.engine = "CYCLES"
    prefs = bpy.context.preferences.addons["cycles"].preferences
    for kind in ("OPTIX", "CUDA"):
        try:
            prefs.compute_device_type = kind
            prefs.get_devices()
            for d in prefs.devices:
                d.use = d.type == kind
            if any(d.use for d in prefs.devices):
                scene.cycles.device = "GPU"
                return kind
        except TypeError:
            pass
    return "CPU"


device = gpu()


def preview(path):
    world = bpy.data.worlds.new("w"); scene.world = world; world.use_nodes = True
    world.node_tree.nodes["Background"].inputs[0].default_value = (.16, .175, .2, 1)
    lo = Vector([min(v.co[i] for v in gun.data.vertices) for i in range(3)])
    hi = Vector([max(v.co[i] for v in gun.data.vertices) for i in range(3)])
    mid, size = (lo + hi) / 2, (hi - lo).length
    for loc, e, col, sz in (((-1, .3, 1.1), 26, (1, .95, .88), .7), ((1.1, .9, .6), 16, (.6, .75, 1), .5),
                            ((-.5, -1.2, .3), 11, (1, .55, .35), .5)):
        ld = bpy.data.lights.new("l", "AREA"); ld.energy = e * size * size * 2; ld.color = col; ld.size = sz * size * 1.5
        lo_ = bpy.data.objects.new("l", ld); scene.collection.objects.link(lo_)
        lo_.location = mid + Vector(loc) * size
        lo_.rotation_euler = (mid - lo_.location).to_track_quat("-Z", "Y").to_euler()
    cam = bpy.data.cameras.new("c"); cam.lens = 70
    co = bpy.data.objects.new("c", cam); scene.collection.objects.link(co)
    co.location = mid + Vector((1.75, .25, .25) if "--side" in argv else (-1.75, .85, .62)).normalized() * size * 2.5
    co.rotation_euler = (mid - co.location).to_track_quat("-Z", "Y").to_euler()
    scene.camera = co
    scene.render.resolution_x, scene.render.resolution_y = 1280, 720
    scene.cycles.samples = 32
    scene.cycles.use_denoising = True
    scene.view_settings.view_transform = "AgX"
    scene.render.filepath = path
    bpy.ops.render.render(write_still=True)


preview(os.path.join(OUT, NAME + "_preview.png"))
print(f"RESULT {NAME}: tris={tris} dims={dims} parts={part_names} device={device}")
if PREVIEW_ONLY:
    sys.exit(0)

# ---------------------------------------------------------------- unwrap and bake
bpy.ops.object.select_all(action="DESELECT")
gun.select_set(True); bpy.context.view_layer.objects.active = gun
while gun.data.uv_layers:
    gun.data.uv_layers.remove(gun.data.uv_layers[0])
gun.data.uv_layers.new(name="UV")
bpy.ops.object.mode_set(mode="EDIT")
bpy.ops.mesh.select_all(action="SELECT")
bpy.ops.uv.smart_project(angle_limit=math.radians(66), island_margin=0.0015, area_weight=0.0, scale_to_bounds=False)
bpy.ops.object.mode_set(mode="OBJECT")


def bake(kind, channel=None, samples=16, noncolor=True):
    img = bpy.data.images.new("bake_" + (channel or kind), SIZE, SIZE, alpha=False, float_buffer=False)
    img.colorspace_settings.name = "Non-Color" if noncolor else "sRGB"
    for m in gun.data.materials:
        nt = m.node_tree
        node = nt.nodes.get("TARGET") or nt.nodes.new("ShaderNodeTexImage")
        node.name = "TARGET"; node.image = img
        nt.nodes.active = node
        surf = nt.nodes["OUT"].inputs["Surface"]
        if channel:
            src = json.loads(m["bake"])[channel]
            nt.links.new(nt.nodes[src[0]].outputs[src[1]], nt.nodes["EMIT"].inputs["Color"])
            nt.links.new(nt.nodes["EMIT"].outputs[0], surf)
        else:
            nt.links.new(nt.nodes["BSDF"].outputs[0], surf)
    scene.cycles.samples = samples
    scene.cycles.use_denoising = False
    bpy.ops.object.bake(type=kind, margin=8, use_clear=True)
    return img


import numpy as np


def px(img):
    a = np.empty(SIZE * SIZE * 4, dtype=np.float32)
    img.pixels.foreach_get(a)
    return a.reshape(SIZE, SIZE, 4)


def save(arr, name):
    img = bpy.data.images.new(name, SIZE, SIZE, alpha=True)
    img.colorspace_settings.name = "Non-Color"
    img.alpha_mode = "CHANNEL_PACKED"
    img.pixels.foreach_set(arr.astype(np.float32).ravel())
    img.filepath_raw = os.path.join(OUT, f"{NAME}_{name}.png")
    img.file_format = "PNG"
    img.save()


def bake_srgb():
    """Colour is baked linear, then encoded here so the PNG holds plain sRGB values."""
    c = np.clip(px(bake("EMIT", "color")), 0, 1)
    rgb = c[..., :3]
    c[..., :3] = np.where(rgb <= 0.0031308, rgb * 12.92, 1.055 * np.power(np.maximum(rgb, 1e-8), 1 / 2.4) - 0.055)
    c[..., 3] = 1
    return c


scene.world.light_settings.distance = 0.05
save(bake_srgb(), "base")
metal, rough = px(bake("EMIT", "metal", 1)), px(bake("EMIT", "rough"))
ao = px(bake("AO", samples=64))
mask = np.ones((SIZE, SIZE, 4), np.float32)        # the game's own layout: metallic, roughness, occlusion
mask[..., 0] = metal[..., 0]; mask[..., 1] = rough[..., 0]; mask[..., 2] = ao[..., 0]
save(mask, "mrao")
nrm = px(bake("NORMAL")); nrm[..., 3] = 1
save(nrm, "normal")


# ---------------------------------------------------------------- export (Unity axes: x, z, y; winding reversed)
def U(v):
    return (v[0], v[2], v[1])


me = gun.data
uv = me.uv_layers[0].data
part_of = [d.value for d in me.attributes["part"].data]
normals = me.corner_normals
blob = bytearray(b"HVP1")


def put_str(s):
    b = s.encode(); blob.extend(struct.pack("<i", len(b)) + b)


blob.extend(struct.pack("<i", len(ANCHORS)))
for k, v in ANCHORS.items():
    put_str(k); blob.extend(struct.pack("<3f", *U(v)))
blob.extend(struct.pack("<i", len(part_names)))
for idx, name in enumerate(part_names):
    piv = Vector(PIVOTS.get(name, (0, 0, 0)))
    seen, verts, tri = {}, [], []
    for p in me.polygons:
        if part_of[p.index] != idx:
            continue
        ids = []
        for li in p.loop_indices:
            co = me.vertices[me.loops[li].vertex_index].co - piv
            n, t = normals[li].vector, uv[li].uv
            key = (me.loops[li].vertex_index, round(n.x, 4), round(n.y, 4), round(n.z, 4), round(t.x, 6), round(t.y, 6))
            if key not in seen:
                seen[key] = len(verts)
                verts.append((*U(co), *U(n), t.x, t.y))
            ids.append(seen[key])
        tri.extend(reversed(ids))
    put_str(name)
    blob.extend(struct.pack("<3f", *U(piv)))
    blob.extend(struct.pack("<i", len(verts)))
    for v in verts:
        blob.extend(struct.pack("<8f", *v))
    blob.extend(struct.pack("<i", len(tri)))
    blob.extend(struct.pack(f"<{len(tri)}i", *tri))
with open(os.path.join(OUT, NAME + ".hvm"), "wb") as f:
    f.write(blob)
bpy.ops.wm.save_as_mainfile(filepath=os.path.join(OUT, NAME + ".blend"), compress=True)
print(f"EXPORTED {NAME}: {len(blob)} bytes")
