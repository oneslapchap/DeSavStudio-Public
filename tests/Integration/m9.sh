#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
dotnet run --no-build --project tests/Monetization
dotnet run --no-build --project tests/Policy
dotnet run --no-build --project tests/Purchases
printf '%s\n' M9_LOCAL_MONETIZATION_PASS
