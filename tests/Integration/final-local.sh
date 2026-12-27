#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
work_dir=$(mktemp -d)
trap 'rm -rf "$work_dir"' EXIT
dotnet run --no-build --project tests/FinalSmoke -- "$work_dir/recovered.json"
dotnet run --no-build --project src/GameFactory.Cli -- replay "$work_dir/recovered.json" --self-test > "$work_dir/godot.log" 2>&1 || {
  cat "$work_dir/godot.log"
  exit 1
}
grep -F 'ORCHARD_READY seed=137' "$work_dir/godot.log"
grep -F 'SELF_TEST_PASS' "$work_dir/godot.log"
if grep -q '^SCRIPT ERROR' "$work_dir/godot.log"; then
  cat "$work_dir/godot.log"
  exit 1
fi
printf '%s\n' 'Final restored Godot replay passed'
