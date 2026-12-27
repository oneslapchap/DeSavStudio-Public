#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
trap 'exit 130' INT
trap 'exit 143' HUP TERM
work=$(cd "$work" && pwd -P)
godot=${DESAV_GODOT:-${GODOT:-/Applications/Godot.app/Contents/MacOS/Godot}}
mkdir -p "$work/game/shared" "$work/home" "$work/tmp"
cp game/project.godot game/override.cfg game/studio_replay.gd game/orchard*.gd game/orchard.tscn "$work/game/"
cp tests/Integration/stage-offers.gd "$work/game/"
cp game/shared/*.gd "$work/game/shared/"
for scene in original clockwork-rain tidal-post lantern-relay; do
    mkdir -p "$work/game/games/$scene"
    cp game/games/"$scene"/*.gd game/games/"$scene"/main.tscn "$work/game/games/$scene/"
done
printf '\nOfferDriver="*res://stage-offers.gd"\n' >> "$work/game/override.cfg"
python3 - "$work" <<'PY'
import json
from pathlib import Path
import sys
work = Path(sys.argv[1])
def fixture(name, spec, mode):
    if mode:
        spec["monetization"] = mode
    (work / f"{name}.json").write_text(json.dumps(spec))
for case, path, mode in [
    ("off", "m2/tidal-post.seed-42", None),
    ("tide", "m2/tidal-post.seed-42", "skip"),
    ("orchard", "lantern-orchard.seed-42", "rewarded"),
    ("upgrade", "m2/clockwork-rain.seed-42", "upgrade"),
    ("between", "m7/lantern-relay.seed-42", "interstitial"),
]:
    fixture(case, json.loads(Path(f"contracts/{path}.json").read_text()), mode)
board = dict(schemaVersion=1, gameId="original-00000000000000000000000000000001-0", seed=3,
    design=dict(title="Small paths", hero="fox", goal="escape", theme="reef", movement="walk",
                moves=4, board=["#####", "#@.E#", "#X..#", "#####"]))
fixture("skip", dict(board,previousLevels=[dict(board,seed=1),dict(board,seed=2)]), "skip")
fixture("endless", dict(board, mode="endless", design=dict(board["design"], goal="collect",
    board=["#######", "#@*...#", "#.###.#", "#..*..#", "#######"])), "rewarded")
fixture("game/game", board, "rewarded")
PY

run_fixture() {
    label=$1
    scene=$2
    shift 2
    if ! env -i HOME="$work/home" TMPDIR="$work/tmp" PATH="$PATH" \
        XDG_DATA_HOME="$work/home/data" XDG_CACHE_HOME="$work/home/cache" XDG_CONFIG_HOME="$work/home/config" \
        DESAV_OFFER_FIXTURE="$work/home" DESAV_OFFER_CASE="$label" \
        "$godot" --headless --path "$work/game" --log-file "$work/$label.log" --quit-after 180 \
        "$scene" "$@" >"$work/$label.stdout" 2>&1 ||
        grep -q 'SCRIPT ERROR:' "$work/$label.stdout" "$work/$label.log" ||
        ! grep -q "^STAGE_OFFERS_PASS $label\$" "$work/$label.stdout"
    then
        cat "$work/$label.stdout" >&2
        exit 1
    fi
    printf 'STAGE_OFFERS_PASS %s\n' "$label"
}
run_fixture skip res://games/original/main.tscn -- --spec "$work/skip.json"
run_fixture upgrade res://games/clockwork-rain/main.tscn -- --spec "$work/upgrade.json"
run_fixture between res://games/lantern-relay/main.tscn -- --spec "$work/between.json"
run_fixture tide res://games/tidal-post/main.tscn -- --spec "$work/tide.json"
run_fixture orchard res://orchard.tscn -- --spec "$work/orchard.json"
run_fixture endless res://games/original/main.tscn -- --spec "$work/endless.json"
run_fixture off res://games/tidal-post/main.tscn -- --spec "$work/off.json"

# Exercise the packaged autoload and the game's own res://game.json with no Studio arguments.
rm "$work/game/override.cfg"
printf '\n[autoload]\nStageOffers="*res://shared/stage_offers.gd"\nOfferDriver="*res://stage-offers.gd"\n' >> "$work/game/project.godot"
python3 - "$work/game/games/original/main.gd" <<'PY'
import sys
from pathlib import Path
path = Path(sys.argv[1])
path.write_text(path.read_text().replace('var args := OS.get_cmdline_user_args()',
    'var args := PackedStringArray(["--spec", "res://game.json"])'))
PY
run_fixture package res://games/original/main.tscn
