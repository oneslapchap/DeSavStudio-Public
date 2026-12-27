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
cp game/project.godot tests/Integration/prototype-perspective.gd "$work/game/"
cp game/games/prototype/*.gd "$work/game/games/prototype/"
cp tests/Integration/fixtures/tempest-reach.json "$work/game/"
cp game/shared/player_saves.gd game/shared/offer_preview.gd "$work/game/shared/"
if ! env -i HOME="$work/home" DESAV_PERSPECTIVE_FIXTURE="$work/home" TMPDIR="$work/tmp" PATH="$PATH" \
    XDG_DATA_HOME="$work/home/data" XDG_CACHE_HOME="$work/home/cache" XDG_CONFIG_HOME="$work/home/config" \
    "$godot" --headless --path "$work/game" --log-file "$work/log" --quit-after 150 \
    --script res://prototype-perspective.gd -- --spec user://view.json "$@" >"$work/stdout" 2>&1 ||
    grep -Eq 'SCRIPT ERROR:|SHADER ERROR:' "$work/stdout" "$work/log" ||
    ! grep -q '^PROTOTYPE_PERSPECTIVE_PASS$' "$work/stdout"
then
    cat "$work/stdout" >&2
    exit 1
fi
grep '^PROTOTYPE_PERSPECTIVE' "$work/stdout"
