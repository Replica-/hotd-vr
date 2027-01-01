"""A left leather glove in several grips, and a belt pouch for the clips: blender -b --factory-startup -P blender/glove.py -- <folder> [preview.png]

In metres. The hand holds something at 0: fingers point along +Y, the thumb side is +Z and the palm faces +X.
The glove is made once, then bent. Every grip has the same points in the same order, so the game can blend between them.
"""
import math
import os
import struct
import sys

import bpy
import numpy as np
import openvdb

ARGS = sys.argv[sys.argv.index("--") + 1:]
OUT, SIZE = ARGS[0], 1024
os.makedirs(OUT, exist_ok=True)
rng = np.random.default_rng(3)
V = lambda *a: np.array(a, float)

# ---------------------------------------------------------------- bones

# knuckle, sideways angle, lengths, radii; index finger first
FINGERS = [
    (V(-.034, .030, .033), 7, (.043, .026, .021), (.0112, .0102, .0094, .0084)),
    (V(-.036, .036, .011), 2, (.047, .030, .022), (.0115, .0104, .0096, .0086)),
    (V(-.035, .032, -.011), -4, (.044, .028, .022), (.0111, .0101, .0093, .0083)),
    (V(-.032, .021, -.032), -11, (.035, .021, .019), (.0100, .0091, .0084, .0076)),
]
THUMB = (V(-.024, -.040, .020), (.040, .033, .025), (.0150, .0128, .0114, .0098))
WRIST = V(-.032, -.062, 0)


def turn(axis, degrees):
    a = np.asarray(axis, float) / np.linalg.norm(axis); t = math.radians(degrees)
    k = np.array([[0, -a[2], a[1]], [a[2], 0, -a[0]], [-a[1], a[0], 0]])
    return np.eye(3) + math.sin(t) * k + (1 - math.cos(t)) * k @ k


# Bends in degrees: four fingers with three joints each, how far they spread, and the thumb: its way out and its two bends.
POSES = {
    "bind": dict(f=[(14, 18, 12)] * 4, spread=1.6, thumb=(.38, .62, .72), bend=(8, 10)),
    "open": dict(f=[(10, 14, 8), (15, 18, 10), (20, 22, 12), (24, 26, 16)], spread=1.0, thumb=(.42, .70, .58), bend=(10, 12)),
    "clip": dict(f=[(48, 72, 38), (50, 74, 40), (52, 74, 42), (54, 76, 44)], spread=.25, thumb=(.70, .70, .16), bend=(18, 38)),
    "slide": dict(f=[(50, 48, 14), (52, 50, 14), (54, 52, 16), (56, 54, 18)], spread=.3, thumb=(.92, .36, .14), bend=(12, 20)),
    "fore": dict(f=[(38, 54, 34), (40, 56, 36), (42, 58, 38), (44, 60, 40)], spread=.5, thumb=(.80, .56, .20), bend=(18, 32)),
}


def bones(pose):
    """Every bone as (start, end, turn): the palm, then three for each finger, then three for the thumb."""
    out = [(WRIST, V(-.035, .03, 0), np.eye(3))]
    for (at, side, lengths, _), bend in zip(FINGERS, pose["f"]):
        r, p = turn((1, 0, 0), side * pose["spread"]), at
        for length, b in zip(lengths, bend):
            r = r @ turn((0, 0, 1), -b)              # +Y towards +X, the palm side
            q = p + r @ V(0, length, 0); out.append((p, q, r)); p = q
    at, lengths, _ = THUMB
    y = V(*pose["thumb"]); y /= np.linalg.norm(y)
    x = np.cross(y, V(-1, .25, .3)); x /= np.linalg.norm(x)   # the thumb closes across the palm
    r, p = np.stack([np.cross(y, x), y, x], 1), at
    for length, b in zip(lengths, (0, *pose["bend"])):
        r = r @ turn((0, 0, 1), -b)
        q = p + r @ V(0, length, 0); out.append((p, q, r)); p = q
    return out


BIND = bones(POSES["bind"])
RADII = [None] + [(r[i], r[i + 1]) for *_, r in FINGERS for i in range(3)] + [(THUMB[2][i], THUMB[2][i + 1]) for i in range(3)]


# ---------------------------------------------------------------- shape

def smin(a, b, k):
    h = np.clip(.5 + .5 * (b - a) / k, 0, 1)
    return b + (a - b) * h - k * h * (1 - h)


def cone(p, a, b, ra, rb):
    ab = b - a; t = np.clip((p - a) @ ab / (ab @ ab), 0, 1)
    return np.linalg.norm(p - a - t[:, None] * ab, axis=1) - (ra + (rb - ra) * t)


def rbox(p, centre, half, r, rot=np.eye(3)):
    q = np.abs((p - centre) @ rot) - (np.asarray(half) - r)
    return np.linalg.norm(np.maximum(q, 0), axis=1) + np.minimum(q.max(1), 0) - r


def ellipse(p, centre, radii):
    q = (p - centre) / radii; n = np.linalg.norm(q, axis=1)
    return n * (n - 1) / np.maximum(np.linalg.norm(q / radii, axis=1), 1e-6)


def cuff(p, grow=0.0):
    """Wrist and gauntlet: an oval tube that widens away from the hand."""
    y = np.clip(p[:, 1], -.150, -.045); t = (-.045 - y) / .105
    wide = .0275 + .016 * t ** 1.4 + grow; flat = .72 + .10 * t
    q = np.stack([(p[:, 0] + .032) / flat, p[:, 2] + .001], 1)
    round_ = (np.linalg.norm(q, axis=1) - wide) * .8
    ends = np.maximum(p[:, 1] + .045, -.150 - p[:, 1])
    return np.maximum(round_, ends)


def hollow(p):
    """The room inside the open end of the cuff."""
    y = np.clip(p[:, 1], -.150, -.045); t = (-.045 - y) / .105
    q = np.stack([(p[:, 0] + .032) / (.72 + .10 * t), p[:, 2] + .001], 1)
    return np.maximum((np.linalg.norm(q, axis=1) - (.0275 + .016 * t ** 1.4 - .0075)) * .8, p[:, 1] + .112)


def chains(p):
    d = []
    for c in range(5):
        s = None
        for i in range(3):
            a, b, _ = BIND[1 + c * 3 + i]; ra, rb = RADII[1 + c * 3 + i]
            e = cone(p, a, b, ra, rb); s = e if s is None else smin(s, e, .004)
        d.append(s)
    return np.stack(d)


def plates(p):
    """The guards on the back of the hand and the fingers."""
    d = []
    for c in range(4):
        a, b, r = BIND[1 + c * 3]; ra, rb = RADII[1 + c * 3]
        d.append(rbox(p, a + r @ V(-ra * .72, .003, 0), (.0062, .0115, .0088), .0045, r))
        d.append(rbox(p, a + r @ V(-rb * .78, .031 * FINGERS[c][2][0] / .043, 0), (.0040, .0085, .0068), .0028, r))
        a, b, r = BIND[2 + c * 3]; ra, rb = RADII[2 + c * 3]
        d.append(rbox(p, (a + b) / 2 + r @ V(-ra * .80, 0, 0), (.0034, .0080, .0062), .0026, r))
    return np.min(d, 0)


def strap(p):
    return np.maximum(cuff(p, .0042), np.abs(p[:, 1] + .072) - .010)


def shape(p):
    slim = p.copy(); slim[:, 2] *= .0425 / np.interp(p[:, 1], [-.062, -.010, .035], [.0335, .0415, .0425])   # narrower at the wrist
    palm = rbox(slim, V(-.0355, -.012, .001), (.0145, .050, .0425), .0135)
    palm = smin(palm, ellipse(p, V(-.026, -.030, .022), V(.017, .032, .019)), .012)      # ball of the thumb
    palm = smin(palm, ellipse(p, V(-.028, -.032, -.022), V(.014, .032, .016)), .012)
    c = chains(p)
    hand = smin(palm, c[:4].min(0), .009)
    hand = smin(hand, c[4], .014)
    hand = smin(hand, cuff(p), .012)
    d = np.minimum(hand, smin(hand, plates(p), .0015))
    d = np.minimum(d, smin(d, strap(p), .001))
    d = np.minimum(d, np.maximum(cuff(p, .0026), p[:, 1] + .143))                          # rolled edge
    return np.maximum(d, -hollow(p))


STEP = .0029
low, high = V(-.085, -.156, -.080), V(.055, .150, .105)
count = np.ceil((high - low) / STEP).astype(int)
axes = [low[i] + STEP * np.arange(count[i]) for i in range(3)]
points = np.stack(np.meshgrid(*axes, indexing="ij"), -1).reshape(-1, 3)
field = np.concatenate([shape(part) for part in np.array_split(points, 20)]).reshape(count)
grid = openvdb.FloatGrid(1.0); grid.copyFromArray(field.astype(np.float32)); grid.gridClass = openvdb.GridClass.LEVEL_SET
verts, quads = grid.convertToQuads(isovalue=0.0)
verts = verts.astype(float) * STEP + low

# Land exactly on the surface.
for _ in range(3):
    e = 4e-4; d = shape(verts)
    g = np.stack([shape(verts + np.eye(3)[i] * e) - shape(verts - np.eye(3)[i] * e) for i in range(3)], 1)
    g /= np.maximum(np.linalg.norm(g, axis=1, keepdims=True), 1e-9)
    verts -= g * np.clip(d, -STEP / 2, STEP / 2)[:, None] * .7
normal = g


# ---------------------------------------------------------------- which bones move which point

edges = np.unique(np.sort(np.concatenate([quads[:, [i, (i + 1) % 4]] for i in range(4)]), 1), axis=0)


def smooth(values, times, amount=.5):
    n = np.bincount(edges.ravel(), minlength=len(verts)).astype(float)[:, None]
    for _ in range(times):
        s = np.zeros_like(values); np.add.at(s, edges[:, 0], values[edges[:, 1]]); np.add.at(s, edges[:, 1], values[edges[:, 0]])
        values = values * (1 - amount) + s / n * amount
    return values


def chain_of(p): return chains(p).argmin(0)


def weights_of(p):
    which, w = chain_of(p), np.zeros((len(p), 16))
    for c in range(5):
        m = which == c; q = p[m]
        a0 = BIND[1 + c * 3][0]; soft = .0055 if c < 4 else .008
        w0 = np.ones(len(q))
        for i in range(3):
            a, b, r = BIND[1 + c * 3 + i]
            along = (q - a) @ r[:, 1] - (.002 if i == 0 else 0)
            past = 1 / (1 + np.exp(-along / soft * 2.2)) if i or c == 4 else np.clip((along + .010) / .018, 0, 1)
            if c == 4 and i == 0:   # the ball of the thumb belongs mostly to the palm
                past = np.clip((along - .004) / .030, 0, 1) * np.clip(1 - (cone(q, *BIND[13][:2], *RADII[13]) - .001) / .010, 0, 1)
            past = past * (w0 if i == 0 else 1)
            if i == 0: w[m, 0] = 1 - past; stay = past
            else: w[m, c * 3 + i] = stay * (1 - past); stay = stay * past
        w[m, c * 3 + 3] = stay
    return w


W = smooth(weights_of(verts), 4)
W[verts[:, 1] < -.05] = np.eye(16)[0]
W /= W.sum(1, keepdims=True)


def bent(name):
    new = np.zeros_like(verts)
    for i, ((a, _, r), (b, _, s)) in enumerate(zip(BIND, bones(POSES[name]))):
        new += W[:, i:i + 1] * ((verts - a) @ (s @ r.T).T + b)
    # Bending pinches the joints a little: relax only there.
    busy = np.clip((1 - W.max(1, keepdims=True)) * 3, 0, 1)
    return new * (1 - busy) + smooth(new, 3) * busy


# ---------------------------------------------------------------- blender mesh

for o in list(bpy.data.objects): bpy.data.objects.remove(o)
scene = bpy.context.scene


def new_mesh(name, v, f):
    me = bpy.data.meshes.new(name); me.from_pydata(v.tolist(), [], f.tolist()); me.update()
    ob = bpy.data.objects.new(name, me); scene.collection.objects.link(ob)
    me.shade_smooth()
    return ob


glove = new_mesh("glove", verts, quads)
centre = np.array([p.center for p in glove.data.polygons]); fn = np.array([p.normal for p in glove.data.polygons])
outward = -(shape(centre + fn * 4e-4) < shape(centre - fn * 4e-4)).mean()
if outward < -.5:
    quads = quads[:, ::-1]; bpy.data.objects.remove(glove); glove = new_mesh("glove", verts, quads)
    fn = -fn

# Real gloves are cut into a back and a palm; so is the texture. The inside of the cuff is a third piece.
nearest = chain_of(centre); back = np.zeros((len(centre), 3)); back[:] = V(-1, 0, 0)
for c in range(5):
    m = (nearest == c) & (chains(centre)[c] < .004) & (centre[:, 1] > (-.02 if c == 4 else FINGERS[min(c, 3)][0][1]))
    back[m] = -BIND[1 + c * 3 + 1][2][:, 0]
side = (fn * back).sum(1)
neighbour = {}
for f, q in enumerate(quads):
    for i in range(4): neighbour.setdefault(tuple(sorted((q[i], q[(i + 1) % 4]))), []).append(f)
pairs = np.array([v for v in neighbour.values() if len(v) == 2])
for _ in range(14):
    s = side.copy(); n = np.ones(len(side)); np.add.at(s, pairs[:, 0], side[pairs[:, 1]]); np.add.at(s, pairs[:, 1], side[pairs[:, 0]])
    np.add.at(n, pairs.ravel(), 1); side = s / n
inner = np.abs(hollow(centre)) < .0012
label = np.where(inner, 2, side > 0)
for e in glove.data.edges:
    f = neighbour[tuple(sorted(e.vertices))]
    e.use_seam = bool(len(f) != 2 or label[f[0]] != label[f[1]])

# The pouch: an open leather box for a pistol clip, which the game stretches for bigger ones.
def pouch_shape(p):
    out = rbox(p, V(0, 0, -.004), (.0235, .0395, .040), .006)
    flap = rbox(p, V(-.0225, 0, .016), (.0035, .018, .027), .003)
    d = np.minimum(out, np.maximum(rbox(p, V(0, 0, .029), (.0252, .0412, .0065), .003), -10))
    d = np.minimum(d, smin(d, flap, .001))
    return np.maximum(d, -rbox(p, V(0, 0, .02), (.0185, .0345, .055), .004))
lo, hi = V(-.034, -.050, -.052), V(.034, .050, .050); n = np.ceil((hi - lo) / .0022).astype(int)
pp = np.stack(np.meshgrid(*[lo[i] + .0022 * np.arange(n[i]) for i in range(3)], indexing="ij"), -1).reshape(-1, 3)
g2 = openvdb.FloatGrid(1.0); g2.copyFromArray(pouch_shape(pp).reshape(n).astype(np.float32)); g2.gridClass = openvdb.GridClass.LEVEL_SET
pv, pq = g2.convertToQuads(isovalue=0.0); pv = pv * .0022 + lo
if outward < -.5: pq = pq[:, ::-1]
FAR = V(1, 0, 0)                     # beside the glove, so one picture and one material does for both
pouch = new_mesh("pouch", pv + FAR, pq)

for ob, smart in ((glove, False), (pouch, True)):
    bpy.ops.object.select_all(action="DESELECT"); ob.select_set(True); bpy.context.view_layer.objects.active = ob
    ob.data.uv_layers.new(name="UV")
    bpy.ops.object.mode_set(mode="EDIT"); bpy.ops.mesh.select_all(action="SELECT")
    if smart: bpy.ops.uv.smart_project(angle_limit=math.radians(60), island_margin=.01)
    else: bpy.ops.uv.unwrap(method="ANGLE_BASED", margin=.01)
    bpy.ops.object.mode_set(mode="OBJECT")
glove.select_set(True); pouch.select_set(True); bpy.context.view_layer.objects.active = glove
bpy.ops.object.mode_set(mode="EDIT"); bpy.ops.mesh.select_all(action="SELECT")
bpy.ops.uv.select_all(action="SELECT"); bpy.ops.uv.average_islands_scale(); bpy.ops.uv.pack_islands(margin=.008)
bpy.ops.object.mode_set(mode="OBJECT")

# ---------------------------------------------------------------- textures: bake where each pixel lies, then paint by its place

scene.render.engine = "CYCLES"; scene.cycles.device = "CPU"
scene.world = scene.world or bpy.data.worlds.new("w")
mat = bpy.data.materials.new("place"); mat.use_nodes = True; t = mat.node_tree
geo, glow = t.nodes.new("ShaderNodeNewGeometry"), t.nodes.new("ShaderNodeEmission")
target = t.nodes.new("ShaderNodeTexImage"); t.nodes.active = target
t.links.new(glow.outputs[0], next(n for n in t.nodes if n.type == "OUTPUT_MATERIAL").inputs["Surface"])
for o in (glove, pouch): o.data.materials.append(mat)


def bake(kind, samples, output=None):
    img = bpy.data.images.new("b", SIZE, SIZE, alpha=True, float_buffer=True); img.colorspace_settings.name = "Non-Color"
    img.generated_color = (0, 0, 0, 0); target.image = img
    if output: t.links.new(geo.outputs[output], glow.inputs["Color"])
    scene.cycles.samples = samples
    bpy.ops.object.bake(type=kind, margin=6, use_clear=True)
    a = np.empty(SIZE * SIZE * 4, np.float32); img.pixels.foreach_get(a)
    return a.reshape(-1, 4)


scene.world.light_settings.distance = .03
where, facing, ao = bake("EMIT", 1, "Position"), bake("EMIT", 1, "Normal")[:, :3], bake("AO", 32)[:, :1]
painted = where[:, 3] > 0
P = where[painted, :3].astype(float); N = facing[painted]
is_pouch = P[:, 0] > .5


def noise(p, scale, octaves=4):
    out, amp = np.zeros(len(p)), .5
    for o in range(octaves):
        q = p * scale * 2 ** o; i = np.floor(q).astype(int); f = q - i; f = f * f * (3 - 2 * f); s = 0
        for dx in (0, 1):
            for dy in (0, 1):
                for dz in (0, 1):
                    h = np.sin((i[:, 0] + dx) * 127.1 + (i[:, 1] + dy) * 311.7 + (i[:, 2] + dz) * 74.7 + o * 13) * 43758.5453
                    s = s + (h - np.floor(h)) * np.prod(np.where([dx, dy, dz], f, 1 - f), 1)
        out += amp * s; amp *= .5
    return out / (1 - .5 ** octaves)


def cells(p, scale):
    """Distance to the nearest of a jittered lattice of dots: leather grain."""
    q = p * scale; i = np.floor(q).astype(int); one = np.full(len(p), 9.); two = one.copy()
    for d in np.ndindex(3, 3, 3):
        c = i + np.array(d) - 1
        h = np.stack([np.sin(c @ np.array(k)) * 43758.5453 for k in ((127.1, 311.7, 74.7), (269.5, 183.3, 246.1), (113.5, 271.9, 124.6))], 1)
        r = np.linalg.norm(c + h - np.floor(h) - q, axis=1)
        two = np.minimum(two, np.maximum(r, one)); one = np.minimum(one, r)
    return two - one


def step(x, a, b): x = np.clip((x - a) / (b - a), 0, 1); return x * x * (3 - 2 * x)


H = P.copy(); H[is_pouch] -= FAR
wear, dirt = noise(P, 60), noise(P, 22)
grain = cells(P, 520)
height = -.00012 * (1 - step(grain, .0, .22)) + .00012 * noise(P, 240, 3)
leather = np.array([.36, .205, .115]) * (.72 + .55 * dirt)[:, None]
rough = .56 + .22 * (wear - .5) + .06 * (1 - step(grain, 0, .2))
metal = np.zeros(len(P))
worn = lambda base, light, amount: base + (np.asarray(light) - base) * amount[:, None]
leather = worn(leather, (.52, .33, .20), step(wear, .52, .74) * .55)

g = ~is_pouch
d_plate, d_strap = np.full(len(P), 1.), np.full(len(P), 1.)
d_plate[g], d_strap[g] = plates(H[g]), strap(H[g])
on_strap = d_strap < .0006
on_plate = (d_plate < .0007) & ~on_strap
ch = chains(H); near = ch.argmin(0); in_finger = (ch.min(0) < .003) & g & ~on_plate
seam_at, along = np.full(len(P), 1.), np.zeros(len(P))
for c in range(5):
    for i in range(3):
        a, b, r = BIND[1 + c * 3 + i]; q = (H - a) @ r; length = np.linalg.norm(b - a)
        m = in_finger & (near == c) & (q[:, 1] > (-.004 if i else .0)) & ((q[:, 1] <= length) | (i == 2))
        seam_at[m] = q[m, 0]; along[m] = q[m, 1] + .04 * i
# Along the edge of the hand between the fingers and the cuff.
edge = g & ~in_finger & ~on_strap & ~on_plate & (np.abs(N[:, 2]) > .55) & (H[:, 1] < .05)
seam_at[edge], along[edge] = H[edge, 0] + .034, H[edge, 1]
stitches = lambda s, l: (np.abs(np.abs(s) - .0021) < .00050) & (np.abs((l / .0036) % 1 - .5) < .33)

# The palm is darker suede, with a sewn-on patch.
palm_face = (N[:, 0] > .15) & g & ~on_strap & (H[:, 1] > -.062) & ~on_plate
suede = np.array([.17, .115, .080]) * (.75 + .5 * dirt)[:, None]
leather[palm_face] = suede[palm_face]; rough[palm_face] = .82; height[palm_face] = .0002 * noise(P[palm_face], 700, 2)
q = np.maximum(np.abs(H[:, 1] + .012) - .028, np.abs(H[:, 2]) - .026)
patch = palm_face & ~in_finger & (q < 0)
leather[patch] *= .72; height[patch] += .0005
sewn = palm_face & ~in_finger & (np.abs(q + .0025) < .0005) & (np.abs(((H[:, 1] + H[:, 2]) / .0036) % 1 - .5) < .33)

# Guards: black hard leather, worn grey on the corners.
black = np.array([.075, .070, .068]) * (.8 + .5 * dirt)[:, None]
leather[on_plate] = worn(black, (.30, .27, .24), step(wear, .55, .76) * .7)[on_plate]; rough[on_plate] = (.40 + .25 * (wear - .4))[on_plate]
height[on_plate] *= .5
rim = g & (np.abs(d_plate - .0010) < .0005) & ~on_strap
height[rim] -= .0003; leather[rim] *= .45
# Strap: black webbing, with a steel buckle on the back.
weave = np.sin(H[:, 1] * 5200) * np.sin(np.arctan2(H[:, 2], H[:, 0] + .032) * 170)
leather[on_strap] = (black * (1 + .25 * weave)[:, None])[on_strap]; rough[on_strap] = .85; height[on_strap] = (.00025 * weave)[on_strap]
bq = np.maximum(np.abs(H[:, 1] + .072) - .0085, np.abs(H[:, 2] - .004) - .010)
buckle = on_strap & (N[:, 0] < -.3) & (bq < 0) & (bq > -.0034) | on_strap & (N[:, 0] < -.3) & (bq < 0) & (np.abs(H[:, 2] - .004) < .0013)
leather[buckle] = worn(np.array([.60, .58, .55]) * np.ones((len(P), 1)), (.32, .22, .15), step(dirt, .5, .75))[buckle]
rough[buckle] = .32; metal[buckle] = 1; height[buckle] = .0009
# The cuff has a stitched hem and folds.
gauntlet = g & (H[:, 1] < -.083)
height[gauntlet] += .0004 * np.sin(H[gauntlet, 1] * 420 + 3 * noise(P[gauntlet], 40, 2))
hem = gauntlet & (np.abs(H[:, 1] + .1395) < .00055) & (np.abs((np.arctan2(H[:, 2], H[:, 0] + .032) * .038 / .0036) % 1 - .5) < .33)
inside = g & (np.abs(hollow(H)) < .0012)
leather[inside] = (.06, .05, .045); rough[inside] = .95

# The pouch is the same leather, darker, sewn along its edges.
leather[is_pouch] *= .62
edge_p = np.sort(np.stack([np.abs(np.abs(H[:, 1]) - .0345), np.abs(H[:, 2] + .036)], 1), 1)[:, 0]
sewn_p = is_pouch & (np.abs(N[:, 0]) > .7) & (np.abs(edge_p) < .0005) & (np.abs(((H[:, 1] + H[:, 2]) / .0036) % 1 - .5) < .33) & (H[:, 2] < .02)
leather[is_pouch & (np.abs(H[:, 0]) < .0190) & (np.abs(H[:, 1]) < .0350) & (H[:, 2] > -.034)] = (.05, .042, .038)

groove = np.abs(seam_at) < .0006
leather[groove] *= .45; height[groove] -= .0005
height[(np.abs(seam_at) >= .0006) & (np.abs(seam_at) < .003)] += .00025
for s in (stitches(seam_at, along) & g, sewn, hem, sewn_p):
    leather[s] = np.array([.62, .50, .34]) * (.7 + .5 * wear[s])[:, None]; rough[s] = .7; height[s] += .0004

# The whole glove is black. Only shine, grain and a little wear tell its parts apart.
grey = leather[g].mean(1, keepdims=True)
leather[g] = (.050 + .16 * grey) * V(1, .985, .97)
for s, shade in ((stitches(seam_at, along) & g, .13), (sewn, .13), (hem, .13), (buckle, .16), (on_plate, .055), (on_strap & ~buckle, .055)):
    leather[s] = shade * (.75 + .5 * wear[s])[:, None]

full = np.zeros(SIZE * SIZE); full[painted] = height; full = full.reshape(SIZE, SIZE)
# How many metres one pixel covers, the same everywhere because the pieces share one scale.
area = sum(p.area for p in glove.data.polygons); uv = np.empty(len(glove.data.loops) * 2); glove.data.uv_layers[0].data.foreach_get("uv", uv)
u = uv.reshape(-1, 4, 2); covered = np.abs(((u[:, 0] - u[:, 2])[:, 0] * (u[:, 1] - u[:, 3])[:, 1] - (u[:, 0] - u[:, 2])[:, 1] * (u[:, 1] - u[:, 3])[:, 0]) / 2).sum()
pixel = math.sqrt(area / covered) / SIZE
ok = painted.reshape(SIZE, SIZE)
dx, dy = np.zeros_like(full), np.zeros_like(full)
dx[:, 1:-1] = (full[:, 2:] - full[:, :-2]) / 2 * (ok[:, 2:] & ok[:, :-2]); dy[1:-1] = (full[2:] - full[:-2]) / 2 * (ok[2:] & ok[:-2])
bump = np.stack([-dx / pixel, -dy / pixel, np.ones_like(dx)], -1); bump /= np.linalg.norm(bump, axis=-1, keepdims=True)


def save(rgb, name):
    a = np.ones((SIZE, SIZE, 4), np.float32); a[..., :3] = rgb
    img = bpy.data.images.new(name, SIZE, SIZE); img.colorspace_settings.name = "Non-Color"
    img.pixels.foreach_set(a.ravel()); img.filepath_raw = os.path.join(OUT, f"glove_{name}.png"); img.file_format = "PNG"; img.save()


def spread(values, empty):
    a = np.tile(np.asarray(empty, float), (SIZE * SIZE, 1)); a[painted] = values
    return np.clip(a, 0, 1).reshape(SIZE, SIZE, -1)


save(spread(leather, (.2, .12, .07)), "base")
save(np.dstack([spread(metal[:, None], [0]), spread(rough[:, None], [.7]), np.clip(ao.reshape(SIZE, SIZE, 1), 0, 1)]), "mrao")
save(bump * .5 + .5, "normal")

# ---------------------------------------------------------------- export: one part for each grip, and the pouch (Unity's axes)

swap = lambda a: a[:, [0, 2, 1]]
blob = bytearray(b"HVP1") + struct.pack("<i", 0) + struct.pack("<i", len(POSES))


def part(name, ob, shapes_v, take_uv):
    me = ob.data; loops = np.empty(len(me.loops), int); me.loops.foreach_get("vertex_index", loops)
    luv = np.empty(len(loops) * 2); me.uv_layers[0].data.foreach_get("uv", luv); luv = luv.reshape(-1, 2)
    key, first, ids = np.unique(np.column_stack([loops, np.round(luv * 1e6)]), axis=0, return_index=True, return_inverse=True)
    q = np.empty(len(me.polygons) * 4, int); me.polygons.foreach_get("vertices", q); q = q.reshape(-1, 4)
    d = np.cross(shapes_v[q[:, 2]] - shapes_v[q[:, 0]], shapes_v[q[:, 3]] - shapes_v[q[:, 1]])
    n = np.zeros_like(shapes_v)
    for i in range(4): np.add.at(n, q[:, i], d)
    n /= np.maximum(np.linalg.norm(n, axis=1, keepdims=True), 1e-12)
    pick = loops[first]
    v = np.hstack([swap(shapes_v[pick]), swap(n[pick]), luv[first]]).astype("<f4")
    c = ids.reshape(-1, 4); tris = np.concatenate([c[:, [0, 2, 1]], c[:, [0, 3, 2]]]).astype("<i4")
    blob.extend(struct.pack("<i", len(name)) + name.encode() + struct.pack("<3f", 0, 0, 0) + struct.pack("<i", len(v)) + v.tobytes() + struct.pack("<i", tris.size) + tris.tobytes())
    print(f"GLOVE {name}: {len(v)} points, {len(tris)} triangles")


SHAPES = {k: bent(k) for k in POSES if k != "bind"}
for k, v in SHAPES.items(): part(k, glove, v, True)
part("pouch", pouch, pv, True)
with open(os.path.join(OUT, "glove.hvm"), "wb") as f: f.write(blob)

# ---------------------------------------------------------------- picture

if len(ARGS) > 1:
    from mathutils import Vector
    show = bpy.data.materials.new("glove"); show.use_nodes = True; t = show.node_tree; b = t.nodes["Principled BSDF"]
    def tex(name, linear):
        n = t.nodes.new("ShaderNodeTexImage"); n.image = bpy.data.images.load(os.path.join(OUT, f"glove_{name}.png"))
        if linear: n.image.colorspace_settings.name = "Non-Color"
        return n
    t.links.new(tex("base", False).outputs[0], b.inputs["Base Color"])
    s = t.nodes.new("ShaderNodeSeparateColor"); t.links.new(tex("mrao", True).outputs[0], s.inputs[0]); t.links.new(s.outputs[0], b.inputs["Metallic"]); t.links.new(s.outputs[1], b.inputs["Roughness"])
    nm = t.nodes.new("ShaderNodeNormalMap"); t.links.new(tex("normal", True).outputs[0], nm.inputs["Color"]); t.links.new(nm.outputs[0], b.inputs["Normal"])
    from mathutils import Matrix
    glove.hide_render = True
    # The back of the hand on top, the palm underneath.
    for row, spin in enumerate((0, 180)):
        for col, k in enumerate(SHAPES):
            me = glove.data.copy(); me.vertices.foreach_set("co", SHAPES[k].ravel()); me.materials.clear(); me.materials.append(show); me.update()
            o = bpy.data.objects.new(k, me); scene.collection.objects.link(o)
            o.matrix_world = Matrix.Translation((col * .21, 0, -row * .27)) @ Matrix.Rotation(math.radians(spin + 18), 4, "Z") @ Matrix.Rotation(math.radians(90), 4, "Y") @ Matrix.Rotation(math.radians(90), 4, "X")
            o.matrix_world = Matrix.Translation((col * .21, 0, -row * .27)) @ Matrix.Rotation(math.radians(spin + 18), 4, "Z") @ Matrix(((0, 0, 1, 0), (1, 0, 0, 0), (0, 1, 0, 0), (0, 0, 0, 1)))
    pouch.data.materials.clear(); pouch.data.materials.append(show)
    pouch.matrix_world = Matrix.Translation((.84, 0, -.03)) @ Matrix.Rotation(math.radians(-55), 4, "X") @ Matrix.Rotation(math.radians(70), 4, "Z") @ Matrix.Translation((-1, 0, 0))
    def light(at, energy, size, colour):
        l = bpy.data.lights.new("l", "AREA"); l.energy, l.size, l.color = energy, size, colour
        o = bpy.data.objects.new("l", l); scene.collection.objects.link(o); o.location = at
        o.rotation_euler = (Vector((.4, 0, -.13)) - Vector(at)).to_track_quat("-Z", "Y").to_euler()
    light((-.5, -1, .9), 16, .5, (1, .95, .88)); light((1.6, -.9, .2), 9, .5, (.75, .85, 1)); light((.4, .8, .8), 14, .4, (1, .8, .6))
    scene.world.use_nodes = True; scene.world.node_tree.nodes["Background"].inputs[0].default_value = (.12, .125, .135, 1)
    cam = bpy.data.cameras.new("c"); cam.type = "ORTHO"; cam.ortho_scale = 1.08; co = bpy.data.objects.new("c", cam); scene.collection.objects.link(co)
    co.location = (.40, -2, -.14); co.rotation_euler = (math.radians(90), 0, 0); scene.camera = co
    r = scene.render; r.resolution_x, r.resolution_y = 1920, 1080; r.filepath = ARGS[1]
    scene.cycles.samples = 24; scene.cycles.use_denoising = True
    bpy.ops.render.render(write_still=True)
print("GLOVE done")
