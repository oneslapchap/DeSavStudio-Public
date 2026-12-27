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
cp game/project.godot game/orchard*.gd game/orchard.tscn tests/Integration/ad-free.gd "$work/game/"
cp game/shared/*.gd "$work/game/shared/"
for scene in prototype original lantern-relay clockwork-rain tidal-post; do
    mkdir -p "$work/game/games/$scene"
    cp game/games/"$scene"/*.gd game/games/"$scene"/main.tscn "$work/game/games/$scene/"
done
cat > "$work/game/override.cfg" <<'CFG'
[autoload]
StageOffers="*res://shared/stage_offers.gd"
AdFreeTest="*res://ad-free.gd"
CFG
python3 - "$work" <<'PY'
import json
from pathlib import Path
import sys
work = Path(sys.argv[1])

def save(name, spec, mode="adfree"):
    key = spec["design"] if spec["gameId"].startswith("prototype-") else spec
    key["monetization"] = mode
    (work / f"{name}.json").write_text(json.dumps(spec))

for index, case in enumerate(("buy", "upgrade", "different", "cancel", "interrupt", "timeout",
                              "loss", "off-paid", "off-replay", "off-test", "off-media")):
    proto = json.loads(Path("tests/Integration/fixtures/tempest-reach.json").read_text())
    proto.update(dimension="2d", edition=int(case == "upgrade"),
                 gameId=f"prototype-{0 if case == 'upgrade' else index:032x}-0")
    proto["design"].update(mechanic="orbit", title=case)
    save(case, proto, "paid" if case == "off-paid" else "adfree")
for case, source in [("orchard", "lantern-orchard.seed-42"), ("off-orchard", "lantern-orchard.seed-42"),
                     ("relay", "m7/lantern-relay.seed-42"), ("rain", "m2/clockwork-rain.seed-42"),
                     ("post", "m2/tidal-post.seed-42"), ("off-stage", "m2/tidal-post.seed-42")]:
    save(case, json.loads(Path(f"contracts/{source}.json").read_text()), "paid" if case == "off-orchard" else "adfree")
board = dict(schemaVersion=1, gameId="original-00000000000000000000000000000001-0", seed=3,
             design=dict(title="Small paths", hero="fox", goal="escape", theme="reef", movement="walk",
                         moves=6, board=["######", "#@..E#", "#....#", "######"]))
save("board", board)
save("campaign", dict(board, previousLevels=[dict(board, seed=2)]))
save("endless", dict(board, mode="endless", design=dict(board["design"], goal="collect",
    board=["#######", "#@*...#", "#.###.#", "#..*..#", "#######"])))
PY

run_fixture() {
    label=$1
    scene=$2
    test_mode=
    media=
    replay=
    case "$label" in
        off-test) test_mode=1 ;;
        off-media|off-stage) media=fixture ;;
        off-replay) replay=fixture ;;
    esac
    if ! env -i HOME="$work/home" TMPDIR="$work/tmp" PATH="$PATH" \
        XDG_DATA_HOME="$work/home/data" XDG_CACHE_HOME="$work/home/cache" XDG_CONFIG_HOME="$work/home/config" \
        DESAV_AD_FREE_FIXTURE="$work/home" DESAV_OFFER_CASE="$label" \
        DESAV_CAPTURE_DIR="${media:-}" DESAV_TEST_MODE="${test_mode:-}" DESAV_PLAY_REPLAY="${replay:-}" \
        DESAV_OFFER_ID="original-00000000000000000000000000000001-0" \
        "$godot" --headless --path "$work/game" --log-file "$work/$label.log" --quit-after 90 \
        "$scene" -- --spec "$work/$label.json" >"$work/$label.stdout" 2>&1 ||
        grep -q 'SCRIPT ERROR:' "$work/$label.stdout" "$work/$label.log" ||
        ! grep -q "^AD_FREE_PASS $label\$" "$work/$label.stdout"
    then
        cat "$work/$label.stdout" >&2
        exit 1
    fi
    printf 'AD_FREE_PASS %s\n' "$label"
}
proto=res://games/prototype/main.tscn
for case_name in buy upgrade different cancel interrupt timeout loss off-paid; do
    run_fixture "$case_name" "$proto"
done
run_fixture off-test "$proto"
run_fixture off-media "$proto"
run_fixture off-replay "$proto"
run_fixture off-stage res://games/tidal-post/main.tscn
run_fixture off-orchard res://orchard.tscn
run_fixture orchard res://orchard.tscn
run_fixture relay res://games/lantern-relay/main.tscn
run_fixture rain res://games/clockwork-rain/main.tscn
run_fixture post res://games/tidal-post/main.tscn
run_fixture board res://games/original/main.tscn
run_fixture campaign res://games/original/main.tscn
run_fixture endless res://games/original/main.tscn
