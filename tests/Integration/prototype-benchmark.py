"""Time a single Godot child in a disposable project and collect that child's peak RSS."""

import argparse
import json
import os
from pathlib import Path
import resource
import shutil
import subprocess
import sys
import tempfile
import time


ROOT = Path(__file__).resolve().parents[2]
TIMEOUT = 40


def run(work, headless, scene):
    godot = os.getenv("DESAV_GODOT") or os.getenv("GODOT") or "/Applications/Godot.app/Contents/MacOS/Godot"
    project = work / "game"
    home = work / "home"
    temp = work / "tmp"
    for folder in (home, temp, project / "games/prototype", project / "shared"):
        folder.mkdir(parents=True)
    shutil.copyfile(Path(__file__).with_suffix(".gd"), project / "prototype-benchmark.gd")
    for path in ["project.godot", "games/prototype/main.tscn", "shared/player_saves.gd", "shared/offer_preview.gd", "shared/game_sound.gd"]:
        shutil.copyfile(ROOT / "game" / path, project / path)
    for path in (ROOT / "game/games/prototype").glob("*.gd"):
        shutil.copyfile(path, project / "games/prototype" / path.name)

    # Use the same audio autoload as exported games with the silent Dummy output device.
    shutil.copytree(ROOT / "game/shared/sounds", project / "shared/sounds",
                    ignore=shutil.ignore_patterns("*.import", "*.uid"))
    (project / "override.cfg").write_text('[autoload]\nGameSound="*res://shared/game_sound.gd"\n[testing]\ngame_sound=true\n')
    shutil.copyfile(ROOT / "tests/Integration/fixtures/tempest-reach.json", project / "sail.json")
    env = {"HOME": str(home), "DESAV_BENCH_SCENE": scene, "PATH": os.environ["PATH"], "TMPDIR": str(temp),
           "DESAV_BENCH_HOME": str(home), "XDG_DATA_HOME": str(home / "data"),
           "XDG_CONFIG_HOME": str(home / "config"), "XDG_CACHE_HOME": str(home / "cache")}
    options = ["--headless", "--fixed-fps", "60"] if headless else ["--windowed", "--max-fps", "120"]
    command = [godot, *options, "--resolution", "1280x720", "--path", str(project), "--audio-driver", "Dummy",
               "--log-file", str(work / "log"), "--quit-after", "4000", "--script",
               "res://prototype-benchmark.gd", "--", "--spec", "user://benchmark.json"]
    if headless:
        command.append("--structural")

    # Poll the first post-draw marker only during startup. No polling in the measurement window.
    output = work / "stdout"
    with output.open("wb") as stream:
        begin = time.monotonic()
        child = subprocess.Popen(command, env=env, stdout=stream, stderr=subprocess.STDOUT)
        try:
            if not headless:
                marker = home / "drawn"
                while not marker.exists() and child.poll() is None and time.monotonic() - begin < TIMEOUT:
                    time.sleep(0.002)
                first_ms = (time.monotonic() - begin) * 1000
            child.wait(timeout=max(0.01, TIMEOUT - (time.monotonic() - begin)))
        except subprocess.TimeoutExpired:
            raise SystemExit("Godot benchmark exceeded the 40-second limit.")
        finally:
            if child.poll() is None:
                child.kill()
                child.wait()

    lines = output.read_text(errors="replace").splitlines()
    errors = [line for line in lines if "ERROR:" in line or "leaked at exit" in line or "Audio clip unavailable" in line or "res://prototype-benchmark.gd:" in line]
    reports = [line.split(" ", 1)[1] for line in lines if line.startswith("BENCHMARK_RESULT ")]
    if child.returncode or errors or len(reports) != 1:
        for error in (errors[:12] or lines[-8:]):
            print(error.replace(str(work), "<fixture>"), file=sys.stderr)
        raise SystemExit(f"Godot benchmark failed (exit {child.returncode}, {len(reports)} reports).")
    report = json.loads(reports[0])
    if not headless:
        if not marker.exists() or report["mode"] != "native":
            raise SystemExit("No native frame was observed.")
        rss = resource.getrusage(resource.RUSAGE_CHILDREN).ru_maxrss
        report["peak_process_rss_mib"] = round(rss / (1024 ** 2 if sys.platform == "darwin" else 1024), 2)
        report["launch_to_first_draw_ms"] = round(first_ms, 1)
    print(json.dumps(report, sort_keys=True))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--headless", action="store_true", help="Only check the scene and controls with fixed ticks.")
    parser.add_argument("--scene", choices=["expedition", "sail", "city", "race", "duel", "workshop", "glide", "switch", "harvest"], default="expedition")
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="desav-benchmark-") as directory:
        run(Path(directory).resolve(), args.headless, args.scene)
