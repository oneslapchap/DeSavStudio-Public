#!/bin/sh
# A private native run. Records the application's rendered frames and audio
# bus only. Writes a fresh directory, even when the previous run succeeded.
set -eu
cd "$(dirname "$0")/../.."
umask 077
godot=${DESAV_GODOT:-${GODOT:-/Applications/Godot.app/Contents/MacOS/Godot}}
d=$(mktemp -d)
d=$(cd "$d" && pwd -P)
echo "Voyage capture in $d"
mkdir -p "$d/project/games/prototype" "$d/project/shared/sounds" "$d/home" "$d/tmp"
cp game/games/prototype/*.gd game/games/prototype/main.tscn "$d/project/games/prototype/"
cp game/shared/*.gd "$d/project/shared/"
cp game/shared/sounds/*.ogg game/shared/sounds/bank.json "$d/project/shared/sounds/"
cp game/studio_replay.gd game/override.cfg game/tests/visual/tempest_voyage.gd "$d/project/"
cp tests/Integration/fixtures/tempest-reach.json "$d/project/board.json"
# Godot chooses Movie Maker's output dimensions before the game loads.
# The driver then restores the same logical HUD scale used by the game.
sed -e 's/width=900/width=1280/g' -e 's/height=640/height=720/g' \
    -e 's/width_override=900/width_override=1280/g' -e 's/height_override=640/height_override=720/g' \
    game/project.godot > "$d/project/project.godot"
printf '\nShowcase="*res://tempest_voyage.gd"\n' >> "$d/project/override.cfg"
if ! env -i HOME="$d/home" DESAV_AUDIO_FIXTURE="$d/home" TMPDIR="$d/tmp" PATH="/usr/bin:/bin" \
    XDG_DATA_HOME="$d/home/data" XDG_CONFIG_HOME="$d/home/config" XDG_CACHE_HOME="$d/home/cache" \
    "$godot" --windowed --resolution 1280x720 --path "$d/project" --log-file "$d/Godot.log" \
    --quit-after 1290 --fixed-fps 30 --disable-vsync --write-movie "$d/voyage.avi" \
    res://games/prototype/main.tscn -- --spec "$d/project/board.json" > "$d/native.log" 2>&1 ||
    grep -Eq 'ERROR:|Audio clip unavailable|leaked at exit' "$d/native.log" ||
    ! grep -q '^VOYAGE_END score=5 ' "$d/native.log" ||
    ! test -s "$d/voyage.avi"
then
    head -25 "$d/native.log" >&2
    exit 1
fi
grep '^VOYAGE' "$d/native.log"
printf 'VOYAGE_CAPTURE_PASS %s\n' "$d/voyage.avi"
