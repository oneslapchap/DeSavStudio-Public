#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
work_dir=$(mktemp -d)
trap 'rm -rf "$work_dir"' EXIT
dotnet run --no-build --project tests/Routing
dotnet run --no-build --project tests/Providers
dotnet run --no-build --project tests/Attempts
dotnet run --no-build --project tests/Development
dotnet run --no-build --project tests/Generation -- "$work_dir/fake-candidate.json"
dotnet run --no-build --project src/GameFactory.Generation.Tool -- plan contracts/m4/job.dry-run.example.json > "$work_dir/plan.json"
grep -q '"eligible": false' "$work_dir/plan.json"
dotnet run --no-build --project src/GameFactory.Cli -- replay "$work_dir/fake-candidate.json" --self-test > "$work_dir/play.log" 2>&1 || {
  cat "$work_dir/play.log"
  exit 1
}
cat "$work_dir/play.log"
grep -q 'SELF_TEST_PASS' "$work_dir/play.log"
if grep -E 'SCRIPT ERROR|^ERROR:' "$work_dir/play.log" |
  grep -Ev "^ERROR: (Could not create directory: '.*/Godot/app_userdata/Lantern Orchard'\.|Error attempting to create data dir: .*/Godot/app_userdata/Lantern Orchard\.|Condition \"ret != noErr\" is true\. Returning: \"\")$"; then
  exit 1
fi
echo 'M4 offline integration passed'
