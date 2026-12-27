#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
# The integration run never opens a window, creates media or touches release files.
python3 scripts/release/capture-orchard.py --check
