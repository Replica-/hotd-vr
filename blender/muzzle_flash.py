"""Muzzle flashes: burning gas as real volumes, rendered from the side and the front, on black.

blender -b --factory-startup -P muzzle_flash.py -- <kind> <out dir> [--size 512] [--variants 3]

Lengths are in parts of the flash's own length. The gun fires along +Y and the muzzle is at 0.
"""
import bpy, math, os, random, sys
from mathutils import Vector

args = sys.argv[sys.argv.index("--") + 1:]
KIND, OUT = args[0], args[1]
opt = lambda name, default: type(default)(args[args.index(name) + 1]) if name in args else default
SIZE, VARIANTS = opt("--size", 512), opt("--variants", 3)
os.makedirs(OUT, exist_ok=True)

# width: of the forward tongue. star: side jets, their reach and how far forward they lean. rough: how torn the gas is.
KINDS = {
    "pistol":  dict(width=.17, star=5, reach=.36, lean=.45, rough=.24, tongue=.78, bright=1.0, hot=1.0, sparks=16),
    "rifle":   dict(width=.125, star=4, reach=.34, lean=.30, rough=.19, tongue=.98, bright=1.1, hot=1.1, sparks=12),
    "launcher": dict(width=.27, star=7, reach=.42, lean=.75, rough=.34, tongue=.74, bright=.8, hot=.8, sparks=30),
    "gas":     dict(width=.13, star=3, reach=.24, lean=.70, rough=.26, tongue=.85, bright=.22, hot=.8, sparks=0),
}
K = KINDS[KIND]
# One flash in four steps: bursting out, full, tearing apart, last wisps.
STEPS = [dict(grow=.62, erode=.00, heat=1.25), dict(grow=1.0, erode=.10, heat=1.0),
         dict(grow=1.06, erode=.42, heat=.72), dict(grow=1.10, erode=.68, heat=.45)]

bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene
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
            break
    except TypeError:
        pass

mat = bpy.data.materials.new("fire"); mat.use_nodes = True
tree = mat.node_tree; nodes, links = tree.nodes, tree.links
nodes.clear()


class V:
    """A number in the shader, so that the formulas below can be written as formulas."""
    def __init__(self, socket): self.s = socket
    def __add__(a, b): return op("ADD", a, b)
    __radd__ = __add__
    def __sub__(a, b): return op("SUBTRACT", a, b)
    def __rsub__(a, b): return op("SUBTRACT", b, a)
    def __mul__(a, b): return op("MULTIPLY", a, b)
    __rmul__ = __mul__
    def __truediv__(a, b): return op("DIVIDE", a, b)
    def __pow__(a, b): return op("POWER", a, b)


def op(kind, *inputs, clamp=False):
    n = nodes.new("ShaderNodeMath"); n.operation = kind; n.use_clamp = clamp
    for i, v in enumerate(inputs):
        if isinstance(v, V): links.new(v.s, n.inputs[i])
        else: n.inputs[i].default_value = v
    return V(n.outputs[0])


def knob(v=0.0):
    n = nodes.new("ShaderNodeValue"); n.outputs[0].default_value = v
    return V(n.outputs[0]), n.outputs[0]


def split(socket):
    n = nodes.new("ShaderNodeSeparateXYZ"); links.new(socket, n.inputs[0])
    return [V(o) for o in n.outputs]


def join(x, y, z):
    n = nodes.new("ShaderNodeCombineXYZ")
    for i, v in enumerate((x, y, z)):
        if isinstance(v, V): links.new(v.s, n.inputs[i])
        else: n.inputs[i].default_value = v
    return n.outputs[0]


def noise(x, y, z, scale, detail, rough=.6):
    n = nodes.new("ShaderNodeTexNoise"); n.inputs["Scale"].default_value = scale
    n.inputs["Detail"].default_value = detail; n.inputs["Roughness"].default_value = rough
    links.new(join(x, y, z), n.inputs["Vector"])
    return n


sat = lambda v: op("ADD", v, 0.0, clamp=True)
low = lambda a, b: op("MINIMUM", a, b)
high = lambda a, b: op("MAXIMUM", a, b)
root = lambda v: op("SQRT", high(v, 0.0))
smooth = lambda v: (lambda t: t * t * (3.0 - 2.0 * t))(sat(v))

seed, SEED = knob(); grow, GROW = knob(1); erode, ERODE = knob(); heat, HEAT = knob(1); turn, TURN = knob()
x, y, z = split(nodes.new("ShaderNodeNewGeometry").outputs["Position"])

# The gas rushes forward, so its folds are drawn out along the shot and torn more the further they get.
big = split(noise(x + seed, (y / grow) * .55 - seed, z, 5.5, 2).outputs["Color"])
fine = split(noise(x, y * .5 + seed, z - seed, 19.0, 6, .68).outputs["Color"])
loose = K["rough"] * (sat(y * 1.6) * .85 + .25)
px = x + (big[0] - .5) * loose * 1.5 + (fine[0] - .5) * loose * .8
pz = z + (big[2] - .5) * loose * 1.5 + (fine[2] - .5) * loose * .8
py = y + (big[1] - .5) * loose * 1.2
across = root(px * px + pz * pz)
around = op("ARCTAN2", pz, px) + turn

# The tongue: pinched at the muzzle, widest a third of the way, then a ragged point.
s = sat(py / (grow * K["tongue"]))
flutes = 1.0 + .22 * op("COSINE", around * 3.0 + seed)
wide = K["width"] * (.18 + 2.3 * (s ** .8)) * ((1.0 - s) ** 1.15) * flutes
tongue = (1.0 - across / high(wide, .001)) * smooth(py * 30.0 + .6) * smooth((1.0 - s) * 3.5)

# The star: thin jets thrown sideways out of the muzzle.
jet = op("ABSOLUTE", op("COSINE", around * (K["star"] / 2))) ** 5.0
uneven = .72 + .5 * V(noise(op("COSINE", around) + seed, op("SINE", around), 0.0, 1.7, 0).outputs[0])
reach = K["reach"] * grow * uneven * (.22 + .9 * jet)
forward = op("ABSOLUTE", py - across * K["lean"] - .012)
star = (1.0 - across / high(reach, .001)) * sat(1.0 - forward / (.026 + across * .24))

# A small, almost white ball right at the muzzle.
ball = 1.0 - root(across * across + (py - .035) * (py - .035)) / (K["width"] * .62 * grow)

gas = high(high(tongue, star * 1.25), ball * 1.15)
gas = gas - erode * (.15 + 1.9 * V(noise(x + seed, y * .7, z, 9.0, 5, .7).outputs[0]) * sat(.35 + y))
gas = gas * (.20 + 1.6 * fine[1]) - .05
dense = smooth(gas * 2.6)
hot = sat((gas * 1.05 + sat(.10 - across) * 3.0 * sat(1.0 - y * 2.4)) * heat * K["hot"])

ramp = nodes.new("ShaderNodeValToRGB"); links.new(hot.s, ramp.inputs[0])
colours = [(0, (.9, .07, .004)), (.3, (1, .15, .010)), (.6, (1, .30, .035)), (.85, (1, .52, .11)), (1, (1, .74, .30))]
if KIND == "gas":
    colours = [(0, (.30, .36, .42)), (.5, (.55, .66, .76)), (1, (.9, .97, 1))]
ramp.color_ramp.elements[0].position, ramp.color_ramp.elements[1].position = colours[0][0], colours[-1][0]
ramp.color_ramp.elements[0].color, ramp.color_ramp.elements[1].color = (*colours[0][1], 1), (*colours[-1][1], 1)
for at, c in colours[1:-1]:
    ramp.color_ramp.elements.new(at).color = (*c, 1)

fire = nodes.new("ShaderNodeEmission"); links.new(ramp.outputs[0], fire.inputs["Color"])
links.new((dense * (1.6 + 13.0 * (hot ** 1.8)) * K["bright"] * heat).s, fire.inputs["Strength"])
out = nodes.new("ShaderNodeOutputMaterial"); links.new(fire.outputs[0], out.inputs["Volume"])
mat.cycles.volume_step_rate = .12 if hasattr(mat, "cycles") and hasattr(mat.cycles, "volume_step_rate") else 0

bpy.ops.mesh.primitive_cube_add(size=1, location=(0, .5, 0))
box = bpy.context.object; box.scale = (.98, 1.4, .98); box.data.materials.append(mat)

# Burning specks of powder, drawn out by their speed.
glow = bpy.data.materials.new("spark"); glow.use_nodes = True
g = glow.node_tree; g.nodes.clear()
shine = g.nodes.new("ShaderNodeEmission"); shine.inputs["Color"].default_value = (1, .42, .09, 1)
g.links.new(shine.outputs[0], g.nodes.new("ShaderNodeOutputMaterial").inputs["Surface"])
bpy.ops.mesh.primitive_uv_sphere_add(segments=8, ring_count=6, radius=1)
speck = bpy.context.object; speck.data.materials.append(glow); speck.hide_render = True
sparks = []
for _ in range(K["sparks"]):
    ob = speck.copy(); ob.hide_render = False; scene.collection.objects.link(ob); sparks.append(ob)


def throw_sparks(seed, step):
    rnd = random.Random(f"{KIND}{seed}")
    for ob in sparks:
        turn_, open_ = rnd.uniform(0, math.tau), rnd.uniform(.08, .75) ** 1.3
        way = Vector((math.cos(turn_) * math.sin(open_), math.cos(open_), math.sin(turn_) * math.sin(open_)))
        far, long_, thick = rnd.uniform(.28, 1.0), rnd.uniform(.012, .045), rnd.uniform(.0014, .0032)
        far *= (.45, .75, 1.0, 1.15)[step]
        ob.location = way * far
        ob.rotation_euler = way.to_track_quat("Y", "Z").to_euler()
        fade = (1, 1, .8, .45)[step]
        ob.scale = (thick * fade, long_ * fade, thick * fade)
    shine.inputs["Strength"].default_value = (6, 6, 3.5, 2)[step]


world = bpy.data.worlds.new("w"); scene.world = world; world.use_nodes = True
world.node_tree.nodes["Background"].inputs[0].default_value = (0, 0, 0, 1)
cam = bpy.data.cameras.new("c"); cam.type = "ORTHO"
co = bpy.data.objects.new("c", cam); scene.collection.objects.link(co); scene.camera = co
scene.cycles.samples = 48
scene.cycles.use_denoising = False
if hasattr(scene.cycles, "volume_biased"): scene.cycles.volume_biased = True
scene.view_settings.view_transform = "Standard"
scene.render.image_settings.file_format = "PNG"
scene.render.image_settings.color_mode = "RGB"

for v in range(VARIANTS):
    SEED.default_value = 3.7 + v * 11.3
    TURN.default_value = v * .9 + .4
    for i, step in enumerate(STEPS):
        GROW.default_value, ERODE.default_value, HEAT.default_value = step["grow"], step["erode"], step["heat"]
        throw_sparks(v, i)
        for side in (True, False):
            if side:   # the muzzle is on the left, 1/7 in
                co.location, co.rotation_euler = (5, .5, 0), (math.pi / 2, 0, math.pi / 2)
                cam.ortho_scale = 1.4
                scene.render.resolution_x, scene.render.resolution_y = SIZE, SIZE // 2
            else:      # as the shooter sees it, from behind
                co.location, co.rotation_euler = (0, -5, 0), (math.pi / 2, 0, 0)
                cam.ortho_scale = .9
                scene.render.resolution_x = scene.render.resolution_y = SIZE // 2
            scene.render.filepath = os.path.join(OUT, f"{KIND}_{'side' if side else 'front'}_{v}_{i}.png")
            bpy.ops.render.render(write_still=True)
print(f"FLASH {KIND} done")
