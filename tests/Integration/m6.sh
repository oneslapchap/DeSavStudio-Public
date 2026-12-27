#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
dotnet run --no-build --project tests/Catalog
dotnet run --no-build --project tests/Assets
sh tests/Integration/m6-replay.sh
