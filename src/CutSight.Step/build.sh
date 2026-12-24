#!/usr/bin/env bash
# Builds the converter for Windows on Linux (x86-64), into the folder given:
#
#   src/CutSight.Step/build.sh out/step      cutsight-step.exe and the licences of what is in it
#   src/CutSight.Step/build.sh --here        for this computer: target/release/cutsight-step (for the tests)
#
# The first build takes about 20 minutes. Needs rustup. For Windows it gets llvm-mingw by itself: with the mingw of the
# distribution the linker keeps every function of the kernel, and the program is three times as large.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
[ $# = 1 ] || { sed -n '2,8p' "$0"; exit 2; }
"$here/fetch.sh"
if [ "$1" = --here ]; then
  cd "$here" && exec cargo build --release --locked
fi
mkdir -p "$1"
out="$(cd "$1" && pwd)"
cd "$here" # rust-toolchain.toml is here
target=x86_64-pc-windows-gnullvm
mingw=20261215
sum=7f4e94c4c3a22644d55d161c15c3c0cb4aae2373a83af87e460bb8c0af7058be
tools="$here/target/llvm-mingw-$mingw"
if [ ! -d "$tools" ]; then
  mkdir -p target
  curl -sSfL -o target/llvm-mingw.tar.xz \
    "https://github.com/mstorsjo/llvm-mingw/releases/download/$mingw/llvm-mingw-$mingw-ucrt-ubuntu-22.04-x86_64.tar.xz"
  echo "$sum  target/llvm-mingw.tar.xz" | sha256sum -c --quiet
  mkdir "$tools.new"
  tar xf target/llvm-mingw.tar.xz -C "$tools.new" --strip-components=1
  mv "$tools.new" "$tools"
  rm target/llvm-mingw.tar.xz
fi
PATH="$tools/bin:$PATH" \
  CARGO_TARGET_X86_64_PC_WINDOWS_GNULLVM_LINKER=x86_64-w64-mingw32-clang \
  CARGO_TARGET_X86_64_PC_WINDOWS_GNULLVM_RUSTFLAGS="-C target-feature=+crt-static" \
  cargo build --release --locked --target $target
cp "target/$target/release/cutsight-step.exe" "$out/"
python3 licences.py "$tools" > "$out/cutsight-step-licences.txt"
