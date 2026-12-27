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
cp game/project.godot tests/Integration/prototype-offers.gd "$work/game/"
cp game/games/prototype/*.gd "$work/game/games/prototype/"
cp game/shared/player_saves.gd game/shared/offer_preview.gd "$work/game/shared/"
play=
record=
check_offer_fixture() {
    if ! env -i HOME="$work/home" DESAV_OFFER_FIXTURE="$work/home" TMPDIR="$work/tmp" PATH="$PATH" \
        XDG_DATA_HOME="$work/home/data" XDG_CACHE_HOME="$work/home/cache" XDG_CONFIG_HOME="$work/home/config" \
        DESAV_PLAY_REPLAY="${play:-}" DESAV_RECORD_REPLAY="${record:-}" \
        "$godot" --headless --path "$work/game" --log-file "$work/log" --quit-after 30 \
        --script res://prototype-offers.gd -- "$@" >"$work/stdout" 2>&1 ||
        grep -q 'SCRIPT ERROR:' "$work/stdout" "$work/log" ||
        ! grep -q '^OFFER_FIXTURE_PASS$' "$work/stdout"
    then
        cat "$work/stdout" >&2
        exit 1
    fi
}
check_offer_fixture
check_offer_fixture --self-test
check_offer_fixture --studio-playback=fixture
check_offer_fixture --studio-record
play=fixture check_offer_fixture environment
record=fixture check_offer_fixture environment
printf 'PROTOTYPE_OFFERS_PASS\n'
