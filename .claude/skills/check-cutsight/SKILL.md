---
name: check-cutsight
description: Build and test all of CutSight on Linux or in a cloud container, without Windows. Use before every push, after changes in src or tests, and when dotnet, cmake or mingw is missing.
---

# Check CutSight

```bash
tools/check.sh            # everything, under a minute once the tools are there
tools/check.sh --branch   # only the commits and files of the branch
```

It installs what is missing (as root on Ubuntu), then runs the core tests, reads every sample, builds the viewer and runs
its tests without a screen, runs the plugin's tests and builds its DLL with mingw. It also stops on commits under Claude's name, on files that must stay out of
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

The tests have no screen: OpenGL, moving the mouse in the 3D view and the look of things have to be seen. The viewer runs on Linux too, with
Xvfb and a window manager such as openbox:

```bash
LIBGL_ALWAYS_SOFTWARE=1 dotnet run --project src/CutSight.Desktop -c Release -- samples/guide-plate.nc --pictures /tmp/pictures --language ro
```

makes pictures of the bar, menus, cards and panels (`--white` for the white theme); without `--pictures` the window stays open. Look at them after a
change of the interface, and at the window in motion after a change of the 3D view. The Windows CI makes the same pictures
(`interface-pictures.zip`, next to the test build) and tries the viewer in the panel of the real Notepad++.

What only Windows shows: a real graphics card, docking, the installer. Tell the maintainer exactly what to try in the test build. MSVC is stricter than
mingw in places; the Windows CI decides.
