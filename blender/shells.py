"""Empty shell casings, in metres. The base is at 0 and the open mouth points along +Y.

Used by other scripts: from shells import make_shell
"""
import math
import os
import sys

import bmesh
import bpy

# Outline of the outside from the base to the mouth (y, radius), wall thickness, primer radius. Sizes of the real ones.
SHELLS = {
    # .45 pistol
    "pistol": ([(0, .0056), (.0004, .0060), (.0012, .0060), (.0014, .0052), (.0023, .0052), (.0030, .0060), (.0228, .0060)], .0004, .0027),
    # 5.56 rifle, with its narrow neck
    "assaultrifle": ([(0, .0044), (.0004, .0048), (.0011, .0048), (.0013, .0042), (.0025, .0042), (.0031, .0048), (.0365, .0045), (.0398, .0032), (.0447, .0032)], .0004, .0022),
    # 40 mm grenade
    "grenadelauncher": ([(0, .0205), (.0008, .0215), (.0022, .0215), (.0026, .0200), (.0460, .0200)], .0014, .0055),
}


def metal(name, colour, rough, bump=.0):
    m = bpy.data.materials.new(name); m.use_nodes = True
    t = m.node_tree; b = t.nodes["Principled BSDF"]
    b.inputs["Metallic"].default_value = 1
    # Fired brass is stained: uneven colour and shine.
    at = t.nodes.new("ShaderNodeTexCoord")
    n = t.nodes.new("ShaderNodeTexNoise"); n.inputs["Scale"].default_value = 260; n.inputs["Detail"].default_value = 5
    t.links.new(at.outputs["Object"], n.inputs["Vector"])
    c = t.nodes.new("ShaderNodeValToRGB")
    c.color_ramp.elements[0].position, c.color_ramp.elements[1].position = .32, .62
    c.color_ramp.elements[0].color = (*(v * .55 for v in colour), 1); c.color_ramp.elements[1].color = (*colour, 1)
    r = t.nodes.new("ShaderNodeMapRange"); r.inputs["To Min"].default_value = rough + .16; r.inputs["To Max"].default_value = rough
    fac = n.outputs["Fac"] if "Fac" in n.outputs else n.outputs[0]
    t.links.new(fac, c.inputs[0]); t.links.new(fac, r.inputs["Value"])
    t.links.new(c.outputs[0], b.inputs["Base Color"]); t.links.new(r.outputs[0], b.inputs["Roughness"])
    return m


def make_shell(kind, sides=32):
    outline, wall, primer = SHELLS[kind]
    end = outline[-1][0]
    # Down the outside, over the lip and back up the inside, then the closed bottom.
    ring = [(0, 0), (0, primer), (.0002, primer * 1.02), (0, primer * 1.10)] + outline + [(end, outline[-1][1] - wall)]
    ring += [(y, r - wall) for y, r in reversed(outline[5 if len(outline) > 5 else 3:-1])]
    ring += [(ring[-1][0], 0)]
    inside = len(ring) - 2 - len(outline[5 if len(outline) > 5 else 3:-1])

    bm = bmesh.new()
    loops = []
    for y, r in ring:
        if r == 0: loops.append([bm.verts.new((0, y, 0))])
        else: loops.append([bm.verts.new((r * math.cos(a), y, r * math.sin(a))) for a in (math.tau * i / sides for i in range(sides))])
    for k, (a, b) in enumerate(zip(loops, loops[1:])):
        for i in range(sides):
            j = (i + 1) % sides
            quad = [a[i % len(a)], a[j % len(a)], b[j % len(b)], b[i % len(b)]]
            quad = list(dict.fromkeys(quad))
            f = bm.faces.new(quad); f.smooth = True
            f.material_index = 1 if k < 1 else 2 if k >= inside else 0
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    mesh = bpy.data.meshes.new("shell_" + kind); bm.to_mesh(mesh); bm.free()
    # The 40 mm case is aluminium.
    body = metal("alu", (.62, .60, .55), .30) if kind == "grenadelauncher" else metal("brass", (.80, .50, .16), .20)
    for m in (body, metal("primer", (.62, .52, .36), .28), metal("soot", (.10, .065, .035), .55)):
        mesh.materials.append(m)
    ob = bpy.data.objects.new("shell_" + kind, mesh)
    bpy.context.scene.collection.objects.link(ob)
    mesh.set_sharp_from_angle(angle=math.radians(35))
    return ob


# ---------------------------------------------------------------- export for the game: blender -b -P blender/shells.py -- <folder>

def export(kind, folder, size=256):
    import struct
    import numpy as np
    sides = 20
    ob = make_shell(kind, sides)
    me = ob.data
    name = "shell_" + kind
    # Unrolled: round the case is across the picture, base to mouth to inside is up it.
    uv = me.uv_layers.new(name="UV").data
    lengths, last = [0.0], None
    rings = []
    for v in me.vertices:
        key = (round(v.co.y, 6), round(math.hypot(v.co.x, v.co.z), 6))
        if key != last:
            if last is not None: lengths.append(lengths[-1] + max(math.dist(key, last), .0008))
            last = key
        rings.append(len(lengths) - 1)
    total = lengths[-1]
    for p in me.polygons:
        turn = [math.atan2(me.vertices[me.loops[li].vertex_index].co.z, me.vertices[me.loops[li].vertex_index].co.x) / math.tau % 1 for li in p.loop_indices]
        radius = [math.hypot(me.vertices[me.loops[li].vertex_index].co.x, me.vertices[me.loops[li].vertex_index].co.z) for li in p.loop_indices]
        rim = [t for t, r in zip(turn, radius) if r > 1e-6]
        wraps = max(rim) - min(rim) > .5
        fixed = [t + 1 if wraps and t < .5 else t for t in turn]
        middle = sum(t for t, r in zip(fixed, radius) if r > 1e-6) / len(rim)
        for li, t, r in zip(p.loop_indices, fixed, radius):
            uv[li].uv = ((t if r > 1e-6 else middle) * .96 + .02, .02 + .96 * lengths[rings[me.loops[li].vertex_index]] / total)

    scene = bpy.context.scene
    scene.render.engine = "CYCLES"; scene.cycles.device = "CPU"; scene.cycles.samples = 4
    bpy.ops.object.select_all(action="DESELECT"); ob.select_set(True); bpy.context.view_layer.objects.active = ob

    def bake(socket):
        img = bpy.data.images.new(socket, size, size, alpha=False, float_buffer=True); img.colorspace_settings.name = "Non-Color"
        for m in me.materials:
            t = m.node_tree; b = t.nodes["Principled BSDF"]
            glow = t.nodes.new("ShaderNodeEmission"); t.links.new(b.inputs[socket].links[0].from_socket, glow.inputs["Color"])
            t.links.new(glow.outputs[0], next(n for n in t.nodes if n.type == "OUTPUT_MATERIAL").inputs["Surface"])
            node = t.nodes.new("ShaderNodeTexImage"); node.image = img; t.nodes.active = node
        bpy.ops.object.bake(type="EMIT", margin=6, use_clear=True)
        a = np.empty(size * size * 4, np.float32); img.pixels.foreach_get(a)
        return a.reshape(size, size, 4)

    def save(rgb, end):
        a = np.ones((size, size, 4), np.float32); a[..., :3] = rgb
        img = bpy.data.images.new(end, size, size); img.colorspace_settings.name = "Non-Color"
        img.pixels.foreach_set(a.ravel()); img.filepath_raw = os.path.join(folder, f"{name}_{end}.png"); img.file_format = "PNG"; img.save()

    colour, rough = np.clip(bake("Base Color")[..., :3], 0, 1), bake("Roughness")[..., :1]
    save(np.where(colour <= .0031308, colour * 12.92, 1.055 * np.maximum(colour, 1e-8) ** (1 / 2.4) - .055), "base")
    save(np.concatenate([np.ones_like(rough), rough, np.ones_like(rough)], 2), "mrao")
    save(np.broadcast_to(np.array([.5, .5, 1], np.float32), (size, size, 3)), "normal")

    # The same file format as the guns, with Unity's axes. The middle of the case is the point it spins about.
    half = SHELLS[kind][0][-1][0] / 2
    normals, seen, verts, tris = me.corner_normals, {}, [], []
    for p in me.polygons:
        ids = []
        for li in p.loop_indices:
            c, n, t = me.vertices[me.loops[li].vertex_index].co, normals[li].vector, uv[li].uv
            v = (c.x, c.z, c.y - half, n.x, n.z, n.y, t[0], t[1])
            key = tuple(round(f, 6) for f in v)
            if key not in seen: seen[key] = len(verts); verts.append(v)
            ids.append(seen[key])
        for k in range(1, len(ids) - 1): tris += [ids[0], ids[k + 1], ids[k]]
    out = bytearray(b"HVP1") + struct.pack("<i", 0) + struct.pack("<i", 1) + struct.pack("<i", 5) + b"shell" + struct.pack("<3f", 0, 0, 0)
    out += struct.pack("<i", len(verts)) + b"".join(struct.pack("<8f", *v) for v in verts) + struct.pack("<i", len(tris)) + struct.pack(f"<{len(tris)}i", *tris)
    with open(os.path.join(folder, name + ".hvm"), "wb") as f: f.write(out)
    print(f"SHELL {kind}: {len(verts)} points, {len(tris) // 3} triangles")


if __name__ == "__main__":
    for o in list(bpy.data.objects): bpy.data.objects.remove(o)
    for k in SHELLS: export(k, sys.argv[sys.argv.index("--") + 1])
