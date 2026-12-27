#!/bin/sh
set -eu
cd "$(dirname "$0")/.."
if [ "$(uname -s)" != Darwin ]; then
    echo 'Start this launcher on macOS.' >&2
    exit 1
fi
python=$(command -v python3 || true)
if [ -z "$python" ] || { [ "$python" = /usr/bin/python3 ] && ! /usr/bin/xcode-select -p >/dev/null 2>&1; }; then
    echo 'Install Apple Command Line Tools with xcode-select --install, then rerun this command.' >&2
    exit 1
fi
exec "$python" -I -B scripts/setup_mac.py "$@"
