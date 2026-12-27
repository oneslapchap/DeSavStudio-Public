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
mkdir -p "$work/game/shared"
cp game/shared/player_saves.gd game/shared/offer_preview.gd "$work/game/shared/"
cp game/project.godot tests/Integration/prototype-saves.gd "$work/game/"
cp game/games/prototype/*.gd "$work/game/games/prototype/"

# Do not pass --self-test. It deliberately disables all run persistence.
if ! env -i HOME="$work/home" DESAV_SAVE_FIXTURE="$work/home" TMPDIR="$work/tmp" PATH="$PATH" \
    XDG_DATA_HOME="$work/home/data" XDG_CACHE_HOME="$work/home/cache" XDG_CONFIG_HOME="$work/home/config" \
    "$godot" --headless --path "$work/game" --log-file "$work/log" --quit-after 30 \
    --script res://prototype-saves.gd >"$work/stdout" 2>&1 ||
    grep -q 'SCRIPT ERROR:' "$work/stdout" "$work/log" ||
    ! grep -q '^PROTOTYPE_SAVES_PASS$' "$work/stdout"
then
    cat "$work/stdout" >&2
    exit 1
fi
printf 'PROTOTYPE_SAVES_PASS\n'
