#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
trap 'exit 130' INT
trap 'exit 143' HUP TERM
work=$(cd "$work" && pwd -P)
godot=${DESAV_GODOT:-${GODOT:-/Applications/Godot.app/Contents/MacOS/Godot}}
mkdir -p "$work/game/games/prototype" "$work/home" "$work/tmp"
cp game/project.godot tests/Integration/prototype-parkour.gd "$work/game/"
cp game/games/prototype/photoreal.gd game/games/prototype/parkour*.gd game/games/prototype/duel.gd game/games/prototype/duel_view.gd \
   game/games/prototype/duel_models.gd game/games/prototype/sculpted_meshes.gd game/games/prototype/touch_controls.gd "$work/game/games/prototype/"
if ! env -i HOME="$work/home" TMPDIR="$work/tmp" PATH="$PATH" \
    XDG_DATA_HOME="$work/home/data" XDG_CACHE_HOME="$work/home/cache" XDG_CONFIG_HOME="$work/home/config" \
    "$godot" --headless --path "$work/game" --log-file "$work/log" --quit-after 80 \
    --script res://prototype-parkour.gd >"$work/stdout" 2>&1 ||
    grep 'ERROR:' "$work/stdout" "$work/log" | grep -v 'Condition "ret != noErr"' ||
    ! grep -q '^PROTOTYPE_PARKOUR_PASS$' "$work/stdout"
then
    cat "$work/stdout" >&2
    exit 1
fi
grep -E '^(Parkour geometry|PROTOTYPE_PARKOUR_PASS)' "$work/stdout"
