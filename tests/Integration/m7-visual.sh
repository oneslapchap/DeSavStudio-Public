#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
godot="${GODOT:-/Applications/Godot.app/Contents/MacOS/Godot}"
workspace=$(mktemp -d)
trap 'rm -rf "$workspace"' EXIT
trap 'exit 130' INT
trap 'exit 143' HUP TERM
mkdir "$workspace/game"
tar -C game --exclude=.godot -cf - . | tar -C "$workspace/game" -xf -
case "${1:---headless}" in
	--headless)
		test "$#" -le 1
		set -- --headless
		expected=M7_VISUAL_HEADLESS_PASS
		;;
	--native)
		test "$#" -eq 2
		mkdir -p "$2"
		DESAV_VISUAL_OUTPUT=$(cd "$2" && pwd)
		for frame in clipped repaired paused won; do
			if test -e "$DESAV_VISUAL_OUTPUT/$frame.png" || test -L "$DESAV_VISUAL_OUTPUT/$frame.png"; then
				echo "Capture already exists: $DESAV_VISUAL_OUTPUT/$frame.png" >&2
				exit 2
			fi
		done
		export DESAV_VISUAL_OUTPUT
		set -- --audio-driver Dummy --resolution 900x640
		expected=M7_VISUAL_NATIVE_PASS
		;;
	*)
		echo "Usage: $0 [--headless | --native OUTPUT_DIRECTORY]" >&2
		exit 2
		;;
esac
"$godot" "$@" --path "$workspace/game" --quit-after 600 --log-file "$workspace/godot.log" \
	--script res://tests/visual/orchard_visual.gd -- --spec "$PWD/snapshots/m1/lantern-orchard.json" \
	>"$workspace/godot.stdout" 2>&1 || {
	cat "$workspace/godot.stdout" >&2
	exit 1
}
grep -E '^(M7_VISUAL_CLIP_DETECTED|M7_VISUAL_CLIP_REPAIRED)' "$workspace/godot.stdout"
if ! grep "^$expected " "$workspace/godot.stdout"; then
	cat "$workspace/godot.stdout" >&2
	exit 1
fi
if grep -E '^SCRIPT ERROR|M7_VISUAL_FAIL' "$workspace/godot.stdout"; then
	exit 1
fi
