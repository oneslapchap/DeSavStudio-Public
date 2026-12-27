#!/usr/bin/env python3
"""Build a versioned DeSav asset snapshot from reviewed local inputs."""
import argparse
import hashlib
import json
import math
import os
from pathlib import Path
import re
import shutil
import signal
import struct
import subprocess
import tempfile
import time

HERE = Path(__file__).resolve().parent
SOUNDS = HERE.parents[1] / "game/shared/sounds"
MAX_BYTES = 100 * 1024 * 1024
RECIPE = "desav-assets-1"
IMAGES = {".png": "png", ".jpg": "jpeg", ".jpeg": "jpeg", ".webp": "webp"}
AUDIO = {".ogg": "ogg", ".wav": "wav", ".flac": "flac"}


def require(condition, message):
    if not condition:
        raise ValueError(message)


def digest(data):
    return hashlib.sha256(data).hexdigest()


def encode(data):
    return json.dumps(data, sort_keys=True, allow_nan=False, indent=2).encode() + b"\n"


def read(path, limit=MAX_BYTES):
    require(not path.is_symlink() and path.is_file(), f"Expected a regular file: {path.name}")
    with path.open("rb") as stream:
        data = stream.read(limit + 1)
    require(0 < len(data) <= limit, f"Empty or oversized file: {path.name}")
    return data


def write(path, data):
    require(not path.is_symlink(), "Refusing a linked output")
    with tempfile.NamedTemporaryFile(dir=path.parent) as stream:
        stream.write(data)
        stream.flush()
        os.fsync(stream.fileno())
        # Publish only complete data. Concurrent builders re-read the winner.
        try:
            os.link(stream.name, path)
        except FileExistsError:
            pass


def unique(pairs):
    result = dict(pairs)
    require(len(pairs) == len(result), "Duplicate JSON property")
    return result


def decode(raw):
    def invalid_number(token):
        raise ValueError(f"Invalid JSON number: {token}")
    return json.loads(raw, object_pairs_hook=unique, parse_constant=invalid_number)


def identifier(name):
    require(isinstance(name, str) and name not in (".", "..") and
            re.fullmatch(r"[a-zA-Z0-9._-]{1,120}", name), "Invalid asset or version ID")
    return name


def reviewed_source(root, relative):
    require(isinstance(relative, str) and relative and ":" not in relative and "\\" not in relative and
            not Path(relative).is_absolute(), "Expected a relative input path")
    path = root
    for part in relative.split("/"):
        require(part not in ("", ".", ".."), "Input path cannot traverse directories")
        path = path / part
        require(not path.is_symlink(), "Linked inputs are unsupported")
    require(path.resolve().is_relative_to(root), "Input outside review directory")
    return path


def studio_manifest():
    require(SOUNDS.resolve() == SOUNDS, "Refusing linked Studio sound directory")
    raw = read(SOUNDS / "bank.json", 16384)
    pins = decode(raw)
    require(isinstance(pins, dict) and 1 <= len(pins) <= 64, "Invalid Studio bank")
    assets = []
    for name, pin in pins.items():
        require(re.fullmatch(r"[a-z0-9][a-z0-9_-]{0,62}\.ogg", name) and
                isinstance(pin, str) and re.fullmatch("[0-9a-f]{64}", pin), "Invalid Studio sound pin")
        assets.append({"id": name, "path": name, "sha256": pin, "reviewed": True,
                       "provenance": {"source": "game/shared/sounds/bank.json",
                                      "creator": "DeSav Studio", "license": "Approved local Studio sound bank"}})
    return {"schemaVersion": 1, "versionId": "studio-sounds-" + digest(raw)[:20], "assets": assets}


def validate(manifest):
    require(isinstance(manifest, dict) and type(manifest.get("schemaVersion")) is int and manifest["schemaVersion"] == 1, "Expected schemaVersion 1")
    identifier(manifest["versionId"])
    items = manifest["assets"]
    require(isinstance(items, list) and 1 <= len(items) <= 256, "Supply 1–256 assets")
    ids = set()
    for item in items:
        require(isinstance(item, dict) and item.get("reviewed") is True, "Each source needs a completed local review")
        key = identifier(item["id"])
        require(key not in ids, "Duplicate asset ID")
        ids.add(key)
        source = item["provenance"]
        require(isinstance(source, dict) and set(source) <= {"creator", "source", "license", "attribution"},
                f"Invalid provenance for {key}")
        fields = [source["source"], source["creator"], source["license"]]
        for extra in (source.get("attribution"), item.get("distributionEvidence")):
            if extra is not None:
                fields.append(extra)
        require(all(isinstance(value, str) and value.strip() and len(value.encode("utf-16-le")) <= 8000
                    for value in fields), f"Invalid provenance or review evidence for {key}")


class Tools:
    def __init__(self, work, retries):
        self.work = work
        self.retries = retries
        self.operations = []

    def run(self, tool, operation, *args):
        override = os.getenv("DESAV_" + tool.upper().replace("-", "_"))
        pinned = HERE / "node_modules/.bin/gltf-transform"
        executable = override or (str(pinned) if tool == "gltf-transform" and pinned.is_file() else shutil.which(tool))
        require(executable and Path(executable).is_absolute() and Path(executable).is_file() and os.access(executable, os.X_OK),
                f"{tool} requires an executable on PATH or an absolute override")
        env = {"PATH": os.environ.get("PATH", os.defpath), "LANG": "C", "LC_ALL": "C",
               "HOME": str(self.work), "TMPDIR": str(self.work), "NO_UPDATE_NOTIFIER": "1",
               "CI": "1", "NO_COLOR": "1", "MAGICK_THREAD_LIMIT": "2"}
        for attempt in range(1, self.retries + 2):
            start = time.monotonic()
            with tempfile.TemporaryFile(dir=self.work) as log:
                process = subprocess.Popen([executable, *args], cwd=self.work, stdin=subprocess.DEVNULL,
                                           stdout=log, stderr=subprocess.STDOUT, env=env, start_new_session=True)
                try:
                    code = process.wait(timeout=60)
                except subprocess.TimeoutExpired:
                    os.killpg(process.pid, signal.SIGKILL)
                    process.wait()
                    code = -1
                self.operations.append({"tool": tool, "operation": operation, "attempt": attempt,
                                        "elapsedMs": round((time.monotonic() - start) * 1000), "exitCode": code})
                if code == 0:
                    require(log.tell() <= 2 * 1024 * 1024, f"{tool} produced an excessive report")
                    log.seek(0)
                    return log.read().decode(errors="replace")
        raise ValueError(f"{tool} {operation} failed after {attempt} attempt(s)")


def image(tools, path, source):
    kind = IMAGES[path.suffix]
    magic = {"png": b"\x89PNG\r\n\x1a\n", "jpeg": b"\xff\xd8\xff", "webp": b"RIFF"}[kind]
    require(source.startswith(magic) and (kind != "webp" or source[8:12] == b"WEBP"), "Invalid image signature")
    limits = ("-limit", "memory", "256MiB", "-limit", "map", "512MiB", "-limit", "disk", "0",
              "-limit", "width", "16384", "-limit", "height", "16384", "-limit", "list-length", "2")
    name = kind + ":" + path.name
    target = tools.work / "texture.png"
    tools.run("magick", "optimize-texture", *limits, name, "-auto-orient", "-colorspace", "sRGB",
              "-resize", "2048x2048>", "-strip", "-define", "png:compression-level=9", "png:" + target.name)
    info = tools.run("magick", "inspect-texture", "identify", *limits, "-format", "%m %w %h %z", "png:" + target.name)
    fmt, width, height, depth = info.split()
    require(fmt == "PNG" and 0 < int(width) <= 2048 and 0 < int(height) <= 2048, "Unexpected output texture")
    return target, {"width": int(width), "height": int(height), "bits": int(depth), "action": "texture-png"}


def measure_audio(tools, path):
    info = tools.run("sox", "inspect-audio", "--i", path.name)
    fields = dict(re.findall(r"^(Channels|Sample Rate|Sample Encoding)\s*:\s*([^\n]+)", info, re.M))
    channels, rate = int(fields["Channels"]), int(fields["Sample Rate"])
    require(channels in (1, 2) and 8000 <= rate <= 192000, "Expected mono or stereo audio at 8–192 kHz")
    if path.suffix == ".ogg":
        require(fields["Sample Encoding"].strip() == "Vorbis", "Godot clips must be Ogg Vorbis")
    report = tools.run("ffmpeg", "measure-levels", "-hide_banner", "-nostdin", "-nostats", "-xerror",
                       "-protocol_whitelist", "file", "-f", AUDIO[path.suffix], "-i", path.name,
                       "-map", "0:a:0", "-af", "astats=measure_perchannel=none:measure_overall="
                       "Peak_level+RMS_level+Number_of_samples+Number_of_NaNs+Number_of_Infs", "-f", "null", "-")
    stats = dict(re.findall(r"^\[Parsed_astats_[^\]]+\] ([^:\n]+): (\S+)", report, re.M))
    samples = int(stats["Number of samples"])
    require(samples > 0 and not any(float(stats.get("Number of " + label, 0)) for label in ("NaNs", "Infs")),
            "Invalid audio samples")
    peak, rms = float(stats["Peak level dB"]), float(stats["RMS level dB"])
    silent = peak <= -90.0
    return {"channels": channels, "sampleRate": rate, "seconds": round(samples / rate, 6),
            "peakDbfs": round(peak, 3) if math.isfinite(peak) else None,
            "rmsDbfs": round(rms, 3) if math.isfinite(rms) else None,
            "clippingRisk": peak >= -0.01, "silent": silent}


def audio(tools, path, source):
    if path.suffix == ".ogg":
        require(len(source) >= 58 and source[:6] == b"OggS\x00\x02" and source[26] and source[27] == 30 and
                len(source) >= 27 + source[26] + 30 and source.startswith(b"\x01vorbis", 27 + source[26]), "Invalid Vorbis header")
    elif path.suffix == ".wav":
        require(source[:4] == b"RIFF" and source[8:12] == b"WAVE", "Invalid WAV header")
    else:
        require(source.startswith(b"fLaC"), "Invalid FLAC header")
    metrics = measure_audio(tools, path)
    if path.suffix == ".ogg" or path.suffix == ".wav" and metrics["sampleRate"] <= 48000:
        return path, {**metrics, "action": "preserved"}
    target = tools.work / "sound.wav"
    rate = min(metrics["sampleRate"], 48000)
    tools.run("sox", "prepare-pcm", "-R", path.name, "-b", "16", target.name, "rate", "-v", str(rate))
    inspected = measure_audio(tools, target)
    require(inspected["sampleRate"] == rate and inspected["channels"] == metrics["channels"] and
            abs(inspected["seconds"] - metrics["seconds"]) < 0.02, "Audio conversion changed the channel layout or duration")
    return target, {**inspected, "action": "pcm16"}


def inspect_glb(raw):
    require(len(raw) >= 28 and struct.unpack_from("<4sII", raw) == (b"glTF", 2, len(raw)), "Invalid GLB header")
    size, tag = struct.unpack_from("<I4s", raw, 12)
    end = 20 + size
    require(tag == b"JSON" and size % 4 == 0 and size <= 8 * 1024 * 1024 and end + 8 <= len(raw),
            "Expected GLB JSON and binary chunks")
    length, binary = struct.unpack_from("<I4s", raw, end)
    require(binary == b"BIN\0" and length % 4 == 0 and end + 8 + length == len(raw), "Malformed GLB data")
    model = decode(raw[20:end])
    pending = [model]
    while pending:
        node = pending.pop()
        if isinstance(node, dict):
            require("uri" not in node, "GLB must embed all buffers and textures")
            pending.extend(node.values())
        elif isinstance(node, list):
            pending.extend(node)
    require(model["asset"]["version"] == "2.0" and len(model["buffers"]) == 1 and
            0 <= length - model["buffers"][0]["byteLength"] <= 3, "Invalid GLB buffer")
    for view in model["bufferViews"]:
        offset = view.get("byteOffset", 0)
        require(view["buffer"] == 0 and 0 <= offset < offset + view["byteLength"] <= length, "Outside GLB buffer")

    def accessor(index):
        require(type(index) is int and 0 <= index < len(model["accessors"]), "Invalid GLB accessor")
        count = model["accessors"][index]["count"]
        require(type(count) is int and count > 0, "Invalid GLB accessor count")
        return count

    animations = model.get("animations", [])
    channels = []
    keyframes = 0
    for animation in animations:
        samplers = animation["samplers"]
        require(samplers and animation["channels"], "Empty animation")
        for channel in animation["channels"]:
            index = channel["sampler"]
            require(type(index) is int and 0 <= index < len(samplers), "Invalid animation sampler")
            keyframes += accessor(samplers[index]["input"])
            accessor(samplers[index]["output"])
        channels.append(len(animation["channels"]))

    vertices = 0
    triangles = 0
    mesh_sizes = []
    for mesh in model["meshes"]:
        start = triangles
        for primitive in mesh["primitives"]:
            positions = accessor(primitive["attributes"]["POSITION"])
            vertices += positions
            if primitive.get("mode", 4) == 4:
                count = accessor(primitive["indices"]) if "indices" in primitive else positions
                require(count % 3 == 0, "Invalid triangle list")
                triangles += count // 3
        mesh_sizes.append(triangles - start)
    require(vertices > 0, "No mesh vertices in GLB")
    # Mesh deduplication can lower stored counts. Node instances must retain the same geometry.
    instances = 0
    for node in model.get("nodes", []):
        if "mesh" in node:
            index = node["mesh"]
            require(type(index) is int and 0 <= index < len(mesh_sizes), "Invalid mesh reference")
            instances += mesh_sizes[index]
    return {"meshes": len(model["meshes"]), "vertices": vertices, "triangles": triangles,
            "instanceTriangles": instances, "extensions": sorted(model.get("extensionsUsed", [])),
            "animations": len(animations), "channelsPerAnimation": channels, "keyframes": keyframes}


def geometry(tools, path, source):
    before = inspect_glb(source)
    target = tools.work / "model.glb"
    tools.run("gltf-transform", "deduplicate-meshes", "dedup", path.name, target.name)
    if before["animations"]:
        animated = tools.work / "animated.glb"
        tools.run("gltf-transform", "resample-animations", "resample", target.name, animated.name,
                  "--tolerance", "0.000001")
        target = animated
    optimized = read(target)
    result = inspect_glb(optimized)
    require(result["triangles"] <= before["triangles"] and (result["triangles"] or not before["triangles"]) and
            result["instanceTriangles"] == before["instanceTriangles"], "Unexpected GLB topology")
    require(result["channelsPerAnimation"] == before["channelsPerAnimation"] and
            result["keyframes"] <= before["keyframes"], "Unexpected change to GLB animation channels")
    action = "resampled" if result["keyframes"] < before["keyframes"] else "deduplicated"
    if len(optimized) >= len(source) or result["extensions"] != before["extensions"]:
        target, result = path, before
    tools.run("gltf-transform", "inspect-model", "inspect", target.name)
    return target, {**result, "sourceKeyframes": before["keyframes"], "action": "preserved" if target == path else action}


def artifact_path(record):
    ext = record["extension"]
    require(ext in (".png", ".wav", ".ogg", ".glb") and re.fullmatch("[0-9a-f]{64}", record["digest"]),
            "Invalid asset cache metadata")
    return "files/" + record["digest"] + ext


def verify_file(root, record):
    path = artifact_path(record)
    require(record["file"] == path, "Unexpected artifact location")
    data = read(root / path)
    require(len(data) == record["bytes"] and digest(data) == record["digest"], "Asset bytes differ from their lock")


def process(root, path, source, options, runs):
    suffix = path.suffix.lower()
    transform = image if suffix in IMAGES else audio if suffix in AUDIO else geometry
    require(suffix in IMAGES or suffix in AUDIO or suffix == ".glb", f"Unsupported file type: {suffix}")
    source_digest = digest(source)
    key = digest(encode([RECIPE, suffix, source_digest]))
    cache = root / "cache" / (key + ".json")

    def cached_result():
        record = decode(read(cache, 1024 * 1024))
        require(set(record) == {"sourceDigest", "sourceBytes", "digest", "bytes", "extension",
                                "file", "inspection", "operations"}, "Invalid cache entry")
        require(record["sourceDigest"] == source_digest and record["sourceBytes"] == len(source), "Wrong cached input")
        expected = ".png" if suffix in IMAGES else ".wav" if suffix == ".flac" else suffix
        require(record["extension"] == expected, "Unexpected cached file type")
        require(isinstance(record["inspection"], dict) and record["operations"], "Missing inspection data")
        if suffix == ".ogg" or record["inspection"].get("action") == "preserved":
            require(record["digest"] == source_digest, "Preserved cache entry changed the original bytes")
        verify_file(root, record)
        return record

    if cache.exists():
        return cached_result(), True
    require(not options.verify, "No saved optimization for this source")
    with tempfile.TemporaryDirectory(dir=root) as work:
        tools = Tools(Path(work), options.retries)
        staged = tools.work / ("source" + suffix)
        staged.write_bytes(source)
        try:
            target, inspection = transform(tools, staged, source)
        finally:
            runs.extend(tools.operations)
        data = read(target)
        record = {"sourceDigest": source_digest, "sourceBytes": len(source), "digest": digest(data),
                  "bytes": len(data), "extension": target.suffix, "inspection": inspection,
                  "operations": tools.operations}
        record["file"] = artifact_path(record)
        output = root / record["file"]
        if not output.exists():
            write(output, data)
        verify_file(root, record)
        write(cache, encode(record))
        return cached_result(), False


def pipeline(options, runs):
    start = time.monotonic()
    if options.studio_sounds:
        manifest = studio_manifest()
        sources = SOUNDS
    else:
        manifest = decode(read(options.manifest, 8 * 1024 * 1024))
        sources = options.manifest.parent.resolve()
    validate(manifest)
    version = manifest["versionId"]
    require(not options.output.is_symlink(), "Refusing linked output directory")
    root = options.output.resolve()
    require(root != sources and not sources.is_relative_to(root), "Use a separate asset cache")
    for folder in ("files", "cache", "versions"):
        directory = root / folder
        require(not directory.is_symlink(), "Refusing linked cache subdirectory")
        if not options.verify:
            directory.mkdir(parents=True, exist_ok=True)
    lock = root / "versions" / (version + ".json")
    assets, warnings = [], []
    hits = 0
    remaining = 12 * 1024 * 1024 if options.studio_sounds else 1024 * 1024 * 1024
    for item in sorted(manifest["assets"], key=lambda entry: entry["id"]):
        key = item["id"]
        path = reviewed_source(sources, item["path"])
        require(not path.resolve().is_relative_to(root), "Source inside asset cache")
        source = read(path, min(remaining, 4 * 1024 * 1024 if options.studio_sounds else MAX_BYTES))
        remaining -= len(source)
        if "sha256" in item:
            require(item["sha256"] == digest(source), f"Source pin mismatch for {key}")
        result, cached = process(root, path, source, options, runs)
        hits += cached
        for issue in ("clippingRisk", "silent"):
            if result["inspection"].get(issue):
                warnings.append(f"{key}: {issue}")
        assets.append({"id": key, "reviewed": True, "provenance": item["provenance"], "archived": False,
                       "distributionEvidence": item.get("distributionEvidence"), **result})
    snapshot = {"schemaVersion": 1, "recipe": RECIPE, "assets": assets,
                "versions": [{"versionId": version, "assetIds": [item["id"] for item in assets]}]}
    if not options.verify and not lock.exists():
        write(lock, encode(snapshot))
    require(decode(read(lock, 16 * 1024 * 1024)) == snapshot, "Version already bound to different assets or provenance")
    return {"ok": True, "manifest": str(lock), "versionId": version, "assets": len(assets), "cached": hits,
            "tools": sorted({op["tool"] for op in runs}), "runs": runs, "warnings": warnings,
            "elapsedMs": round((time.monotonic() - start) * 1000)}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    source = parser.add_mutually_exclusive_group(required=True)
    source.add_argument("--manifest", type=Path, help="Local asset review JSON")
    source.add_argument("--studio-sounds", action="store_true", help="Inspect Studio's SHA-256 pinned Vorbis bank")
    parser.add_argument("--output", type=Path, required=True, help="Asset cache directory")
    parser.add_argument("--retries", type=int, choices=(0, 1), default=1)
    parser.add_argument("--verify", action="store_true", help="Check all input pins, artifact bytes and version lock offline")
    options = parser.parse_args()
    runs = []
    try:
        print(json.dumps(pipeline(options, runs)))
    except (ValueError, KeyError, TypeError, IndexError, AttributeError, OSError, OverflowError, RecursionError, struct.error) as error:
        print(json.dumps({"ok": False, "error": str(error), "runs": runs}))
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
