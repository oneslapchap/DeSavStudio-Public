#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
work_dir=$(mktemp -d)
trap 'rm -rf "$work_dir"' EXIT
cat > "$work_dir/fixture-godot" <<'GODOT'
#!/bin/sh
set -eu
while [ "$#" -gt 1 ]; do
  if [ "$1" = "--log-file" ]; then
    printf '%s\n' 'SELF_TEST_FAILED fixture assertion' > "$2"
    exit 1
  fi
  shift
done
exit 2
GODOT

cat > "$work_dir/fixture-no-marker" <<'GODOT'
#!/bin/sh
set -eu
while [ "$#" -gt 1 ]; do
  if [ "$1" = "--log-file" ]; then
    : > "$2"
    exit 0
  fi
  shift
done
exit 2
GODOT
chmod +x "$work_dir/fixture-godot" "$work_dir/fixture-no-marker"
export DESAV_FIXTURE_GODOT="$work_dir/fixture-godot"
export DESAV_FIXTURE_GODOT_NO_MARKER="$work_dir/fixture-no-marker"

dotnet build tests/CodexDashboard -m:1 --disable-build-servers -p:NuGetAudit=false -v:q
dotnet run --no-build --project tests/CodexDashboard -- "$PWD" --candidate
