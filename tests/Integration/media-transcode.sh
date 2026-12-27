#!/bin/sh
# Default is a private compiler and rejection check. --native exercises the
# system encoders with a test card and silent PCM only. No game or user data.
set -eu
case "$*" in
    ""|--native) ;;
    *) echo "Use sh $0 [--native]" >&2; exit 2 ;;
esac
root=$(CDPATH= cd -- "$(dirname "$0")/../.." && pwd)
scratch=$(mktemp -d /private/tmp/desav-media.XXXXXXXX)
trap 'rm -rf -- "$scratch"' EXIT
cd "$scratch"
export HOME="$scratch/home" TMPDIR="$scratch/tmp/" CLANG_MODULE_CACHE_PATH="$scratch/modules"
mkdir home tmp modules capture
xcrun swiftc -target "$(uname -m)-apple-macosx13.0" -module-cache-path "$scratch/modules" \
    -O "$root/scripts/media/encode.swift" -o encode

reject() {
    if ./encode --input "$1" --output "$2" >error.log 2>&1 || ! grep -Fq "$3" error.log; then
        cat error.log >&2
        echo "Expected trailer rejection: $3" >&2
        exit 1
    fi
}
movie="$scratch/trailer.mp4"
reject capture "$movie" "Use --input"
printf 'Leave this untouched' > existing.mp4
reject "$scratch/capture" "$scratch/existing.mp4" "fresh output"
test "$(cat existing.mp4)" = "Leave this untouched"
ln -s "$movie" link.mp4
reject "$scratch/capture" "$scratch/link.mp4" "fresh output"
test -L link.mp4

python3 - <<'PY'
from pathlib import Path
import struct
import wave
import zlib

def chunk(tag, data):
    return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data))

w, h = 2796, 1290
top = b"\0" + b"\xcf\x00\x17" * w
bottom = b"\0" + b"\x00\x20\xd7" * w
first = Path("capture/mix00000000.png")
first.write_bytes(b"\x89PNG\r\n\x1a\n"
    + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 2, 0, 0, 0))
    + chunk(b"tEXt", b"Description\0desav-private-fixture")
    + chunk(b"IDAT", zlib.compress(top * (h // 2) + bottom * (h // 2)))
    + chunk(b"IEND", b""))
with wave.open("capture/mix.wav", "wb") as silent:
    silent.setparams((2, 4, 48000, 0, "NONE", "NONE"))
    silent.writeframes(bytes(1600 * 8))
PY
reject "$scratch/capture" "$movie" "22 seconds"
test ! -e "$movie"
echo "MEDIA_PREFLIGHT_PASS compiler, fresh output, symlink, audio duration"
test "$*" = --native || exit 0

python3 - <<'PY'
import os
import wave

# Six trailing frames simulate the game's cleanup after the capture marker.
for n in range(1, 666):
    os.link("capture/mix00000000.png", f"capture/mix{n:08d}.png")
with wave.open("capture/mix.wav", "wb") as silent:
    silent.setparams((2, 4, 48000, 0, "NONE", "NONE"))
    silent.writeframes(bytes(666 * 1600 * 8))
PY
./encode --input "$scratch/capture" --output "$movie" >encoded.log
cat encoded.log
grep -Fq "ENCODE_PASS 1920x886 frames=660 fps=30 seconds=22 video=h264 audio=aac" encoded.log
python3 - <<'PY'
from pathlib import Path
movie = Path("trailer.mp4").read_bytes()
assert 0 < len(movie) < 70 * 1024 * 1024
assert movie[4:8] == b"ftyp" and b"avc1" in movie and b"mp4a" in movie
assert b"desav-private-fixture" not in movie
config = movie.index(b"avcC")
assert movie[config + 5] == 100 and movie[config + 7] == 40
print("MEDIA_TRANSCODE_PASS H.264 High 4.0, AAC, source metadata excluded")
PY
