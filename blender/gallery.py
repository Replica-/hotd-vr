"""Studio pictures of the finished weapons and shells for the readme: blender -b --factory-startup -P blender/gallery.py -- <out folder> [weapon ...]
With names it renders only those weapons and leaves out the shells."""
import glob
import math
import os
import sys

import bpy
from mathutils import Vector

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
from shells import make_shell

OUT, *ONLY = sys.argv[sys.argv.index("--") + 1:]
OUT = os.path.abspath(OUT)
os.makedirs(OUT, exist_ok=True)


def light(at, to, energy, size, colour):
    data = bpy.data.lights.new("light", "AREA"); data.energy, data.size, data.color = energy, size, colour
    ob = bpy.data.objects.new("light", data); bpy.context.scene.collection.objects.link(ob)
    ob.location = at; ob.rotation_euler = (Vector(to) - Vector(at)).to_track_quat("-Z", "Y").to_euler()


def shoot(name, middle, way, scale, width, height, light_scale):
    scene = bpy.context.scene
    world = bpy.data.worlds.new("w"); scene.world = world; world.use_nodes = True
    world.node_tree.nodes["Background"].inputs[0].default_value = (.055, .058, .066, 1)
    cam = bpy.data.cameras.new("c"); cam.type = "ORTHO"; cam.ortho_scale = scale; cam.clip_start = .001
    ob = bpy.data.objects.new("c", cam); scene.collection.objects.link(ob); scene.camera = ob
    way = Vector(way).normalized()
    ob.location = middle + way * scale * 3; ob.rotation_euler = (-way).to_track_quat("-Z", "Y").to_euler()
    s = scale; e = 34 * s * s * light_scale
    light(middle + Vector((-1.0, .7, 1.1)) * s, middle, e, s * .9, (1, .96, .9))
    light(middle + Vector((-1.2, -1.0, .2)) * s, middle, e * .6, s * .8, (.72, .82, 1))
    light(middle + Vector((.9, .1, .9)) * s, middle, e * .9, s * .4, (1, .8, .6))
    scene.render.engine = "CYCLES"
    prefs = bpy.context.preferences.addons["cycles"].preferences
    prefs.compute_device_type = "OPTIX"; prefs.get_devices()
    for d in prefs.devices: d.use = d.type == "OPTIX"
    scene.cycles.device = "GPU"; scene.cycles.samples = 64; scene.cycles.use_denoising = True
    scene.view_settings.view_transform = "AgX"; scene.view_settings.look = "AgX - Medium High Contrast"
    r = scene.render; r.resolution_x, r.resolution_y, r.resolution_percentage = width, height, 100
    r.image_settings.file_format = "PNG"; r.filepath = os.path.join(OUT, name + ".png")
    bpy.ops.render.render(write_still=True)


for file in sorted(glob.glob(os.path.join(HERE, "..", "assets", "weapons", "*.blend"))):
    if ONLY and os.path.splitext(os.path.basename(file))[0] not in ONLY: continue
    bpy.ops.wm.open_mainfile(filepath=os.path.abspath(file), load_ui=False)
    for o in list(bpy.data.objects):
        if o.type != "MESH": bpy.data.objects.remove(o)
    points = [o.matrix_world @ v.co for o in bpy.data.objects for v in o.data.vertices]
    low = Vector(min(p[i] for p in points) for i in range(3)); high = Vector(max(p[i] for p in points) for i in range(3))
    # Seen from the left, a little from the front and above, with the whole gun in the picture.
    way = Vector((-1, .38, .24)).normalized()
    across = Vector((-way.y, way.x, 0)).normalized(); up = way.cross(across)
    a, u = [p.dot(across) for p in points], [p.dot(up) for p in points]
    middle = across * (max(a) + min(a)) / 2 + up * (max(u) + min(u)) / 2 + way * (low + high).dot(way) / 2
    shoot(os.path.splitext(os.path.basename(file))[0], middle, way, max(max(a) - min(a), (max(u) - min(u)) * 1.6) * 1.1, 640, 400, 1)

if ONLY:
    print("GALLERY done")
    sys.exit()

bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.context.preferences.addons["cycles"]
x = 0
for kind, step, rest in (("pistol", .030, .006), ("assaultrifle", .036, .0048), ("grenadelauncher", .062, .0215)):
    for turn in (24, 156):
        ob = make_shell(kind, 64)
        ob.rotation_euler = (0, 0, math.radians(turn))
        middle = Vector((0, sum(v.co.y for v in ob.data.vertices) / len(ob.data.vertices), 0)); middle.rotate(ob.rotation_euler)
        ob.location = Vector((x, 0, rest)) - middle
        x += step
bpy.ops.mesh.primitive_plane_add(size=6)
floor = bpy.data.materials.new("floor"); floor.use_nodes = True
b = floor.node_tree.nodes["Principled BSDF"]; b.inputs["Base Color"].default_value = (.035, .037, .042, 1); b.inputs["Roughness"].default_value = .5
bpy.context.object.data.materials.append(floor)
shoot("shells", Vector(((x - .062) / 2, .012, .016)), (-.12, -1, .75), .27, 1920, 640, 1)
print("GALLERY done")
