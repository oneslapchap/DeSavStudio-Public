#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
work_dir=$(mktemp -d)
trap 'rm -rf "$work_dir"' EXIT
dotnet run --no-build --project tests/Release
python3 scripts/release/candidate.py "$work_dir/first.zip"
python3 scripts/release/candidate.py "$work_dir/second.zip"
cmp "$work_dir/first.zip" "$work_dir/second.zip"
python3 -B - "$work_dir/first.zip" "$work_dir/stage" <<'PY'
import hashlib, json, pathlib, sys, zipfile
sys.path.insert(0,"scripts/release")
import candidate
review = {name:(candidate.CANDIDATE / name).read_bytes() for name in candidate.REVIEW}
candidate.check_recording(review)
review["media/gameplay.mp4"] += b"stale"
try:
    candidate.check_recording(review)
except ValueError as error:
    assert "Recapture" in str(error)
else:
    raise AssertionError("Packaging accepted a changed gameplay clip")
with zipfile.ZipFile(sys.argv[1]) as archive:
    checksums=json.loads(archive.read("sha256.json"))
    assert set(archive.namelist()) == set(checksums) | {"sha256.json"}
    for path, digest in checksums.items():
        assert not pathlib.PurePosixPath(path).is_absolute() and ".." not in pathlib.PurePosixPath(path).parts
        assert hashlib.sha256(archive.read(path)).hexdigest() == digest
        assert not path.endswith((".sqlite3", ".keystore", ".p12"))
    meta=json.loads(archive.read("release/candidate.json"))
    assert meta["ads"] == "OFF" and meta["analytics"] == "OFF" and not meta["externalReleasesEnabled"]
    capture=json.loads(archive.read("release/media/capture.json"))
    assert capture["audioTracks"] == 1 and capture["frames"] == 265
    assert sum(path.endswith(".ogg") for path in checksums) == 33
    assert all(checksums["game/"+name] == digest for name, digest in capture["inputSha256"].items()
               if name not in candidate.FIXTURES)
    project = archive.read("game/project.godot")
    assert b'GameSound="*res://shared/game_sound.gd"' in project and b'StudioReplay' not in project
    assert not any(name.endswith(("override.cfg", "studio_replay.gd", ".dylib", ".dll")) for name in checksums)
    archive.extractall(sys.argv[2])
PY
godot="${GODOT:-/Applications/Godot.app/Contents/MacOS/Godot}"
mkdir -p "$work_dir/home" "$work_dir/tmp"
env -i HOME="$work_dir/home" TMPDIR="$work_dir/tmp" PATH="$PATH" \
    XDG_CACHE_HOME="$work_dir/home/cache" XDG_DATA_HOME="$work_dir/home/data" XDG_CONFIG_HOME="$work_dir/home/config" \
    "$godot" --headless --path "$work_dir/stage/game" --quit-after 120 --log-file "$work_dir/godot.log" -- --embedded-preview   > "$work_dir/ready.log" 2>&1 || { cat "$work_dir/ready.log"; exit 1; }
grep -F 'EMBEDDED_ORCHARD_READY seed=42' "$work_dir/ready.log"
if grep -q '^SCRIPT ERROR' "$work_dir/ready.log"; then
  cat "$work_dir/ready.log"
  exit 1
fi
printf '%s\n' M10_LOCAL_CANDIDATE_PASS
