#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
trap 'exit 130' INT
trap 'exit 143' HUP TERM
work=$(cd "$work" && pwd -P)
godot=${DESAV_GODOT:-${GODOT:-/Applications/Godot.app/Contents/MacOS/Godot}}
mkdir -p "$work/game/games/prototype" "$work/game/shared" "$work/home" "$work/tmp"
cp game/project.godot tests/Integration/production-world.gd "$work/game/"
cp game/games/prototype/*.gd "$work/game/games/prototype/"
cp game/shared/*.gd "$work/game/shared/"
if ! env -i HOME="$work/home" TMPDIR="$work/tmp" PATH="$PATH" \
    XDG_DATA_HOME="$work/home/data" XDG_CACHE_HOME="$work/home/cache" XDG_CONFIG_HOME="$work/home/config" \
    "$godot" --headless --path "$work/game" --log-file "$work/log" --quit-after 80 \
    --script res://production-world.gd >"$work/stdout" 2>&1 ||
    grep 'ERROR:' "$work/stdout" "$work/log" | grep -v 'Condition "ret != noErr"' ||
    ! grep -q '^PRODUCTION_WORLD_PASS ' "$work/stdout"
then
    head -80 "$work/stdout" >&2
    exit 1
fi
grep '^PRODUCTION_WORLD_PASS ' "$work/stdout"
