#!/usr/bin/env bash
# What the Windows CI checks, as far as Linux can: core tests, viewer (its
# tests, without a screen), plugin (its tests, and the
# DLL with mingw), the samples, the README table, and the commits and files of the branch.
#
#   tools/check.sh            everything, about a minute
#   tools/check.sh --branch   only the commits and files of the branch against origin/main (a second)
#
# Missing tools are installed when it runs as root on Ubuntu / Debian (a cloud container). Logs: build-check/*.log
set -uo pipefail
cd "$(dirname "$0")/.."
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
logs=build-check
mkdir -p "$logs"
failed=0

say() { printf '%-7s %s\n' "$1" "$2"; }
fail() { say FAILED "$1"; failed=1; }

# ---- the branch: who made the commits, and nothing in it that must stay out of the repository
branch() {
  local base bad
  if ! base=$(git merge-base origin/main HEAD 2>/dev/null); then
    fail "branch: no common commit with origin/main (git fetch --unshallow origin main?)"
    return
  fi
  bad=$(git log --format='%h %an <%ae> | %cn <%ce>' "$base..HEAD" | grep -iE 'claude|anthropic')
  [ -z "$bad" ] || fail "commits not under the maintainer's name:"$'\n'"$bad"
  bad=$(git log --format='%h %(trailers:key=Co-Authored-By,key=Claude-Session,separator=%x20)' "$base..HEAD" | grep -iE 'claude|anthropic')
  [ -z "$bad" ] || fail "commit messages with Claude lines:"$'\n'"$bad"
  # Only the kinds of files the project is made of. New programs belong in samples/, tests/programs/ or tests/crashes/.
  bad=$({ git diff --name-only --diff-filter=AR "$base"; git ls-files --others --exclude-standard; } | sort -u \
    | grep -vE '\.(cs|cpp|h|rc|axaml|csproj|sln|props|json|rs|toml|lock|po|md|txt|yml|sh|py|svg|ico|png|ttf|iss|isl|pas|ps1|desktop|xml)$|(^|/)(LICENSE|CMakeLists\.txt|\.git[a-z]+)$|^samples/|^tests/(programs|crashes)/|^site/.*\.(mdx|astro|css|ts|mjs|webp)$')
  [ -z "$bad" ] || fail "files that do not belong in the repository:"$'\n'"$bad"
  bad=$({ git diff --name-only --diff-filter=AR "$base"; git ls-files --others --exclude-standard; } | sort -u | grep -E '^(samples|tests/(programs|crashes))/' | grep -vE '\.(txt|md)$')
  [ -z "$bad" ] || say look "new programs: is their geometry invented?"$'\n'"$bad"
  if ! git diff --quiet "$base" -- src && git diff --quiet "$base" -- CHANGELOG.md; then
    say look "src changed, CHANGELOG.md did not: is there nothing the user sees?"
  fi
  python3 tools/control_status.py > "$logs/status.log"
  while IFS= read -r row; do
    grep -qxF -- "$row" README.md || { fail "README.md: the Controls table is not what tools/control_status.py prints"; break; }
  done < "$logs/status.log"
}

if [ "${1:-}" = --branch ]; then
  branch
  [ $failed = 0 ] && say ok "branch"
  exit $failed
fi

need=()
command -v dotnet > /dev/null || need+=(dotnet-sdk-10.0)
command -v cmake > /dev/null || need+=(cmake)
command -v g++ > /dev/null || need+=(g++)
command -v x86_64-w64-mingw32-g++ > /dev/null || need+=(mingw-w64)
if [ ${#need[@]} -gt 0 ]; then
  if [ "$(id -u)" != 0 ] || ! command -v apt-get > /dev/null; then
    echo "missing: ${need[*]}" >&2
    exit 2
  fi
  echo "installing ${need[*]} …"
  { apt-get update -qq && DEBIAN_FRONTEND=noninteractive apt-get install -y -qq "${need[@]}"; } > "$logs/install.log" 2>&1 \
    || { tail -5 "$logs/install.log"; exit 2; }
fi

tests() {
  dotnet test tests/CutSight.Core.Tests/CutSight.Core.Tests.csproj -c Release --no-build --logger "console;verbosity=minimal"
}
samples() {
  local s
  for s in samples/*.nc samples/three-clampings/*.nc; do
    echo "== $s"
    dotnet run --no-cache tools/inspect.cs -- "$s" --check || return 1
  done
  inspector # after the samples, not beside them: both build the same file
}
# A crash is an error of the inspector however its answer is written, and a JSON has it too.
inspector() {
  local program="$logs/inspector.nc" out
  printf '%s\n' '(CUTSIGHT CONTROL fanuc)' '(CUTSIGHT STOCK X0 Y0 Z-15 X50 Y30 Z0)' '(CUTSIGHT T1 D8 FL20 SO35)' \
    'G21 G90 G17' 'T1 M6' 'G0 X25. Y15. Z20.' 'G0 Z-2.' 'G0 Z20.' 'M30' > "$program"
  for out in '' '--json -' '--csv -' "--json $logs/inspector.json" "--csv $logs/inspector.csv"; do
    # shellcheck disable=SC2086 # two words
    dotnet run --no-cache tools/inspect.cs -- "$program" --stock $out > "$logs/inspector.out" 2> /dev/null
    [ $? = 1 ] || { echo "error: '$out' does not end with 1"; return 1; }
    case "$out" in *json*)
      [ "$out" = '--json -' ] && cp "$logs/inspector.out" "$logs/inspector.json"
      python3 -c 'import json, sys; sys.exit(not any(m["severity"] == "Error" and m["line"] == 7 for m in json.load(open(sys.argv[1]))["messages"]))' "$logs/inspector.json" \
        || { echo "error: '$out' does not have the rapid into the stock"; return 1; } ;;
    esac
  done
  # A shank that rubs in the stock at a feed is one too, when the tool says how long its flutes are.
  printf '%s\n' '(CUTSIGHT CONTROL fanuc)' '(CUTSIGHT STOCK X0 Y0 Z-15 X50 Y30 Z0)' '(CUTSIGHT T1 D8 FL5 SO35)' \
    'G21 G90 G17' 'T1 M6' 'G0 X25. Y15. Z20.' 'G1 Z-9. F100' 'G0 Z20.' 'M30' > "$program"
  dotnet run --no-cache tools/inspect.cs -- "$program" --stock > "$logs/inspector.out"
  [ $? = 1 ] && grep -q '^error .*Shank' "$logs/inspector.out" || { echo "error: a shank in the stock is no error"; return 1; }
}
texts() {
  dotnet run --no-cache tools/texts.cs # every text that people see is translated; it reads the build of the viewer
}
viewer() {
  dotnet test tests/CutSight.Desktop.Tests/CutSight.Desktop.Tests.csproj -c Release --logger "console;verbosity=minimal"
}
plugin_tests() {
  cmake -S src/CutSight.NppBridge -B build-linux && cmake --build build-linux -j4 && ctest --test-dir build-linux --output-on-failure
}
plugin_dll() {
  local name exports
  cmake -S src/CutSight.NppBridge -B build-mingw -DCMAKE_SYSTEM_NAME=Windows -DCUTSIGHT_BUILD_TESTS=OFF \
    -DCMAKE_CXX_COMPILER=x86_64-w64-mingw32-g++ -DCMAKE_RC_COMPILER=x86_64-w64-mingw32-windres \
    && cmake --build build-mingw -j4 || return 1
  exports=$(x86_64-w64-mingw32-objdump -p build-mingw/libCutSight.dll)
  for name in setInfo getName getFuncsArray beNotified messageProc isUnicode GetLexerCount GetLexerName CreateLexer; do
    grep -qw "$name" <<< "$exports" || { echo "missing export: $name"; return 1; }
  done
}

# Core first: all the others use it.
if ! dotnet build tests/CutSight.Core.Tests/CutSight.Core.Tests.csproj -c Release > "$logs/core.log" 2>&1; then
  fail "core does not build:"
  grep -E 'error' "$logs/core.log" | sort -u | head -20
  exit 1
fi
# It builds Core once more: so before the others, not beside them.
if viewer > "$logs/viewer.log" 2>&1; then
  say ok viewer
else
  fail "viewer ($logs/viewer.log)"
  grep -E '\[FAIL\]|error' "$logs/viewer.log" | sort -u | head -20
fi
declare -A pid
for step in tests samples texts plugin_tests plugin_dll; do
  $step > "$logs/$step.log" 2>&1 &
  pid[$step]=$!
done
for step in tests samples texts plugin_tests plugin_dll; do
  if wait "${pid[$step]}"; then
    say ok "$step"
  elif [ $step = tests ] && [ "$(grep -c '\[FAIL\]' "$logs/tests.log")" = 1 ] \
    && grep -q 'Viewer_accepts_a_new_editor_after_a_disconnect \[FAIL\]' "$logs/tests.log"; then
    say known "tests: only Viewer_accepts_a_new_editor_after_a_disconnect failed, which times out on Linux pipes; the Windows CI decides"
  else
    fail "$step ($logs/$step.log)"
    grep -E '\[FAIL\]|error|FAILED|Failed|missing|translated' "$logs/$step.log" | sort -u | head -20
  fi
done
grep -hE '^(Passed|Failed)!' "$logs/tests.log" "$logs/viewer.log"
grep -hE 'warning (CS|CA|MC)[0-9]+' "$logs/core.log" "$logs/viewer.log" | sort -u | head
branch
[ $failed = 0 ] && say ok "all that Linux can check"
exit $failed
