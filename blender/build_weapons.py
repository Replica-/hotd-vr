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
M["limb"] = M["steel"]
if VARIANT != "standard":
    for key, spec in SKINS[WEAPON][VARIANT].items():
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
def pistol():
    """Heavy long-slide service pistol, slab sides, ported barrel, red trim."""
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
    co.location = mid + Vector((-1.75, .85, .62)).normalized() * size * 2.5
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
