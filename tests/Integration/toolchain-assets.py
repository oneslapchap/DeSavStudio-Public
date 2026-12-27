#!/usr/bin/env python3
"""Exercise the local asset CLI with the Studio bank and temporary diagnostic files."""
from concurrent.futures import ThreadPoolExecutor
import hashlib
import json
import os
from pathlib import Path
import shutil
import struct
import subprocess
import sys
import tempfile
import unittest
import wave
import zlib

ROOT = Path(__file__).resolve().parents[2]
CLI = ROOT / "scripts/toolchain/assets.py"


def texture():
    def chunk(tag, data):
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data))

    header = struct.pack(">IIBBBBB", 4096, 8, 8, 2, 0, 0, 0)
    rows = (b"\x00" + b"\x21\x45\x67" * 4096) * 8
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header) + chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b"")


def model(external=False, animated=False):
    data = struct.pack("<9f", 0, 0, 0, 1, 0, 0, 0, 1, 0)
    gltf = {"asset": {"version": "2.0"}, "buffers": [{"byteLength": len(data)}],
            "bufferViews": [{"buffer": 0, "byteLength": len(data)}],
            "accessors": [{"bufferView": 0, "componentType": 5126, "count": 3, "type": "VEC3",
                           "min": [0, 0, 0], "max": [1, 1, 0]}],
            "meshes": [{"primitives": [{"attributes": {"POSITION": 0}}]}] * 8,
            "nodes": [{"mesh": index} for index in range(8)], "scenes": [{"nodes": list(range(8))}], "scene": 0}
    if animated:
        times = struct.pack("<21f", *range(21))
        positions = b"".join(struct.pack("<3f", x, 0, 0) for x in range(21))
        for values, kind in ((times, "SCALAR"), (positions, "VEC3")):
            gltf["accessors"].append({"bufferView": len(gltf["bufferViews"]), "componentType": 5126,
                                      "count": 21, "type": kind})
            gltf["bufferViews"].append({"buffer": 0, "byteOffset": len(data), "byteLength": len(values)})
            data += values
        gltf["accessors"][1].update({"min": [0], "max": [20]})
        gltf["buffers"][0]["byteLength"] = len(data)
        gltf["animations"] = [{"samplers": [{"input": 1, "output": 2}],
                               "channels": [{"sampler": 0, "target": {"node": 0, "path": "translation"}}]}]
    if external:
        gltf["images"] = [{"uri": "../external.png"}]
    meta = json.dumps(gltf).encode()
    meta += b" " * (-len(meta) % 4)
    return (struct.pack("<4sIII4s", b"glTF", 2, 28 + len(meta) + len(data), len(meta), b"JSON") +
            meta + struct.pack("<I4s", len(data), b"BIN\0") + data)


def sound(path, rate, peak=0):
    with wave.open(str(path), "wb") as file:
        file.setparams((1, 2, rate, 0, "NONE", ""))
        file.writeframes(struct.pack("<h", peak) + bytes((rate // 10 - 1) * 2))


def asset(name, **fields):
    return {"id": name, "path": name, "reviewed": True,
            "provenance": {"source": "fixture", "creator": "integration test", "license": "test only"}, **fields}


class AssetTools(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.output = self.root / "output"
        self.review = self.root / "review.json"

    def prepare(self, *items):
        self.review.write_text(json.dumps({"schemaVersion": 1, "versionId": "v1", "assets": items}))

    def build(self, *args, bank=False, error=None, **env):
        source = ["--studio-sounds"] if bank else ["--manifest", self.review]
        run = subprocess.run([sys.executable, CLI, *source, "--output", self.output, *args],
                             env={**os.environ, **env}, capture_output=True, text=True, timeout=90)
        self.assertEqual(run.returncode, 1 if error else 0, run.stderr + run.stdout)
        result = json.loads(run.stdout)
        self.assertEqual(result["ok"], error is None)
        if error:
            self.assertIn(error, result["error"])
            return
        lock = json.loads(Path(result["manifest"]).read_text())
        items = {a["id"]: a for a in lock["assets"]}
        self.assertEqual(lock["versions"], [{"versionId": result["versionId"], "assetIds": sorted(items)}])
        self.assertEqual(result["assets"], len(items))
        for row in items.values():
            data = (self.output / row["file"]).read_bytes()
            self.assertEqual(row["digest"], hashlib.sha256(data).hexdigest())
            self.assertEqual(row["bytes"], len(data))
            self.assertTrue(row["operations"])
            for op in row["operations"]:
                self.assertGreaterEqual(op["elapsedMs"], 0)
                self.assertTrue(op["tool"])
        return result, items

    def test_studio_bank(self):
        pins = json.loads((ROOT / "game/shared/sounds/bank.json").read_text())
        result, rows = self.build(bank=True)
        self.assertEqual(result["tools"], ["ffmpeg", "sox"])
        self.assertEqual({name: row["digest"] for name, row in rows.items()}, pins)
        for row in rows.values():
            self.assertIsNone(row["distributionEvidence"])
            info = row["inspection"]
            self.assertEqual(info["action"], "preserved")
            self.assertGreater(info["seconds"], 0)
            for key in ("peakDbfs", "rmsDbfs", "clippingRisk", "silent"):
                self.assertIn(key, info)
        warm, _ = self.build("--verify", bank=True, DESAV_FFMPEG="/nonexistent")
        self.assertEqual(warm["cached"], len(pins))
        self.assertEqual(warm["tools"], [])
        self.assertEqual(warm["runs"], [])
        self.assertEqual(len(result["runs"]), 2 * len(set(pins.values())))

    def test_mixed(self):
        (self.root / "image.png").write_bytes(texture())
        (self.root / "mesh.glb").write_bytes(model())
        sound(self.root / "hi.wav", 96000)
        sound(self.root / "mute.wav", 16000)
        sound(self.root / "clip.wav", 16000, 32767)
        self.prepare(asset("image.png"), asset("image.png", id="alias", distributionEvidence="review-123"),
                     asset("mesh.glb"), asset("hi.wav"), asset("mute.wav"), asset("clip.wav"))
        result, items = self.build()
        self.assertEqual(result["tools"], ["ffmpeg", "gltf-transform", "magick", "sox"])
        self.assertEqual(result["cached"], 1)
        self.assertEqual(items["alias"]["file"], items["image.png"]["file"])
        self.assertEqual(items["alias"]["distributionEvidence"], "review-123")
        self.assertIsNone(items["image.png"]["distributionEvidence"])
        image = items["image.png"]["inspection"]
        self.assertEqual((image["width"], image["height"]), (2048, 4))
        mesh = items["mesh.glb"]["inspection"]
        self.assertEqual((mesh["meshes"], mesh["triangles"], mesh["action"]), (1, 1, "deduplicated"))
        self.assertEqual(mesh["instanceTriangles"], 8)
        self.assertEqual(items["hi.wav"]["inspection"]["sampleRate"], 48000)
        self.assertIn("mute.wav: silent", result["warnings"])
        self.assertIn("clip.wav: clippingRisk", result["warnings"])
        self.assertEqual(self.build("--verify")[0]["cached"], len(items))

    def test_animation(self):
        (self.root / "moving.glb").write_bytes(model(animated=True))
        self.prepare(asset("moving.glb"))
        result, rows = self.build()
        self.assertIn("resample-animations", [op["operation"] for op in result["runs"]])
        info = rows["moving.glb"]["inspection"]
        self.assertEqual(info["channelsPerAnimation"], [1])
        self.assertEqual(info["sourceKeyframes"], 21)
        self.assertLess(info["keyframes"], 21)
        self.assertEqual(info["action"], "resampled")

    def test_resume_and_retry(self):
        sound(self.root / "first.wav", 44100)
        (self.root / "last.png").write_bytes(texture())
        self.prepare(asset("first.wav"), asset("last.png"))
        wrapper = self.root / "transient"
        binary = os.getenv("DESAV_MAGICK") or shutil.which("magick")
        wrapper.write_text(f"""#!{sys.executable}
import os, sys
from pathlib import Path
flag = Path("once")
if not flag.exists():
    flag.touch()
    sys.exit(77)
os.execv({binary!r}, [{binary!r}, *sys.argv[1:]])
""")
        wrapper.chmod(0o700)
        self.build("--retries", "0", DESAV_MAGICK=str(wrapper), error="failed after 1 attempt")
        self.assertFalse((self.output / "versions/v1.json").exists())
        result, rows = self.build(DESAV_MAGICK=str(wrapper))
        self.assertEqual((result["cached"], result["tools"]), (1, ["magick"]))
        operations = rows["last.png"]["operations"]
        self.assertEqual([(op["attempt"], op["exitCode"]) for op in operations[:2]], [(1, 77), (2, 0)])

    def test_parallel_publication(self):
        sound(self.root / "sample.wav", 48000)
        self.prepare(asset("sample.wav"))
        with ThreadPoolExecutor(max_workers=2) as pool:
            first, second = [job.result() for job in [pool.submit(self.build), pool.submit(self.build)]]
        self.assertEqual(first[1], second[1])
        self.assertEqual(first[1], self.build("--verify")[1])
        self.assertEqual(len(list((self.output / "files").iterdir())), 1)

    def test_lock_and_corruption(self):
        sound(self.root / "test.wav", 16000)
        self.prepare(asset("test.wav"))
        self.build("--verify", error="No saved")
        result, rows = self.build()
        lock = Path(result["manifest"])
        original = lock.read_bytes()
        self.prepare(asset("test.wav", distributionEvidence="changed"))
        self.build(error="Version already bound")
        self.assertEqual(lock.read_bytes(), original)
        self.prepare(asset("test.wav"))
        (self.output / rows["test.wav"]["file"]).write_bytes(b"damaged")
        self.build("--verify", error="differ")
        self.build(error="differ")

    def test_reject_unreviewed_external_or_linked(self):
        target = self.root / "test.glb"
        target.write_bytes(model(external=True))
        (self.root / "link.glb").symlink_to(target)
        for item, error in [
            (asset("test.glb", reviewed=False), "local review"),
            (asset("test.glb", distributionEvidence=" "), "evidence"),
            (asset("test.glb", sha256="0" * 64), "pin mismatch"),
            (asset("test.glb"), "embed all"),
            (asset("link.glb"), "Linked"),
            (asset("test.glb", path="../outside.glb"), "traverse"),
            (asset("test.glb", path="https://invalid.invalid/asset.glb"), "relative"),
        ]:
            with self.subTest(error=error):
                self.prepare(item)
                self.build(error=error, DESAV_GLTF_TRANSFORM="/nonexistent")
        self.assertFalse((self.output / "versions/v1.json").exists())


if __name__ == "__main__":
    unittest.main()
