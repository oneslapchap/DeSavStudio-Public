#!/bin/sh
# Run after building tests/CodexDashboard. Leaves review images in a new
# private directory. No Library access, credentials, desktop or remote writes.
set -eu
cd "$(dirname "$0")/../.."
case "$*" in
    '') games='voyage lanterns lagoon valley' ;;
    --styles) games='natural stylized graphic' ;;
    *) printf 'Usage: %s [--styles]\n' "$0" >&2; exit 2 ;;
esac
godot=${DESAV_GODOT:-/Applications/Godot.app/Contents/MacOS/Godot}
work=$(mktemp -d "${TMPDIR:-/tmp}/desav-demos.XXXXXXXX")
# Resolve macOS's /var link before the renderer creates its private shader cache.
work=$(cd "$work" && pwd -P)
mkdir -p "$work/project/games/prototype" "$work/project/shared" "$work/tmp" "$work/catalog" "$work/shots"
cp game/games/prototype/*.gd game/games/prototype/main.tscn "$work/project/games/prototype/"
cp game/project.godot game/tests/visual/demo_capture.gd "$work/project/"
cp game/shared/player_saves.gd game/shared/offer_preview.gd "$work/project/shared/"
dotnet run --no-build --project tests/CodexDashboard -- "$PWD" --demo-catalog "$work/catalog"
if [ "${1:-}" = --styles ]; then
    # Keep identical starting conditions. Vary only the art and identity
    # to check all three color treatments and ship insignia on the GPU.
    python3 - "$work/catalog" <<'PY'
import json, sys
from pathlib import Path
out = Path(sys.argv[1])
game = json.loads((out / 'voyage.json').read_text())
game['edition'] = 2
game['design']['weather'] = 'clear'
for n, style in enumerate(('natural', 'stylized', 'graphic')):
    game['gameId'] = game['gameId'].rsplit('-', 1)[0] + '-' + str(n)
    game['design']['artStyle'] = style
    (out / (style + '.json')).write_text(json.dumps(game))
PY
fi
for name in $games; do
    home="$work/$name"
    mkdir -p "$home/Library/Application Support/Godot/app_userdata/Lantern Orchard"
    if ! env -i HOME="$home" DESAV_DEMO_FIXTURE="$home" TMPDIR="$work/tmp" PATH="/usr/bin:/bin" \
        XDG_DATA_HOME="$home/data" XDG_CONFIG_HOME="$home/config" XDG_CACHE_HOME="$home/cache" \
        DISPLAY="${DISPLAY-}" WAYLAND_DISPLAY="${WAYLAND_DISPLAY-}" XDG_RUNTIME_DIR="${XDG_RUNTIME_DIR-}" \
        "$godot" --audio-driver Dummy --path "$work/project" --log-file "$home/render.log" \
        --windowed --resolution 1280x720 --quit-after 600 --script res://demo_capture.gd \
        -- --spec "$work/catalog/$name.json" --touch >"$home/console.log" 2>&1 ||
        grep -q 'ERROR:' "$home/console.log" "$home/render.log" || ! grep -q '^DEMO_CAPTURE_PASS ' "$home/console.log"; then
        tail -n 25 "$home/console.log" >&2
        echo "Capture failed. Logs in $home" >&2
        exit 1
    fi
    grep '^DEMO_CAPTURE_PASS ' "$home/console.log"
    mv "$home/frame.webp" "$work/shots/$name.webp"
done
printf 'Review images at %s/shots\n' "$work"
