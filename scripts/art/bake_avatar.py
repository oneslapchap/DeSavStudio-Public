"""Blender background job for a single deterministic, data-only prototype avatar."""

import json
import math
import random
import runpy
import sys
from pathlib import Path

import bpy


def shape(mesh, kind, seed, style):
    # Keep the center and silhouette close to the matching eye, visor and wing overlays.
    rng = random.Random(seed)
    mood = {"graphic": -1, "stylized": 0, "natural": 1}[style]
    sweep = .65 * rng.uniform(-1, 1) + .35 * mood
    reach = rng.uniform(-1, 1)
    depth = .94 + .12 * rng.uniform(-1, 1) + .12 * mood

    def bend(value, shift):
        # Preserve the outer limits at +/- .5 when varying the taper.
        return value + shift * (1 - 4 * value * value)

    for vertex in mesh.verts:
        x, y, z = vertex.co
        if kind == "ship":
            x = bend(x, .18 * sweep * (2 * y) ** 2)
            y *= .91 + .09 * reach
            z += abs(y) ** 2 * .31 * sweep
        elif kind == "bird":
            x = bend(x, -.12 * sweep * max(0, 2 * y) ** 2)
            y = bend(y, .14 * reach * max(0, -2 * x) ** 2)
        elif kind == "bee":
            x = bend(x, .09 * sweep * max(0, 2 * y) ** 2)
            y = bend(y, .14 * reach * max(0, -2 * x) ** 2)
        elif kind == "leaf":
            y = bend(y, .078 * reach * math.sin(x * 7))
            z += .32 * sweep * y * y
        elif kind == "bot":
            x = bend(x, .26 * sweep * x * max(0, 2 * y) ** 2)
            y *= .93 + .07 * reach
        vertex.co = (x, y, z * depth)


def main(kind, seed, style, destination, detail="0", previous="0", maximum="4"):
    if bpy.app.version[:2] != (4, 5) or not bpy.app.background:
        raise RuntimeError("Run with Blender 4.5 LTS in background mode")
    if kind not in ("ship", "bird", "bee", "leaf", "bot") or style not in ("stylized", "natural", "graphic"):
        raise ValueError("Invalid avatar or art style")
    if not seed.isascii() or not seed.isdecimal() or len(seed) > 10 or int(seed) > 2147483647:
        raise ValueError("Seed must be a nonnegative 32-bit integer")
    levels = ("0", "1", "2", "3", "4")
    if detail not in levels or maximum not in levels or int(detail) > int(maximum):
        raise ValueError("Invalid asset detail")
    if not previous.isascii() or not previous.isdecimal() or len(previous) > 3 or int(previous) > 512:
        raise ValueError("Invalid source triangle count")
    quality = int(detail)
    output = Path(destination)
    if not output.is_absolute():
        raise ValueError("Expected an absolute path for the new mesh file")
    source = runpy.run_path(str(Path(__file__).with_name("sculpt.py")))

    def build(mesh):
        source[kind](mesh, quality)
        shape(mesh, kind, int(seed), style)

    # Older saved games contain the original topology but no detail metadata.
    # Choose the next denser shape inside one Blender process.
    while True:
        bpy.ops.wm.read_factory_settings(use_empty=True)
        budget = 192 if quality == 0 else 384 if quality == 1 else 512
        mesh = source["sculpt"](kind, build, 0, (.5, .5, .5), budget)
        if len(mesh.polygons) > int(previous) or quality == int(maximum):
            break
        quality += 1
    points, faces = source["pack"](mesh)
    data = {"vertices": [n for triple in points for n in triple],
            "indices": [n for triple in faces for n in triple]}
    with output.open("x", encoding="ascii") as stream:
        json.dump(data, stream, separators=(",", ":"))


if __name__ == "__main__":
    main(*sys.argv[sys.argv.index("--") + 1:])
