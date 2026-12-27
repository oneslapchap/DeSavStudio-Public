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
cp game/project.godot tests/Integration/prototype-workshop-world.gd "$work/game/"
for file in workshop workshop_view workshop_world workshop_parts workshop_panels city_architecture world_hud touch_controls; do
    cp "game/games/prototype/$file.gd" "$work/game/games/prototype/"
done
if [ "$#" = 0 ]; then
    set -- --headless
elif [ "$#" = 2 ] && [ "$1" = --render ] && [ -d "$2" ] && [ -z "$(ls -A "$2")" ]; then
    set -- --audio-driver Dummy --resolution 900x640 -- "$(cd "$2" && pwd -P)"
else
    echo 'Usage: prototype-workshop-world.sh [--render EMPTY_DIRECTORY]' >&2
    exit 2
fi
if ! env -i HOME="$work/home" TMPDIR="$work/tmp" PATH="$PATH" \
    XDG_DATA_HOME="$work/home/data" XDG_CACHE_HOME="$work/home/cache" XDG_CONFIG_HOME="$work/home/config" \
    "$godot" --path "$work/game" --log-file "$work/log" --quit-after 160 \
    --script res://prototype-workshop-world.gd "$@" >"$work/stdout" 2>&1 ||
    grep 'ERROR:' "$work/stdout" "$work/log" | grep -v 'Condition "ret != noErr"' ||
    ! grep -q '^PROTOTYPE_WORKSHOP_WORLD_PASS$' "$work/stdout"
then
    cat "$work/stdout" >&2
    exit 1
fi
grep '^PROTOTYPE_WORKSHOP_WORLD' "$work/stdout"
