#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
work_dir=$(mktemp -d)
trap 'rm -rf "$work_dir"' EXIT
cli() {
  dotnet run --no-build --project src/GameFactory.Cli -- "$@"
}
for game in tidal-post clockwork-rain; do
  first=$(cli generate --game "$game" --seed 42)
  second=$(cli generate --game "$game" --seed 42)
  cmp "$first" "$second"
  changed=$(cli generate --game "$game" --seed 43)
  grep -q '"variant": 2' "$first"
  grep -q '"variant": 3' "$changed"
  sed 's/"arcade-input": "1.0.0"/"arcade-input": "2.0.0"/' "$first" > "$work_dir/incompatible.json"
  if cli replay "$work_dir/incompatible.json" --self-test; then
    echo "Incompatible component accepted for $game" >&2
    exit 1
  fi
  cli replay "$first" --self-test > "$work_dir/$game.log" 2>&1 || {
    cat "$work_dir/$game.log"
    exit 1
  }
  cat "$work_dir/$game.log"
  grep -q "GAME_READY $game seed=42" "$work_dir/$game.log"
  grep -q SELF_TEST_PASS "$work_dir/$game.log"
  if grep -E 'SCRIPT ERROR|^ERROR:' "$work_dir/$game.log" |
    grep -Ev "^ERROR: (Could not create directory: '.*/Godot/app_userdata/Lantern Orchard'\.|Error attempting to create data dir: .*/Godot/app_userdata/Lantern Orchard\.|Condition \"ret != noErr\" is true\. Returning: \"\")$"; then
    exit 1
  fi
done
prior=$(cli replay snapshots/m1/lantern-orchard.json --self-test 2>&1)
printf '%s\n' "$prior" | grep 'SELF_TEST_PASS'
test "$(cli console ads OFF complete:round)" = "ads=OFF rewards=0 sdk_requests=0"
test "$(cli console ads TEST complete:round complete:round cancel:other complete:other timeout:last)" = "ads=TEST rewards=1 sdk_requests=0"
if dotnet run --configuration Release --no-build --project src/GameFactory.Cli -- console ads TEST complete:round; then
  echo 'Development console accepted by Release' >&2
  exit 1
fi
dotnet run --configuration Release --no-build --project src/GameFactory.Cli -- components > "$work_dir/release-ready.log"
grep -q 'lantern-orchard' "$work_dir/release-ready.log"
echo 'M2 game integration passed'
