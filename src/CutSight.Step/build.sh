#!/usr/bin/env bash
# Builds the converter for the packages, on Linux (x86-64), into the folder given:
#
#   src/CutSight.Step/build.sh windows out/step      cutsight-step.exe and the licences of what is in it
#   src/CutSight.Step/build.sh linux out/step-linux  cutsight-step, for every distribution since glibc 2.28 (2018)
#   src/CutSight.Step/build.sh --here                for this computer: target/release/cutsight-step (for the tests)
#
# The first build takes about 20 minutes. Needs rustup, and python3-venv for Linux. For Windows it gets llvm-mingw by itself: with the
# mingw of the distribution the linker keeps every function of the kernel, and the program is three times as large. For Linux it gets
# zig, which links against an old glibc: built with the one of this computer, the program would not start on older systems.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
[ "${1:-}" = --here ] || { [ $# = 2 ] && [[ $1 = windows || $1 = linux ]]; } || { sed -n '2,8p' "$0"; exit 2; }
"$here/fetch.sh"
if [ "$1" = --here ]; then
  cd "$here" && exec cargo build --release --locked
fi
mkdir -p "$2"
out="$(cd "$2" && pwd)"
cd "$here" # rust-toolchain.toml is here
if [ "$1" = linux ]; then
  target=x86_64-unknown-linux-gnu
  zig=0.15.2 zigbuild=0.25.1
  tools="$here/target/zig-$zig-$zigbuild"
  if [ ! -d "$tools" ]; then
    rm -rf "$tools.new"
    python3 -m venv "$tools.new"
    "$tools.new/bin/python" -m pip install -q "ziglang==$zig" "cargo-zigbuild==$zigbuild"
    mv "$tools.new" "$tools"
  fi
  # The Python of the folder is called by its full path: the scripts in bin still name the folder it was made in.
  CARGO_ZIGBUILD_PYTHON_PATH="$tools/bin/python" PATH="$tools/bin:$PATH" cargo zigbuild --release --locked --target $target.2.28
  cp "target/$target/release/cutsight-step" "$out/"
  python3 licences.py $target "$tools" > "$out/cutsight-step-licences.txt"
  exit
fi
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
python3 licences.py $target "$tools" > "$out/cutsight-step-licences.txt"
