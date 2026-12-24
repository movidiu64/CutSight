#!/usr/bin/env bash
# Builds the converter for Windows on Linux (Ubuntu / Debian), with mingw, into the folder given:
#
#   src/CutSight.Step/build.sh out/step      cutsight-step.exe and the licences of what is in it
#   src/CutSight.Step/build.sh --here        for this computer: target/release/cutsight-step (for the tests)
#
# The first build takes about 20 minutes. Needs rustup and, for Windows, the package mingw-w64.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
[ $# = 1 ] || { sed -n '2,7p' "$0"; exit 2; }
"$here/fetch.sh"
if [ "$1" = --here ]; then
  cd "$here" && exec cargo build --release --locked
fi
mkdir -p "$1"
out="$(cd "$1" && pwd)"
cd "$here" # rust-toolchain.toml is here
target=x86_64-pc-windows-gnu
cargo build --release --locked --target $target
cp "target/$target/release/cutsight-step.exe" "$out/"
python3 licences.py > "$out/cutsight-step-licences.txt"
