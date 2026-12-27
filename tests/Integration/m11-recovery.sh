#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
work_dir=$(mktemp -d)
trap 'rm -rf "$work_dir"' EXIT
base=d90287f
expected=55e1f512247d29e550958db7a6d4f8f7df3a21cbf3e8e2ceab819ce6310718d6
git archive "$base" game release/lantern-orchard scripts/release/candidate.py > "$work_dir/baseline.tar"
mkdir "$work_dir/baseline"
tar -xf "$work_dir/baseline.tar" -C "$work_dir/baseline"
archive="$work_dir/restored-m10.zip"
python3 "$work_dir/baseline/scripts/release/candidate.py" "$archive" > "$work_dir/digest.txt"
read -r digest file < "$work_dir/digest.txt"
test "$digest" = "$expected"
printf '%s\n' "M11_RECOVERY_PASS base=$base previous_local_candidate=$digest"
