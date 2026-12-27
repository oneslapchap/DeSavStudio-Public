"""Build DeSav's five hero shells in Blender, looking down the +Z side."""

import math
import sys
from pathlib import Path

import bpy
import bmesh


def loft(mesh, rings, bevel=0, segments=1, radial_caps=False):
    """Bridge hand-drawn cross sections. Dimensions are thousandths of a unit."""
    rows = [[mesh.verts.new(tuple(x / 1000 for x in point)) for point in ring] for ring in rings]
    caps = (mesh.faces.new(rows[0][::-1]), mesh.faces.new(rows[-1]))
    for left, right in zip(rows, rows[1:]):
        assert len(left) == len(right)
        for i in range(len(left)):
            mesh.faces.new((left[i - 1], left[i], right[i], right[i - 1]))
    if radial_caps:
        # Dense elliptical end caps have narrow edges that can become collinear
        # at millimetre precision. Fan them from their center instead.
        bmesh.ops.poke(mesh, faces=list(caps))
    if bevel:
        bmesh.ops.recalc_face_normals(mesh, faces=list(mesh.faces))
        bmesh.ops.bevel(mesh, geom=[e for cap in caps for e in cap.edges],
                        offset=bevel / 1000, segments=segments, affect="EDGES")


def fuselage(mesh, sections, sides=8):
    profile = [(math.sin(i * math.tau / sides), math.cos(i * math.tau / sides)) for i in range(sides)]
    loft(mesh, [[(x, y + ry * a, z + rz * b) for a, b in profile] for x, y, z, ry, rz in sections],
         radial_caps=sides >= 20)


def plate(mesh, outline, bottom, top, bevel=0, quality=0):
    loft(mesh, [[(x, y, z) for x, y in outline] for z in (bottom, top)], bevel, 1 + quality)


def ship(mesh, quality=0):
    # Split engines and cranked gull wings folded around a dart-like central spine.
    fuselage(mesh, [(-353, 0, 0, 125, 108), (-133, 0, 0, 196, 189), (125, 0, 4, 161, 185),
                    (398, 0, -6, 73, 87), (500, 0, 0, 17, 25)], sides=8 + 4 * quality)
    for side in (-1, 1):
        loft(mesh, [[(x + dx * width, side * y, z + dz * thick)
                     for dx, dz in ((-1, 0), (-.5, 1), (.6, .8), (1, 0), (.3, -.9), (-.6, -.8))]
                    for y, x, z, width, thick in ((65, 17, -8, 290, 112), (301, -196, -44, 178, 45),
                                                 (500, -419, 55, 81, 31))])
        fuselage(mesh, [(-456, 214 * side, 0, 70, 75), (-157, 184 * side, 33, 54, 72)], sides=6 + 2 * quality)


def bird(mesh, quality=0):
    # A swept crest, a deep chest and two trailing tail feathers.
    fuselage(mesh, [(-352, -26, -14, 111, 92), (-183, -89, 0, 293, 206),
                    (78, -46, 0, 427, 310), (293, 39, 3, 340, 244), (462, 56, 2, 170, 125)], sides=8 + 4 * quality)
    quality = min(quality, 3)
    plate(mesh, [(-158, 48), (-500, 131), (-427, -69), (-175, -188)], -78, 71, 37, quality)
    plate(mesh, [(-205, -120), (-487, -202), (-359, -354), (-91, -253)], -59, 38, 22, quality)
    plate(mesh, [(298, 307), (38, 499), (-155, 453), (55, 222)], -66, 104, 35, quality)


def bee(mesh, quality=0):
    # Pinched waist, curved tail, a round face and two bent antennae.
    fuselage(mesh, [(-500, -148, 0, 17, 29), (-371, -78, 0, 235, 188),
                    (-206, -49, 0, 371, 288), (24, -23, 0, 267, 248),
                    (214, -36, 0, 377, 321), (417, 9, 0, 257, 230), (500, 9, 0, 99, 103)], sides=8 + 4 * quality)
    for side in (-1, 1):
        plate(mesh, [(214 + side * x, y) for x, y in
                     ((30, 238), (63, 425), (163, 500), (209, 458),
                      (177, 402), (118, 394), (83, 242))], -25, 30)


def leaf(mesh, quality=0):
    # Cupped, asymmetric lobes straddling a high folded midrib.
    rings = []
    for x, left, right, rib, curl in (
            (-500, 25, 24, 19, -20), (-368, 34, 30, 68, 0), (-250, 365, 252, 143, 59),
            (-153, 318, 452, 167, -34), (-50, 500, 384, 171, -65), (65, 394, 500, 155, 17),
            (146, 440, 363, 124, 52), (300, 225, 287, 85, 23), (499, 12, 12, 30, -5)):
        rings.append([(x, y, z) for y, z in ((0, rib), (left * .58, 18), (left, curl),
                      (left * .52, -78), (0, rib - 107), (-right * .53, -92),
                      (-right, -curl * .65), (-right * .6, 5))])
    if quality:
        # Interpolate intermediate cross sections to soften changes in the lobes.
        curved = []
        for i, (start, end) in enumerate(zip(rings, rings[1:])):
            curved.append(start)
            before, after = rings[max(0, i - 1)], rings[min(i + 2, len(rings) - 1)]
            # Concentrate the extra samples on the sharpest lobe transitions.
            steps = min(quality, 2)
            if (quality >= 3 and i in (1, 3, 5)) or (quality == 4 and i in (2, 4)):
                steps += 1
            for step in range(1, steps + 1):
                t = step / (steps + 1)
                ring = []
                for p, a, b, q in zip(before, start, end, after):
                    point = tuple(max(-500, min(500, .5 * (
                        2 * v + (-u + w) * t + (2 * u - 5 * v + 4 * w - x) * t * t
                        + (-u + 3 * v - 3 * w + x) * t ** 3)))
                        for u, v, w, x in zip(p, a, b, q))
                    ring.append(point)
                curved.append(ring)
        rings = [*curved, rings[-1]]
    loft(mesh, rings)


def bot(mesh, quality=0):
    # Chamfered ceramic shell with a raised chin shield and paired receiver fins.
    plate(mesh, [(-411, -172), (-302, -358), (302, -358), (411, -172),
                 (411, 196), (294, 383), (-294, 383), (-411, 196)], -231, 245, 82, quality if quality < 3 else quality - 1)
    plate(mesh, [(-263, -245), (-150, -469), (150, -469), (263, -245)], -85, 174, 53, min(quality, 3))
    for side in (-1, 1):
        plate(mesh, [(side * x, y) for x, y in ((313, -167), (476, -131), (500, 174),
                                                 (419, 163), (395, 487), (265, 333))], -96, 95, 31, min(quality, 3))


def sculpt(name, build, x, color, max_triangles=192):
    bm = bmesh.new()
    build(bm)
    bmesh.ops.recalc_face_normals(bm, faces=list(bm.faces))
    bmesh.ops.triangulate(bm, faces=list(bm.faces), quad_method="FIXED", ngon_method="EAR_CLIP")
    if not all(e.is_contiguous for e in bm.edges) or bm.calc_volume(signed=True) <= 0:
        raise ValueError(f"{name}: inconsistent or open surface")
    mesh = bpy.data.meshes.new(name)
    bm.to_mesh(mesh)
    bm.free()
    if mesh.validate(verbose=True) or not 1 <= len(mesh.polygons) <= max_triangles:
        raise ValueError(f"{name}: invalid mesh or triangle budget exceeded ({len(mesh.polygons)})")
    mesh.update()
    obj = bpy.data.objects.new(name, mesh)
    bpy.context.collection.objects.link(obj)
    obj.location.x = x
    paint = bpy.data.materials.new(name)
    paint.diffuse_color = (*color, 1)
    mesh.materials.append(paint)
    return mesh


def pack(mesh):
    # Canonical ordering makes the text stable across repeated Blender runs.
    coords = [tuple(round(c * 1000) for c in point.co) for point in mesh.vertices]
    ordered = sorted(set(coords))
    if len(ordered) != len(coords) or max(abs(c) for p in ordered for c in p) > 500:
        raise ValueError(f"{mesh.name}: collapsed or out-of-bounds vertices")
    index = {point: i for i, point in enumerate(ordered)}
    faces = []
    for poly in mesh.polygons:
        # Blender faces are counterclockwise. Godot expects clockwise winding.
        face = tuple(index[coords[i]] for i in reversed(poly.vertices))
        faces.append(min(face, face[1:] + face[:1], face[2:] + face[:2]))
    print(f"{mesh.name}: {len(ordered)} points, {len(faces)} triangles")
    return ordered, sorted(faces)


def rows(values):
    flat = [str(n) for triple in values for n in triple]
    return "\n".join("\t\t\t" + ",".join(flat[i:i + 24]) + "," for i in range(0, len(flat), 24))


HEADER = """# Generated by scripts/art/sculpt.py in Blender 4.5 LTS. Use scripts/art/sculpt.sh to rebuild.
extends RefCounted

# Quantized XYZ points followed by clockwise triangle indices. Single surface per hero.
const _DATA := {
"""

FACTORY = """}

static func make(kind: String) -> ArrayMesh:
	if not _DATA.has(kind):
		return null
	return using_data(_DATA[kind][0], _DATA[kind][1])

# The Studio checks the custom mesh before it can enter a game manifest.
static func using_data(xyz: Array, triangles: Array) -> ArrayMesh:
	var points := PackedVector3Array()
	for i in range(0, xyz.size(), 3):
		points.append(Vector3(xyz[i], xyz[i + 1], xyz[i + 2]) * 0.001)
	var vertices := PackedVector3Array()
	var normals := PackedVector3Array()
	for i in range(0, triangles.size(), 3):
		var a := points[triangles[i]]
		var b := points[triangles[i + 1]]
		var c := points[triangles[i + 2]]
		var normal := (c - a).cross(b - a).normalized()
		vertices.append(a)
		vertices.append(b)
		vertices.append(c)
		for corner in 3:
			normals.append(normal)
	var arrays := []
	arrays.resize(Mesh.ARRAY_MAX)
	arrays[Mesh.ARRAY_VERTEX] = vertices
	arrays[Mesh.ARRAY_NORMAL] = normals
	var mesh := ArrayMesh.new()
	mesh.add_surface_from_arrays(Mesh.PRIMITIVE_TRIANGLES, arrays)
	return mesh
"""


def main(output, scene=None):
    if bpy.app.version[:2] != (4, 5) or not bpy.app.background:
        raise RuntimeError("Run with Blender 4.5 LTS in background mode")
    bpy.ops.wm.read_factory_settings(use_empty=True)
    text = HEADER
    for i, (build, paint) in enumerate(((ship, (.07, .58, .88)), (bird, (.91, .21, .11)),
                                       (bee, (1, .58, .02)), (leaf, (.19, .75, .32)), (bot, (.47, .28, .96)))):
        name = build.__name__
        xyz, triangles = pack(sculpt(name, build, (i - 2) * 1.38, paint))
        text += f'\t"{name}": [[\n{rows(xyz)}\n\t\t], [\n{rows(triangles)}\n\t\t]],\n'
    if scene:
        bpy.ops.wm.save_as_mainfile(filepath=scene)
    Path(output).write_text(text + FACTORY, encoding="utf-8")


if __name__ == "__main__":
    main(*sys.argv[sys.argv.index("--") + 1:])
