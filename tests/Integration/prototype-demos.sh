#!/bin/sh
# Exercise the trusted runtime with model-shaped data, no account or repository access.
set -eu
cd "$(dirname "$0")/../.."
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
work=$(cd "$work" && pwd -P)
godot=${DESAV_GODOT:-/Applications/Godot.app/Contents/MacOS/Godot}
mkdir -p "$work/game/games/prototype" "$work/home"
mkdir -p "$work/game/shared"
cp game/shared/player_saves.gd game/shared/offer_preview.gd "$work/game/shared/"
cp game/project.godot "$work/game/"
cp game/games/prototype/*.gd game/games/prototype/main.tscn "$work/game/games/prototype/"
python3 - "$work" <<'PY'
import json
from pathlib import Path
import sys
out = Path(sys.argv[1])
modes = "expedition sail sling orbit glide harvest stack echo switch deflect race duel workshop city".split()
for i, m in enumerate(modes):
    for view in ["2d", "3d"]:
        activities = "run fight sail swim fly dash rescue gather".split() if m == "expedition" else []
        design = dict(title="Crosswind", genre="Adventure", pitch="Use the wind to lead your crew home.",
            mechanic=m, artStyle=["stylized", "natural", "graphic"][i%3], theme="reef", avatar="ship", twist=["pulse", "calm", "precision", "drift", "rush", "gusts"][i%6],
            pace=3, target=6, accent="#ffad77", power=["guard", "surge", "focus", "mend"][i%4],
            rules="combo battery gambit overtime recovery momentum pressure resonance insurance overdrive comeback patience".split(),
            weather=["rain", "breeze", "aurora", "snow", "fireflies", "clear"][i%6],
            surface="water" if m in ("sail","expedition") else ["dry", "ice", "water"][i%3],
            features=["rewind","highlights"] + {"race":["ghost"],"expedition":["terrain","tides","boss","vehicles","rival","bank","companion","inventory","liquid"]}.get(m, []),
            saveMode="continuous" if m in ("expedition", "city") else "checkpoints",
            complexity=5 if view == "3d" else 2,
            physics=["tide", "wind", "lunar", "magnet", "natural"][i%5], activities=activities,
            challenges=["storm", "expert", "relax", "sprint", "endurance", "moonlight"] if view == "3d" else [],
            cues=[dict(name="Morning", species="birds", behavior="guide", count=48, cohesion=8, separation=5, agility=7),
                dict(name="Shelter", species="fish", behavior="shelter", count=16, cohesion=5, separation=9, agility=3)])
        spec = dict(schemaVersion=1, gameId="prototype-"+("a"*32)+"-0", seed=4717+i,
            edition=0 if view == "2d" else 2, dimension=view, design=design)
        (out/(m+"-"+view+".json")).write_text(json.dumps(spec))
PY
if [ "$#" -eq 0 ]; then set -- expedition sail sling orbit glide harvest stack echo switch deflect race duel workshop city; fi
for m in "$@"; do
    for dimension in 2d 3d; do
        log="$work/$m-$dimension.log"
        if ! HOME="$work/home" "$godot" --headless --path "$work/game" --quit-after 300 --log-file "$log" res://games/prototype/main.tscn -- --spec "$work/$m-$dimension.json" --self-test --coverage > "$work/stdout" 2>&1 ||
           grep -q 'SCRIPT ERROR:' "$log" "$work/stdout" || ! grep -q "^SELF_TEST_PASS prototype $m $dimension " "$log"
        then
            head -60 "$work/stdout" >&2
            exit 1
        fi
        python3 - "$log" "$work/$m-$dimension.json" <<'PY'
import json, sys
from pathlib import Path
lines = Path(sys.argv[1]).read_text().splitlines()
spec = json.loads(Path(sys.argv[2]).read_text())
runs = [json.loads(s[11:]) for s in lines if s.startswith("ROUND_TEST ")]
assert [r['mode'] for r in runs] == ['main', *spec['design']['challenges'], 'starlight'], runs
assert all(r["won"] and r["status"] == "win" and r["score"] == r["target"] for r in runs), (sys.argv[2],runs)
print('PLAYER_PASS', spec['design']['mechanic'], spec['dimension'], len(runs))
PY
        grep '^SELF_TEST_PASS' "$log"
    done
done
printf 'PROTOTYPE_DEMOS_PASS\n'
