#!/usr/bin/env python3
"""Build a reproducible local Lantern Orchard source candidate."""
import argparse
import hashlib
import json
import re
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo

ROOT = Path(__file__).resolve().parents[2]
CANDIDATE = ROOT / "release" / "lantern-orchard"
SOURCE = (
    "project.godot", "export_presets.cfg", "orchard.tscn", "orchard.gd", "orchard_round.gd",
    "orchard_spec.gd", "orchard_view.gd", "mobile/lantern-orchard.json",
    "shared/arcade.gd", "shared/mobile_fit.gd", "shared/game_sound.gd", "shared/sounds/bank.json",
)
FIXTURES = ("tests/visual/orchard_capture.gd", "tests/visual/orchard_replay.json")
MEDIA = ("in-flight.png", "won.png", "gameplay.mp4")
REVIEW = (
    "README.md", "candidate.json", "rights.json", "maintenance/README.md",
    "maintenance/feedback-fixture.json", "maintenance/triage.py",
    "media/README.md", "media/desktop-paused.png", "media/desktop-won.png", "media/capture.json",
    "privacy/README.md", "privacy/analytics-fixture.json", "store-copy/README.md",
    "store-copy/en.md", "store-copy/lt.md", "store-copy/orchard-label-fit.gd",
    *(f"media/{name}" for name in MEDIA),
)


def source_bytes(path):
    if not path.is_file() or path.resolve() != path or path.stat().st_size > 16 * 1024 * 1024:
        raise ValueError(f"Missing, linked or oversized release input {path.name}.")
    return path.read_bytes()


def hashes(files):
    return {name: hashlib.sha256(data).hexdigest() for name, data in sorted(files.items())}


def runtime():
    files = {name: source_bytes(ROOT / "game" / name) for name in SOURCE}
    files["project.godot"] += b'\n[autoload]\nGameSound="*res://shared/game_sound.gd"\n'
    # This candidate contains only the Orchard game and its own dependencies.
    # Include the imported sounds, even though their paths are selected at runtime.
    files["export_presets.cfg"] = files["export_presets.cfg"].replace(
        b'export_filter="scenes"', b'export_filter="all_resources"').replace(
        b'include_filter="mobile/lantern-orchard.json"', b'include_filter="mobile/lantern-orchard.json,shared/sounds/bank.json"')
    bank = json.loads(files["shared/sounds/bank.json"])
    if not isinstance(bank, dict) or not 1 <= len(bank) <= 64:
        raise ValueError("Malformed sound bank.")
    for name, expected in bank.items():
        if not re.fullmatch(r"[a-z]{2,20}\.ogg", name):
            raise ValueError("Invalid sound name.")
        relative = f"shared/sounds/{name}"
        data = source_bytes(ROOT / "game" / relative)
        if not data.startswith(b"OggS") or hashlib.sha256(data).hexdigest() != expected:
            raise ValueError(f"Sound asset changed: {name}")
        files[relative] = data
    return files


def capture_inputs():
    return {**runtime(), **{name: source_bytes(ROOT / "game" / name) for name in FIXTURES}}


def check_recording(review):
    record = json.loads(review["media/capture.json"])
    if (record.get("inputSha256") != hashes(capture_inputs()) or
            record.get("sha256") != hashes({name: review[f"media/{name}"] for name in MEDIA}) or
            record.get("audioTracks") != 1 or record.get("frames") != 265 or record.get("fps") != 25):
        raise ValueError("The reviewed Orchard clip, screenshots or gameplay sources changed. Recapture before packaging.")


def add(archive, name, data):
    entry = ZipInfo(name, (1980, 1, 1, 0, 0, 0))
    entry.compress_type = ZIP_DEFLATED
    entry.external_attr = 0o100644 << 16
    archive.writestr(entry, data)


def package(output):
    review = {name: source_bytes(CANDIDATE / name) for name in REVIEW}
    check_recording(review)
    files = {f"game/{name}": data for name, data in runtime().items()}
    files.update({f"release/{name}": data for name, data in review.items()})
    checksums = hashes(files)
    files["sha256.json"] = json.dumps(checksums, indent=2).encode()
    output.parent.mkdir(parents=True, exist_ok=True)
    with ZipFile(output, "x") as archive:
        for name, data in sorted(files.items()):
            add(archive, name, data)
    return hashlib.sha256(output.read_bytes()).hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    if args.output.suffix != ".zip":
        parser.error("Use a .zip output path.")
    try:
        digest = package(args.output)
    except (OSError, ValueError) as error:
        parser.exit(1, f"{error}\n")
    print(f"{digest}  {args.output}")


if __name__ == "__main__":
    main()
