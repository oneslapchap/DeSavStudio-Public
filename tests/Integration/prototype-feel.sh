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
cp game/project.godot scripts/quality/feel_test.gd scripts/quality/readability.gd tests/Integration/readability-metrics.gd "$work/game/"
cp game/games/prototype/*.gd "$work/game/games/prototype/"
cp game/shared/*.gd "$work/game/shared/"
python3 - "$work" "$godot" <<'PY'
import json
import os
from pathlib import Path
import subprocess
import sys

temp, godot = Path(sys.argv[1]), sys.argv[2]
home = temp / "home"
env = dict(HOME=str(home), TMPDIR=str(temp / "tmp"), PATH=os.environ["PATH"],
           XDG_DATA_HOME=str(home / "data"), XDG_CACHE_HOME=str(home / "cache"),
           XDG_CONFIG_HOME=str(home / "config"))

check = subprocess.run([godot, "--headless", "--path", str(temp / "game"),
                        "--log-file", str(temp / "metrics.log"), "--script", "res://readability-metrics.gd"],
                       env=env, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, timeout=30)
assert check.returncode == 0 and "READABILITY_METRICS_PASS" in check.stdout and "SCRIPT ERROR:" not in check.stdout, check.stdout
print("READABILITY_METRICS_PASS")
def probe(trials, valid=True):
    path = temp / "batch.json"
    path.write_text(json.dumps({"trials": trials}), encoding="utf-8")
    run = subprocess.run([godot, "--headless", "--path", str(temp / "game"),
                          "--log-file", str(temp / "run.log"), "--quit-after", "5",
                          "--script", "res://feel_test.gd", "--", "--input", str(path)],
                         env=env, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                         text=True, timeout=60)
    lines = run.stdout.splitlines()
    reports = [line[10:] for line in lines if line.startswith("FEEL_TEST ")]
    errors = [line for line in lines if "ERROR:" in line and 'Condition "ret != noErr"' not in line]
    assert not errors, run.stdout
    if not valid:
        assert run.returncode != 0 and not reports, run.stdout
        return
    assert run.returncode == 0 and len(reports) == 1, run.stdout
    results = json.loads(reports[0])["trials"]
    assert len(trials) == len(results)
    for result, trial in zip(results, trials):
        assert result["target"] == trial["spec"]["design"]["target"]
        assert 0 <= result["score"] <= result["target"]
        assert result["won"] == (result["score"] == result["target"])
        assert result["won"] == (result["status"] == "win")
        assert result["stalled"] == (result["status"] == "stalled")
        assert result["status"] in ("win", "loss", "timeout", "stalled")
        assert 0 < result["longestGap"] <= result["seconds"] <= 240.001
        assert (result["firstGoal"] >= 0) == (result["score"] > 0)
        assert result["firstGoal"] <= result["longestGap"]
        assert result["hits"] >= 0 and result["damage"] >= 0 and result["powers"] >= 0
        assert result["decisions"] > 0 and result["meanDecisionMs"] > 0
    return results

def trial(kind, dim, profile, seed=4572):
    d = dict(title="Pilot", pitch="Finish the course", genre="Action",
             theme="reef", avatar="ship", accent="#B0FF00", mechanic=kind,
             pace=4, target=5, twist="drift", surface="water", physics="wind",
             power="guard", rules=["combo", "battery"])
    if kind == "expedition":
        d.update(activities=["run", "swim", "gather", "fight"],
                 features=["liquid", "inventory", "boss"])
    if kind == "race":
        d.update(features=["ghost"])
    spec = dict(gameId="prototype-" + "0"*32 + "-0", seed=4717, edition=0,
                schemaVersion=1, dimension=dim, design=d)
    return dict(spec=spec, profile=profile, seed=seed)

kinds = "orbit stack sling echo glide deflect harvest switch sail expedition race duel workshop city".split()
cases = [trial(kind, dim, profile) for dim in ("2d", "3d") for kind in kinds
         for profile in ("precise", "delayed")]
one = trial("stack", "2d", "casual")
for kind in ("switch", "duel"):
    for profile in ("precise", "delayed"):
        hard = trial(kind, "3d", profile)
        hard["spec"]["design"].update(twist="rush", pace=5, target=10, complexity=5,
                                     weather="rain", power="surge",
                                     rules=["momentum", "pressure", "overtime", "gambit"])
        cases.append(hard)
cases += [one, trial("stack", "2d", "careful"), trial("stack", "2d", "casual", 372), one]
results = probe(cases)
assert results[-4] == results[-1] and results[-2] != results[-1]
assert results[-3]["meanDecisionMs"] < results[-1]["meanDecisionMs"]
assert all(x["meanDecisionMs"] < y["meanDecisionMs"] for x, y in zip(results[:-4:2], results[1:-4:2]))
assert any(x["won"] for x in results)
assert any(x["status"] == "loss" and x["damage"] for x in results[-8:-4])
assert any(x["powers"] for x in results)
targets = []
for platform in ("mobile", "web", "desktop"):
    for profile in ("precise", "careful", "casual", "delayed"):
        sample = trial("sail", "3d", profile)
        sample["spec"]["platform"] = platform
        targets.append(sample)
outcomes = probe(targets)
assert outcomes[4:8] == outcomes[8:]  # Same keyboard/pointer behavior
assert outcomes[1:3] == outcomes[5:7]  # Continuous pointer and touch
assert outcomes[0] != outcomes[4] and outcomes[3] != outcomes[7]  # Discrete key presses
probe([], False)
probe([one] * 65, False)
probe([one, dict(one, profile="unknown")], False)
probe([dict(one, seed=0.25)], False)
bad = trial("duel", "3d", "casual")
bad["spec"]["design"]["target"] = 1000000
probe([bad], False)
bad = trial("sail", "3d", "precise")
bad["spec"]["platform"] = "unknown"
probe([one, bad], False)
bad["spec"].pop("platform")
bad["spec"]["design"].update(complexity=5, tuning=dict(rate=100, center=0, response=121, view=0, glare=0))
probe([bad], False)
print(f"FEEL_TEST_PASS {len(cases) + len(targets)} deterministic controller trials, 7 invalid batches rejected")
PY
