#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
work_dir=$(mktemp -d)
trap 'rm -rf "$work_dir"' EXIT
dotnet run --no-build --project tests/Resources
dotnet run --no-build --project tests/Learning
dotnet run --no-build --project tests/Production
printf '%s\n' 'M5 local integration passed'
