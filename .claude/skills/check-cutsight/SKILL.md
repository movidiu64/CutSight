---
name: check-cutsight
description: Build and test all of CutSight on Linux or in a cloud container, where the viewer cannot run. Use before every push, after changes in src or tests, and when dotnet, cmake or mingw is missing.
---

# Check CutSight

```bash
tools/check.sh            # everything, under a minute once the tools are there
tools/check.sh --branch   # only the commits and files of the branch
```

It installs what is missing (as root on Ubuntu), then runs the core tests, reads every sample, compiles the viewer, runs
the plugin's tests and builds its DLL with mingw. It also stops on commits under Claude's name, on files that must stay out of
the repository and on an old Controls table in the README. `look` lines are for you to judge. Logs are in `build-check/`.

While working on something, run only its tests:

```bash
dotnet test tests/CutSight.Core.Tests -c Release --filter "FullyQualifiedName~HeidenhainPattern"
```

- `ExpectedMovesTests` failed: it shows the moves that changed. If they were meant to, renew the files and check them again:
  [tests/programs](../../../tests/programs/README.md).
- `BridgeServerTests.Viewer_accepts_a_new_editor_after_a_disconnect` sometimes times out on Linux, on `main` too. The
  script says `known` when it is the only one that failed. Any other failure is real.
- The branch part compares with `origin/main`: `git fetch origin main` first, with the whole history (`--unshallow`).

## What it cannot tell

The viewer does not run here: XAML that fails when it loads, OpenGL, docking and the look of things show up only on Windows. The
Windows CI starts it without the 3D view (`CutSight.exe file --pictures folder --language ro`) and keeps pictures of the bar, menus,
cards and panels in `interface-pictures.zip`, next to the test build: look at them after a change of the interface. After
changes in `src/CutSight.App`, check that every `StaticResource` and handler named in the XAML exists, and tell the
maintainer exactly what to try in the test build. MSVC is stricter than mingw in places; the Windows CI decides.
