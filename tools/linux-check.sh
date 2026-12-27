#!/usr/bin/env bash
# Tries the packages for Linux as people get them: installs the .deb, starts the AppImage, reads a STEP file and answers an AI program.
#
#   tools/linux-check.sh out/CutSight-0.10.0-linux-x64.deb out/CutSight-0.10.0-linux-x64.AppImage [folder for pictures]
#
# For the CI or a cloud container: it installs and removes the package cutsight. Needs xvfb, binutils and python3.
set -euo pipefail
[ $# -ge 2 ] || { sed -n '2,7p' "$0"; exit 2; }
deb="$(realpath "$1")" image="$(realpath "$2")"
cd "$(dirname "$0")/.."
work="$(mktemp -d)"
root=()
[ "$(id -u)" = 0 ] || root=(sudo)
finish() {
  "${root[@]}" apt-get remove -y -qq cutsight > /dev/null 2>&1 || true
  rm -rf "$work"
}
trap finish EXIT
pictures="$(realpath -m "${3:-$work/pictures}")"
export HOME="$work/home" LIBGL_ALWAYS_SOFTWARE=1
mkdir -p "$HOME"
fail() { echo "FAILED: $*" >&2; exit 1; }

"${root[@]}" env DEBIAN_FRONTEND=noninteractive apt-get install -y -qq "$deb" > "$work/apt.log" 2>&1 || { tail -20 "$work/apt.log"; fail "the .deb was not installed"; }
echo "installed: $(dpkg-query -W -f '${Package} ${Version}, ${Installed-Size} KB' cutsight)"
desktop-file-validate /usr/share/applications/cutsight.desktop || fail "cutsight.desktop"

# The oldest system it starts on: the newest symbols of glibc that its programs and libraries ask for.
newest=$(find /usr/lib/cutsight -type f \( -name '*.so' -o -name CutSight -o -name cutsight-step \) -exec objdump -T {} + 2> /dev/null | grep -oE 'GLIBC_[0-9.]+' | sort -uV | tail -1)
[ "$(printf '%s\n' GLIBC_2.28 "$newest" | sort -V | tail -1)" = GLIBC_2.28 ] || fail "needs $newest, the package says 2.28"
echo "needs $newest"

/usr/lib/cutsight/cutsight-step samples/guide-plate.step "$work/plate.stl" > "$work/step.json" || fail "cutsight-step"
python3 -I -c 'import json, sys; r = json.load(open(sys.argv[1])); assert r["bodies"][0]["closed"] and not r["problems"], r' "$work/step.json" || fail "the STEP file was not read whole"
echo "STEP: $(cat "$work/step.json")"

# The viewer makes pictures of all its pages, checks itself and ends with 0.
start() { # name, language, program, command
  local folder="$pictures/$2-$1"
  timeout 300 xvfb-run -a -s '-screen 0 1600x1000x24' "$4" "samples/$3.nc" --pictures "$folder" --language "$2" > "$work/$1.log" 2>&1 \
    || { cat "$folder/error.txt" "$work/$1.log" 2> /dev/null; fail "$1 did not run"; }
  echo "$1: $(find "$folder" -name '*.png' | wc -l) pictures"
}
start deb ro guide-plate cutsight &
installed=$!
start appimage en turn-shaft-fanuc "$image" &
wait $! || exit 1
wait $installed || exit 1

# An AI program starts it with --mcp and talks to it on the standard input and output.
for program in cutsight "$image"; do
  answer=$({ echo '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"check","version":"1"}}}'; sleep 5; } \
    | timeout 60 "$program" --mcp 2> "$work/mcp.log" | head -1)
  grep -q '"serverInfo"' <<< "$answer" || { cat "$work/mcp.log"; fail "$program --mcp answered: $answer"; }
done
echo "--mcp: answers"
