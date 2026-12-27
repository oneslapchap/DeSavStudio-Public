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
cp game/games/prototype/sculpted_meshes.gd "$work/game/games/prototype/"
cp tests/Integration/prototype-meshes.gd "$work/game/"
printf 'config_version=5\n' > "$work/game/project.godot"
if [ "${1:-}" = --blender ]; then
    blender=$2
    sh scripts/art/sculpt.sh --blender "$blender" --check --scene "$work/models.blend"
    test -s "$work/models.blend"
    bake_avatar() {
        env -i HOME="$work/home" PATH="$PATH" TMPDIR="$work/tmp/" BLENDER_USER_RESOURCES="$work/home/resources" \
            "$blender" --background --factory-startup --disable-autoexec --offline-mode --python-exit-code 1 \
            --python scripts/art/bake_avatar.py -- "$1" "$2" "$3" "$work/game/$4.json"
    }
    for kind in ship bird bee leaf bot; do bake_avatar "$kind" 0 stylized "$kind"; done
    bake_avatar ship 0 stylized identical
    cmp "$work/game/ship.json" "$work/game/identical.json"
    bake_avatar ship 2147483647 stylized seed
    bake_avatar ship 0 graphic style
    bake_avatar bee 678 natural natural
    set -- --baked
elif [ "$#" -gt 0 ]; then
    echo "Usage: $0 [--blender /path/to/Blender]" >&2
    exit 2
fi
if ! env -i HOME="$work/home" TMPDIR="$work/tmp" PATH="$PATH" XDG_DATA_HOME="$work/home/data" \
    XDG_CACHE_HOME="$work/home/cache" XDG_CONFIG_HOME="$work/home/config" \
    "$godot" --headless --path "$work/game" --log-file "$work/log" --quit-after 30 \
    --script res://prototype-meshes.gd -- "$@" >"$work/stdout" 2>&1 ||
    grep -q 'SCRIPT ERROR:' "$work/stdout" "$work/log" ||
    ! grep -q '^PROTOTYPE_MESHES_PASS$' "$work/stdout"
then
    cat "$work/stdout" >&2
    exit 1
fi
printf 'PROTOTYPE_MESHES_PASS\n'
