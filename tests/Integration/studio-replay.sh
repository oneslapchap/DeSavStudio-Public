#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
godot="${DESAV_GODOT:-${GODOT:-/Applications/Godot.app/Contents/MacOS/Godot}}"
workspace=$(mktemp -d)
trap 'rm -rf "$workspace"' EXIT
trap 'exit 130' INT
trap 'exit 143' HUP TERM
workspace=$(cd "$workspace" && pwd -P)
game="$workspace/Studio game"
run="$workspace/plays/test"
mkdir -p "$game/shared" "$game/tests" "$run" "$workspace/home" "$workspace/tmp"
cp game/project.godot game/override.cfg game/studio_replay.gd game/orchard.tscn game/orchard*.gd "$game/"
cp game/shared/game_sound.gd game/shared/stage_offers.gd game/shared/arcade.gd game/shared/mobile_fit.gd game/shared/campaign*.gd "$game/shared/"
cp game/tests/studio_replay_test.gd "$game/tests/"
cp contracts/lantern-orchard.seed-42.json "$run/game.json"

# Keep the real override as the only registration for StudioReplay. Add the driver
# only to this copy and use the explicit scene and user arguments from GameLauncher.
printf '\nStudioReplayTest="*res://tests/studio_replay_test.gd"\n' >> "$game/override.cfg"
launch_replay_case() {
    label=$1
    driver=$2
    shift 2
    log="$workspace/$label.stdout"
    scene=orchard.tscn
    config=game.json
    case "$driver" in
      wide|narrow) scene=games/prototype/main.tscn; config=sail.json ;;
    esac
    if ! env -i HOME="$workspace/home" TMPDIR="$workspace/tmp" PATH="$PATH" DESAV_REPLAY_CASE="$driver" "$@" \
        "$godot" --headless --quit-after 600 --path "$game" --log-file "$run/$label.log" \
        "res://$scene" -- --spec "$run/$config" >"$log" 2>&1 ||
        ! grep -Eq '^ORCHARD_READY seed=42$|^GAME_READY prototype sail 3d seed=4717$' "$log" ||
        ! grep -q "^STUDIO_REPLAY_PASS $driver\$" "$log" ||
        grep -q 'SCRIPT ERROR:' "$log" "$run/$label.log"
    then
        cat "$log" >&2
        exit 1
    fi
    printf 'STUDIO_REPLAY_PASS %s\n' "$label"
}

# Feed identical synthetic input without enabling either replay variable.
launch_replay_case normal record
if test -n "$(find "$workspace" -type f \( -name '*.json' -o -name '*.part' \) ! -path "$run/game.json" -print)"
then
    echo 'Unexpected recording during normal play.' >&2
    exit 1
fi

clip="$run/replay.json"
launch_replay_case record record "DESAV_RECORD_REPLAY=$clip"
test -s "$clip"
test ! -e "$clip.part"
# Compare every recorded control after removing only the variable timestamps.
# This catches unrelated keys, modifier shortcuts, Unicode and out-of-bounds clicks.
actual=$(sed 's/"duration_ms":[0-9][0-9]*/"duration_ms":0/;s/\[[0-9][0-9]*,/[0,/g' "$clip")
expected='{"duration_ms":0,"events":[[0,"key","m",1],[0,"key","m",0],[0,"key","1",1],[0,"key","1",0],[0,"mouse",450,320,1],[0,"mouse",450,320,0],[0,"touch",730,315,2,1],[0,"touch",730,315,2,0],[0,"key","p",1],[0,"key","p",0]],"version":1}'
if test "$actual" != "$expected"
then
    echo 'The recorded controls differ from the expected allowlist.' >&2
    exit 1
fi
launch_replay_case play play "DESAV_PLAY_REPLAY=$clip"

# An invalid tail must also prevent the otherwise valid mute action in the prefix.
printf '%s\n' '{"duration_ms":5,"events":[[1,"key","m",1],[2,"key","z",1]],"version":1}' > "$run/rejected.json"
launch_replay_case reject reject "DESAV_PLAY_REPLAY=$run/rejected.json"
# Check that a touch in the extra landscape margin and the lens button still play
# correctly at a different aspect ratio. Only the local board position is recorded.
mkdir -p "$game/games/prototype"
cp game/games/prototype/*.gd game/games/prototype/main.tscn "$game/games/prototype/"
cp game/shared/player_saves.gd game/shared/offer_preview.gd "$game/shared/"
cp tests/Integration/fixtures/tempest-reach.json "$run/sail.json"
clip="$run/wide.json"
launch_replay_case wide wide "DESAV_RECORD_REPLAY=$clip"
grep -q '"mouse",-60,310,1' "$clip"
grep -q '"key","c",1' "$clip"
launch_replay_case narrow narrow "DESAV_PLAY_REPLAY=$clip"
printf 'STUDIO_REPLAY_INTEGRATION_PASS\n'
