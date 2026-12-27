#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
trap 'exit 130' INT
trap 'exit 143' HUP TERM
work=$(cd "$work" && pwd -P)
godot=${DESAV_GODOT:-${GODOT:-/Applications/Godot.app/Contents/MacOS/Godot}}
mkdir -p "$work/game/shared/sounds" "$work/tmp"
cp game/project.godot game/override.cfg game/studio_replay.gd game/orchard*.gd game/orchard.tscn "$work/game/"
cp tests/Integration/prototype-audio.gd "$work/game/"
cp game/shared/*.gd "$work/game/shared/"
cp game/shared/sounds/*.ogg game/shared/sounds/bank.json "$work/game/shared/sounds/"
for scene in prototype original clockwork-rain tidal-post lantern-relay; do
    mkdir -p "$work/game/games/$scene"
    cp game/games/"$scene"/*.gd game/games/"$scene"/main.tscn "$work/game/games/$scene/"
done
printf '\nSoundTest="*res://prototype-audio.gd"\n\n[testing]\ngame_sound=true\n' >> "$work/game/override.cfg"
cat > "$work/board.json" <<'JSON'
{"schemaVersion":1,"gameId":"original-00000000000000000000000000000001-0","seed":3,"design":{"title":"Trails","hero":"fox","goal":"escape","theme":"reef","movement":"walk","moves":4,"board":["#####","#@.E#","#X..#","#####"]}}
JSON
run_audio_fixture() {
    label=$1
    home="$work/$label-home"
    mkdir -p "$home"
    if ! env -i HOME="$home" TMPDIR="$work/tmp" PATH="$PATH" \
        XDG_DATA_HOME="$home/data" XDG_CACHE_HOME="$home/cache" XDG_CONFIG_HOME="$home/config" \
        DESAV_AUDIO_FIXTURE="$home" \
        "$godot" --headless --audio-driver Dummy --path "$work/game" --log-file "$work/$label.log" \
        --quit-after 1400 "res://$2.tscn" -- --spec "$3" >"$work/$label.stdout" 2>&1 ||
        grep -Eq 'ERROR:|Audio clip unavailable|leaked at exit' "$work/$label.stdout" "$work/$label.log" ||
        ! grep -q "^GAME_SOUND_PASS $label " "$work/$label.stdout"
    then
        head -45 "$work/$label.stdout" >&2
        exit 1
    fi
    grep -E '^(AUDIO|GAME_SOUND)_' "$work/$label.stdout"
}
run_audio_fixture prototype games/prototype/main "$PWD/tests/Integration/fixtures/tempest-reach.json"
run_audio_fixture orchard orchard "$PWD/contracts/lantern-orchard.seed-42.json"
run_audio_fixture original games/original/main "$work/board.json"
run_audio_fixture relay games/lantern-relay/main "$PWD/contracts/m7/lantern-relay.seed-42.json"
run_audio_fixture post games/tidal-post/main "$PWD/contracts/m2/tidal-post.seed-42.json"
run_audio_fixture clockwork games/clockwork-rain/main "$PWD/contracts/m2/clockwork-rain.seed-42.json"
printf 'PROTOTYPE_AUDIO_PASS\n'
