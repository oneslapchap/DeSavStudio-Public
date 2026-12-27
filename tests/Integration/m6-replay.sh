#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
work_dir=$(mktemp -d)
trap 'rm -rf "$work_dir"' EXIT
cli() {
  dotnet run --no-build --project src/GameFactory.Cli -- "$@"
}
previous=$(cli generate --game tidal-post --seed 42)
candidate=$(cli tidal-input 1.1.0 "$previous")
rollback=$(cli tidal-input 1.0.0 "$candidate")
cmp "$previous" "$rollback"
for lock in previous candidate rollback; do
  case "$lock" in
    previous) manifest=$previous; version=1.0.0 ;;
    candidate) manifest=$candidate; version=1.1.0 ;;
    rollback) manifest=$rollback; version=1.0.0 ;;
  esac
  cli replay "$manifest" --self-test > "$work_dir/$lock.log" 2>&1 || {
    cat "$work_dir/$lock.log"
    exit 1
  }
  grep -F "TIDAL_INPUT_VERSION $version" "$work_dir/$lock.log"
  grep -F 'SELF_TEST_PASS tidal-post' "$work_dir/$lock.log"
done
cli replay snapshots/m1/lantern-orchard.json --self-test > "$work_dir/oldest.log" 2>&1
grep -F 'SELF_TEST_PASS' "$work_dir/oldest.log"
printf '%s\n' M6_REPLAY_PASS
