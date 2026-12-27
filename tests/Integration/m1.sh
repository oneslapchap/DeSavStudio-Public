#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
work_dir=$(mktemp -d)
trap 'rm -rf "$work_dir"' EXIT
cli() {
  dotnet run --no-build --project src/GameFactory.Cli -- "$@"
}
first=$(cli generate --seed 42)
second=$(cli generate --seed 42)
different=$(cli generate --seed 43)
cmp "$first" "$second"
if cmp -s "$first" "$different"; then
  echo 'Different seed repeated the entire manifest' >&2
  exit 1
fi
if cli validate contracts/invalid-path.json --repair > "$work_dir/invalid.log" 2>&1; then
  echo 'Unsafe manifest accepted' >&2
  exit 1
fi
sed 's/"dangerLimit": 5/"dangerLimit": 8/' contracts/lantern-orchard.seed-42.json > "$work_dir/recoverable.json"
if cli validate "$work_dir/recoverable.json" > "$work_dir/no-repair.log" 2>&1; then
  echo 'Invalid danger limit accepted without repair' >&2
  exit 1
fi
fixed=$(cli validate "$work_dir/recoverable.json" --repair)
cli validate "$fixed" > "$work_dir/revalidated.log"
cli replay "$first" --self-test > "$work_dir/godot.log" 2>&1 || {
  cat "$work_dir/godot.log"
  exit 1
}
cat "$work_dir/godot.log"
grep -q SELF_TEST_PASS "$work_dir/godot.log"
# The macOS sandbox can deny Godot's optional user folder and trust store.
# Reject every other engine or script error.
if grep -E 'SCRIPT ERROR|^ERROR:' "$work_dir/godot.log" |
  grep -Ev "^ERROR: (Could not create directory: '.*/Godot/app_userdata/Lantern Orchard'\.|Error attempting to create data dir: .*/Godot/app_userdata/Lantern Orchard\.|Condition \"ret != noErr\" is true\. Returning: \"\")$"; then
  exit 1
fi
echo 'M1 integration passed'
