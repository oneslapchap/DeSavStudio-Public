#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
godot="${GODOT:-/Applications/Godot.app/Contents/MacOS/Godot}"
work_dir=$(mktemp -d)
trap 'rm -rf "$work_dir"' EXIT
trap 'exit 130' INT
trap 'exit 143' HUP TERM
mkdir "$work_dir/game"
tar -C game --exclude=.godot -cf - . | tar -C "$work_dir/game" -xf -
case "${1:---headless}" in
	--headless)
		test "$#" -le 1
		set -- --headless
		expected=M8_DESKTOP_HEADLESS_METRICS
		;;
	--native)
		test "$#" -eq 1
		set -- --audio-driver Dummy
		expected=M8_DESKTOP_NATIVE_METRICS
		;;
	*)
		echo "Usage: $0 [--headless | --native]" >&2
		exit 2
		;;
esac
set -- "$godot" "$@"
if [ "$expected" = M8_DESKTOP_NATIVE_METRICS ] && [ "$(uname -s)" = Darwin ]; then
	set -- /usr/bin/time -l "$@"
fi
"$@" --path "$work_dir/game" --quit-after 600 --log-file "$work_dir/godot.log" \
	--script res://tests/mobile/orchard_mobile.gd -- --embedded-preview \
	>"$work_dir/godot.stdout" 2>&1 || {
	cat "$work_dir/godot.stdout" >&2
	exit 1
}
if grep -E '^SCRIPT ERROR|M8_LAYOUT_FAIL' "$work_dir/godot.stdout"; then
	exit 1
fi
if ! grep "^$expected " "$work_dir/godot.stdout" || ! grep '^M8_LAYOUT_PASS ' "$work_dir/godot.stdout"; then
	cat "$work_dir/godot.stdout" >&2
	exit 1
fi
grep '^M8_LAYOUT_CASE ' "$work_dir/godot.stdout"
awk '/maximum resident set size/ { print "M8_DESKTOP_NATIVE_PROCESS peak_rss_bytes=" $1 " physical_device=false" }' "$work_dir/godot.stdout"
