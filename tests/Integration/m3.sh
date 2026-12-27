#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
work_dir=$(mktemp -d)
trap 'rm -rf "$work_dir"' EXIT
dotnet run --no-build --project tests/Storage
dotnet run --no-build --project tests/Library -- "$work_dir/restored-game.json"
dotnet run --no-build --project src/GameFactory.Cli -- replay "$work_dir/restored-game.json" --self-test > "$work_dir/replay.log" 2>&1 || {
  cat "$work_dir/replay.log"
  exit 1
}
cat "$work_dir/replay.log"
grep -q 'SELF_TEST_PASS' "$work_dir/replay.log"
if grep -E 'SCRIPT ERROR|^ERROR:' "$work_dir/replay.log" |
  grep -Ev "^ERROR: (Could not create directory: '.*/Godot/app_userdata/Lantern Orchard'\.|Error attempting to create data dir: .*/Godot/app_userdata/Lantern Orchard\.|Condition \"ret != noErr\" is true\. Returning: \"\")$"; then
  exit 1
fi
echo 'M3 library integration passed'
