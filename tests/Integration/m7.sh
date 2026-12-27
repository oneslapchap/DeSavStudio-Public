#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
work_dir=$(mktemp -d)
trap 'rm -rf "$work_dir"' EXIT
dotnet run --no-build --project tests/Playtesting -- --evidence "$work_dir"
dotnet run --no-build --project src/GameFactory.Cli -- generate --game lantern-relay --seed 42 --self-test > "$work_dir/relay.log" 2>&1 || {
  cat "$work_dir/relay.log"
  exit 1
}
grep 'SELF_TEST_PASS' "$work_dir/relay.log"
sed 's/"variant":2/"variant":2,"script":"..\/unknown.gd"/' contracts/m7/lantern-relay.seed-42.json > "$work_dir/unsafe.json"
if dotnet run --no-build --project src/GameFactory.Cli -- replay "$work_dir/unsafe.json" --self-test; then
  echo 'Unsafe executable data was accepted' >&2
  exit 1
fi
godot="${GODOT:-/Applications/Godot.app/Contents/MacOS/Godot}"
for outcome in goal random-loss; do
  replay="$work_dir/lantern-relay.$outcome.json"
  python3 - "$replay" "$work_dir/$outcome.manifest.json" <<'PYTHON'
import json
from pathlib import Path
import sys
replay = json.loads(Path(sys.argv[1]).read_text())
manifest = json.loads(Path("contracts/m7/lantern-relay.seed-42.json").read_text())
manifest.update(seed=replay["seed"], variant=replay["variant"])
Path(sys.argv[2]).write_text(json.dumps(manifest))
PYTHON
  "$godot" --headless --path game --quit-after 600 --log-file "$work_dir/$outcome.godot.log" \
    res://games/lantern-relay/main.tscn -- --spec "$work_dir/$outcome.manifest.json" --replay "$replay" > "$work_dir/$outcome.log" 2>&1 || {
      cat "$work_dir/$outcome.log"
      exit 1
  }
  case "$outcome" in
    goal) expected=won ;;
    random-loss) expected=lost ;;
  esac
  grep '^RELAY_REPLAY_RESULT ' "$work_dir/$outcome.log" | grep -E '"outcome":[[:space:]]*"'$expected'"'
done
sh tests/Integration/m7-visual.sh
printf '%s\n' M7_DATA_ONLY_PASS
