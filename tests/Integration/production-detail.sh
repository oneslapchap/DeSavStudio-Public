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
cp game/project.godot tests/Integration/production-detail.gd "$work/game/"
cp game/games/prototype/*.gd "$work/game/games/prototype/"
cp game/shared/*.gd "$work/game/shared/"
display=--headless
if [ "${1-}" = "--render" ]; then
    display=--minimized
fi
if ! env -i HOME="$work/home" TMPDIR="$work/tmp" PATH="$PATH" XDG_DATA_HOME="$work/home/data" \
    XDG_CACHE_HOME="$work/home/cache" XDG_CONFIG_HOME="$work/home/config" DISPLAY="${DISPLAY-}" \
    DESAV_TEST_MODE=1 "$godot" "$display" --audio-driver Dummy --path "$work/game" --log-file "$work/log" --quit-after 320 \
    --script res://production-detail.gd -- "${1:---self-test}" >"$work/stdout" 2>&1 ||
    grep -q 'SCRIPT ERROR:' "$work/stdout" "$work/log" ||
    ! grep -q '^PRODUCTION_DETAIL_PASS$' "$work/stdout"
then
    cat "$work/stdout" >&2
    exit 1
fi
sed -n '/^DETAIL_/p' "$work/stdout"
printf 'PRODUCTION_DETAIL_PASS\n'
