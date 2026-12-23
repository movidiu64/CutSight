<div align="center">

<img src="docs/logo.svg" width="88" alt="CutSight logo">

# CutSight

**See the cut before the machine does.**
G-code simulator for 3-axis milling and Sodick / Charmilles / Fanuc wire EDM (2 and 4 axes, taper), with live Notepad++ integration.

[![License: GPL-3.0](https://img.shields.io/badge/license-GPL--3.0-blue)](LICENSE)
[![Release](https://img.shields.io/github/v/release/movidiu64/CutSight)](https://github.com/movidiu64/CutSight/releases/latest)
[![Buy me a coffee](https://img.shields.io/badge/Buy%20me%20a%20coffee-ovidiu64-FFDD00?logo=buymeacoffee&logoColor=black)](https://buymeacoffee.com/ovidiu64)

</div>

CutSight shows what a CNC program will do while you edit it. Keep writing G-code in Notepad++; the CutSight window redraws the toolpath as you type, highlights the moves of the line under the caret, and takes you to the right line when you click a move in 3D. It is meant for machinists and programmers who edit programs by hand and want to see the result before the first cut.

**[Guide](https://movidiu64.github.io/CutSight/)** ([în română](https://movidiu64.github.io/CutSight/ro/)): installing, first steps, and what each part does.

> [!WARNING]
> **Check every program yourself before you run it on a machine.** CutSight is made after the manuals of the controls, but it can have errors, a manual can be read wrongly, and your machine can have other settings, offsets and options than those CutSight assumes. A program that looks right here can still break a tool, a part or a machine, or hurt someone.
>
> CutSight is a help for checking, not a proof. It comes without any warranty, and its author and contributors accept no liability for damage of any kind caused by errors in it or by wrong interpretation of a program, a manual or a result, to the extent the law allows (sections 15 and 16 of the [license](LICENSE)). Whoever runs a program is responsible for it.

> **Status: early development.** Backplot, cutter compensation, material removal, tool models, comparison with an STL or another program, and Sodick, Charmilles and Fanuc wire simulation are available. Machine kinematics are still pending. See the [roadmap](docs/roadmap.md).

## Features

- 🎨 **G-code colouring in Notepad++**: G0/G1/G2-G3/G40-G49, M-codes, axes, arc centres, feed/speed, tools, comments and macros each in their own colour; editable in the Style Configurator.
- 🔗 **Live Notepad++ link**: the viewer follows the active document and the caret; a click on a move in 3D moves the caret to its line, and the lines of the current operation are marked in the margin.
- ✏️ **Editing tools**: number the lines or remove the numbers (jumps follow), arcs R ↔ I J K, shift of the origin. The changes are shown first, the path is checked to be the same, and one Undo in Notepad++ takes them back.
- 🎬 **Tool simulation**: a 3D tool and holder run along the path at a chosen speed; step move by move, scrub the whole program, and let the Notepad++ caret follow the tool. Holders of your own (`D32 L50 D50 L30`), checked against stock and fixture; a double click on an operation shows only its path.
- ⌨️ **Viewer keys**: Space play/pause, ← → step, Home/End, Esc stop, F fit, 1–4 views, + / − speed, C path colours (motion, feed, tool), M stock (material removal), D measure, I fold the information panel, O fold the operations panel.
- 🧭 **3D backplot**: rapids dashed, feed moves and arcs in their own colours, orbit/pan/zoom, standard views, fit.
- 🎛️ **Control found from the program**: Heidenhain ISO and Klartext (.h), MAHO Philips 432, LinuxCNC, Haas, Sodick, Charmilles or Fanuc wire, or Fanuc / Haas when nothing tells them apart. The control's button in the bar shows what was found and lets you choose another one; the choice is kept for that file and the Notepad++ tips follow it.
- 📐 **Real G-code interpretation**: modal state, G17/G18/G19 arcs with I/J/K or R (including R < 0), helices, G90/G91, G90.1/G91.1, G20/G21, Fanuc numbers without a decimal point (optional).
- 🛠️ **Cutter radius compensation**: G41/G42 computed with look-ahead, so you see the real tool-centre path next to the programmed contour, and get an error where the tool does not fit. The radius comes from G10 L12 or the tool comment, e.g. `(T1 D10 FLAT END MILL)`.
- 🧵 **Wire passes**: each contour with its roughing, finishing passes and tabs, how much every pass takes and leaves, shown or hidden one by one, with the stock after any of them.
- 📏 **Measuring**: points, lines and arcs of the program as in CAD, walls and pockets of the stock; dimensions kept in the view with their nominal (`30 ±0.02`, `30 H7`) and deviation, measured again as the program is edited.
- 🩺 **Program checks**: arcs whose end point is off the circle, R too small for the chord, feed moves without F, conflicting codes; everything the simulator does not handle yet is listed instead of silently guessed.
- ⏱️ **Summary**: feed and rapid length, run-time estimate, size of the toolpath.
- 📄 **Setup sheet**: a PDF for the machine with the part, the stock and its zero, tools with holders, operations or wire passes, times and open problems.

## Simulation assumptions

- A program can bring its own setup in comments, e.g. `(CUTSIGHT STOCK X0 Y0 Z-20 X100 Y80 Z0)` or `(CUTSIGHT T1 D10 FL30)`: stock, tools, work offsets, wire and control. They win over the viewer's settings for that program; see [docs/settings-in-comments.md](docs/settings-in-comments.md).
- Automatic stock is the blank written in the program (Heidenhain BLK FORM or G30 / G31, Philips G99) when the program cuts into it; without one it is estimated around the cuts. A blank at least four times larger than the cuts in both X and Y (and by 200 mm or more) is taken for a size that every program gets: the stock goes around the cuts, and Stock setup has the whole blank one click away. With an estimated stock, a flat XY drawing at Z0 traces the surface without removing material. Set the actual stock bounds to check a different setup. Click an arc for its radius, diameter, sweep, length and centre in the active plane.

- In **Machine setup → Wire EDM**, enter wire diameter and radial spark gap in mm. The cut width is diameter plus twice the gap. H controls path compensation separately, so a finishing allowance can remain on a rough pass. With diameter blank and gap zero, CutSight estimates the cut width from twice the absolute H value.
- Where F is missing, wire time uses the configured estimate (default 3 mm/min). The feed is taken as the average of a contour with all its passes, its length counted once (150 mm at 2 mm/min are 75 minutes for three passes together); it can be given by number of passes (`P3 F2`), for a cutting condition (`C001 F2.5`), or meant for each pass; the condition tables in a program do not predict them. Generic G04 uses seconds for X or decimal P and milliseconds for integer P. Heidenhain ISO G04 F uses seconds.
- Milling shows tool-tip coordinates. Machine H length compensation is incomplete. Check diagnostics and verify programs on the intended control.
- The Notepad++ link accepts documents up to 64 MiB. Larger documents clear the view and report the limit.

## Controls

How far each control is checked. Every code is listed, with its source, in [docs/controls](docs/controls/README.md).
**Confirmed** is the share of what CutSight simulates that matches the control's manual (✅); a simplified code (⚠️) and a code known only from how programs for the control are written (🔸) count half. **Simulated** is the share of the listed codes CutSight simulates at all, the rest (❌) being left out with a message in the program.

| Control | Confirmed | Simulated | ✅ | ⚠️ | 🔸 | ❔ | ❌ |
|---|---|---|---|---|---|---|---|
| [Haas mills (NGC)](docs/controls/haas-mill.md) | **93 %** | 83 % | 39 | 6 | 0 | 0 | 9 |
| [MAHO / Philips 432](docs/controls/philips-432.md) | **93 %** | 88 % | 33 | 5 | 0 | 0 | 5 |
| [HEIDENHAIN TNC 640, ISO and Klartext](docs/controls/heidenhain-iso.md) | **91 %** | 84 % | 86 | 13 | 3 | 1 | 19 |
| [LinuxCNC](docs/controls/linuxcnc.md) | **88 %** | 86 % | 39 | 10 | 0 | 1 | 8 |
| [Sodick wire EDM, LN2W](docs/controls/sodick-wire.md) | **81 %** | 92 % | 26 | 5 | 0 | 4 | 3 |
| [Charmilles Robofil wire EDM, ISO](docs/controls/charmilles-wire.md) | **73 %** | 92 % | 14 | 4 | 0 | 4 | 2 |
| [Fanuc 0i-F / 31i-B milling](docs/controls/fanuc-mill.md) | **65 %** | 96 % | 10 | 8 | 6 | 2 | 1 |
| [Fanuc wire EDM (ROBOCUT)](docs/controls/fanuc-wire.md) | **62 %** | 93 % | 8 | 0 | 0 | 5 | 1 |

The Fanuc page lists mostly what CutSight simulates, so its Simulated share is not complete coverage. The figures come from `python tools/control_status.py`.

Still to check:

- **HEIDENHAIN**: a move with an undefined Q (the control does not make it; CutSight reads 0), and the older cycles G83 / G85, which are in the Cycle Programming manual (read as programs have them).
- **Haas**: the way between the strokes in G150 pockets, and the G73 back-off between pecks (Setting 22, fixed at 0.5 mm here).
- **Philips 432**: the G41 / G42 start-up and the G40 end at the intersection of the offset moves (drawn at right angles), the machine constants behind G73 A4= (factor or percentage, tool axis scaled or not) and I of G87 / G89.
- **LinuxCNC**: the lead-in of G41 / G42 (drawn at right angles to the first move), the knots of G5.2 / G5.3 curves; the machine's own values (INI file, HAL, stored offsets) are not known.
- **Fanuc**: the rules of `,C` / `,R` corners and the order in which GOTO looks for a block number, macro argument specification II (repeated I / J / K), the interference check between blocks further apart (No. 19625) and the circular angle check, G28 / G30 to the machine's reference position.
- **Charmilles wire**: the D offsets are in the machine's table, so every D is drawn as half the wire (Ø0.25, or a (D0.30) comment) plus the gap; taper (A with G28–G30) against a program that ran, G38 / G39 at the start / end of the segment, and how the offset works with twist (G32) are not confirmed.
- **Fanuc wire**: no operator's manual has been read yet; the page rests on a Fanuc patent and on programs that owners published. The side G51 / G52 lean to, G10 P R, numbers without a point and M15 are to be checked.
- **Sodick wire**: numbers without a point in metric (the Mark 25 manual gives only 4-place inch), the G148–G749 machine settings and the other FLAG words are not in the manuals; the way G141 / G142 blocks are written (`XY : XY`) is not checked against the manual; the full LN2W programming manual is still to be found.

## Quick start

Choose one Windows x64 ZIP from [Releases](https://github.com/movidiu64/CutSight/releases).

| Package | What you need |
|---|---|
| `CutSight-<version>-win-x64.zip` | Notepad++ x64 and the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0). Smallest download. |
| `CutSight-<version>-plugin-portable-win-x64.zip` | Notepad++ x64. Includes the same viewer and .NET runtime as the full portable package. |
| `CutSight-<version>-portable-win-x64.zip` | Includes portable Notepad++ x64, the plugin, viewer and .NET runtime. |

**With an existing editor** close Notepad++ and copy the entire `CutSight` folder from either plugin ZIP into its `plugins` folder. Check that you have `plugins\CutSight\CutSight.dll` and `plugins\CutSight\viewer\CutSight.exe`. When switching packages, move the old CutSight folder out of `plugins` first to avoid mixing runtime files. Restart Notepad++.

**With the full portable ZIP** unzip anywhere you can write and start `Notepad++\notepad++.exe`. No installation or admin rights are needed. See `PORTABLE.txt` in the ZIP.

Open a program and click **CutSight** in the toolbar or **CutSight → CutSight viewer** in the menu. The viewer opens next to the text. Click the same button to hide it.

Prefer a separate window (a second monitor, say)? Untick **CutSight → Dock viewer next to the text**. In its own window, **On top** (or T) keeps the viewer in front of every other window. The viewer also runs on its own: start `CutSight.exe` and open a file (Ctrl+O), or drag one onto it. With Notepad++ connected, a file opened in the viewer opens in Notepad++ too.

CutSight speaks English and Romanian. It follows the language of Windows; **Settings** (the gear on the bar) has the choice, with the size of the texts and the direction of the mouse wheel.

**Updates** are in the same card. Once a day at most, CutSight asks GitHub for the list of versions, and a dot on the gear says that there is a newer one; **Update and restart** downloads it, checks it and puts it in place of the old one, with the plugin of Notepad++ too (which is used after Notepad++ is started again). *Finished versions* or *Test builds* says which ones are offered. Nothing about you or your programs is sent, and the look at the start can be turned off.

**Claude and other AI programs** on the same computer can use the open window, if you allow it in Settings: open a program, read its messages, move the simulation and take pictures of it, but not change it. See [docs/ai-tools.md](docs/ai-tools.md).

| In the 3D view | |
|---|---|
| Left drag | Orbit |
| Right or middle drag, Shift + left drag | Pan |
| Wheel | Zoom at the cursor |
| Click a move | Go to its line in Notepad++ |
| F · 1 · 2 · 3 · 4 | Fit toolpath and visible stock · Iso · Top · Front · Right |
| Shift+F or Shift+click Fit | Frame the stock without distant retracts. Falls back to the full path if no stock is defined. |
| Space · ← / → · Home / End · Esc | Play/pause · Previous/next move · Start/end · Hide the tool |

## Documentation

- [Architecture](docs/architecture.md): the parts and how they talk.
- [Bridge protocol](docs/bridge-protocol.md): the messages between Notepad++ and the viewer.
- [CutSight for AI programs](docs/ai-tools.md): how Claude and others use the open window (MCP).
- [Roadmap](docs/roadmap.md): what comes next.

The [changelog](CHANGELOG.md) lists what changed in each version.

## Development

| Part | Stack |
|---|---|
| `src/CutSight.Core` | C# / .NET 10: interpreter, geometry, bridge protocol (no UI) |
| `src/CutSight.App` | WPF + OpenTK (GLWpfControl), OpenGL 3.3 |
| `src/CutSight.NppBridge` | C++17 Notepad++ plugin, CMake, no dependencies |
| `tests/CutSight.Core.Tests` | xUnit |

Requirements: .NET 10 SDK, Visual Studio 2022 (17.12+) or newer with the C++ workload, CMake 3.20+.

```sh
dotnet test tests/CutSight.Core.Tests
dotnet run --project src/CutSight.App -- samples/mill-3axis-pocket-profile.nc

cmake -S src/CutSight.NppBridge -B build-npp -A x64
cmake --build build-npp --config Release
ctest --test-dir build-npp -C Release
```

To try the plugin, copy `build-npp/Release/CutSight.dll` to `plugins\CutSight\CutSight.dll` in a Notepad++ (a portable copy is handy) and the published viewer to `plugins\CutSight\viewer\`.

## Support

CutSight is free and has no ads or telemetry. If it saves you time, you can [buy me a coffee](https://buymeacoffee.com/ovidiu64) ☕. Bug reports and ideas in [Issues](https://github.com/movidiu64/CutSight/issues) help just as much; sample programs that CutSight gets wrong are especially welcome.

## Contributing

Issues and pull requests are welcome; please read [CONTRIBUTING.md](CONTRIBUTING.md) first, including the license terms for contributions.

## License

CutSight is free software under the [GNU General Public License v3.0](LICENSE). You can use, study, modify and share it freely. If you distribute it, modified or not, you must make the source code available under the same license.

Both portable packages include the .NET runtime (MIT). The full package also includes Notepad++ unchanged (GPL-3.0), with its license files and a source link in `PORTABLE.txt`.

The connection for AI programs uses the [MCP C# SDK](https://github.com/modelcontextprotocol/csharp-sdk) (Apache-2.0).

The Notepad++ plugin is compiled against headers from [Notepad++](https://github.com/notepad-plus-plus/notepad-plus-plus) (GPL-3.0) and [Scintilla](https://www.scintilla.org/) (Scintilla license); see `src/CutSight.NppBridge/third_party`.

© 2026 Ovidiu ([movidiu64](https://github.com/movidiu64))
