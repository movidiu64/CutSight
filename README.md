<div align="center">

<img src="docs/logo.svg" width="88" alt="CutSight logo">

# CutSight

**See the cut before the machine does.**
G-code simulator for 3, 4 and 5-axis milling, Fanuc / Haas turning and Sodick / Charmilles / Fanuc wire EDM (2 and 4 axes, taper), live in Notepad++ or with its own editor.

[![License: GPL-3.0](https://img.shields.io/badge/license-GPL--3.0-blue)](LICENSE)
[![Windows build](https://github.com/movidiu64/CutSight/actions/workflows/windows.yml/badge.svg?branch=main)](https://github.com/movidiu64/CutSight/actions/workflows/windows.yml?query=branch%3Amain)
[![Release](https://img.shields.io/github/v/release/movidiu64/CutSight)](https://github.com/movidiu64/CutSight/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/movidiu64/CutSight/total)](https://github.com/movidiu64/CutSight/releases)
[![Buy me a coffee](https://img.shields.io/badge/Buy%20me%20a%20coffee-ovidiu64-FFDD00?logo=buymeacoffee&logoColor=black)](https://buymeacoffee.com/ovidiu64)

<img src="docs/window.png" width="900" alt="The CutSight window: a plate being milled, with its program on the left, the operations beside it, the panel on the right and the time bar in the colours of the tools below">

</div>

CutSight shows what a CNC program will do while you edit it. Write G-code in Notepad++, or in the editor that CutSight has itself; the 3D view redraws the toolpath as you type, highlights the moves of the line under the caret, and takes you to the right line when you click a move in 3D. It is meant for machinists and programmers who edit programs by hand and want to see the result before the first cut.

**[Guide](https://movidiu64.github.io/CutSight/)** ([în română](https://movidiu64.github.io/CutSight/ro/)): installing, first steps, and what each part does.

> [!WARNING]
> **Check every program yourself before you run it on a machine.** CutSight is made after the manuals of the controls, but it can have errors, a manual can be read wrongly, and your machine can have other settings, offsets and options than those CutSight assumes. A program that looks right here can still break a tool, a part or a machine, or hurt someone.
>
> CutSight is a help for checking, not a proof. It comes without any warranty, and its author and contributors accept no liability for damage of any kind caused by errors in it or by wrong interpretation of a program, a manual or a result, to the extent the law allows (sections 15 and 16 of the [license](LICENSE)). Whoever runs a program is responsible for it.

> **Status: early development.** Backplot, cutter compensation, material removal in 3 to 5 axes, tool models, comparison with a model (STEP or STL) or another program, turning on Fanuc and Haas lathes, and Sodick, Charmilles and Fanuc wire simulation are available. See the [roadmap](docs/roadmap.md).

## Quick start

Take `CutSight-<version>-setup-win-x64.exe` from [Releases](https://github.com/movidiu64/CutSight/releases) and start it. It finds your Notepad++ (x64) and puts the plugin in it, or installs CutSight with its own editor, the code and the 3D view in one window. Everything needed is inside, .NET too. A CutSight folder that you copied there by hand is replaced; your settings stay. The installer is not signed with a paid certificate, so Windows may warn about an unknown publisher: **More info → Run anyway**.

On **Linux** see [below](#linux). Without an installation, choose one of the ZIPs:

| Package | What you need |
|---|---|
| `CutSight-<version>-win-x64.zip` | Notepad++ x64 and the [.NET 10 Runtime](https://dotnet.microsoft.com/download/dotnet/10.0). Smallest download. |
| `CutSight-<version>-plugin-portable-win-x64.zip` | Notepad++ x64. Includes the same viewer and .NET runtime as the full portable package. |
| `CutSight-<version>-portable-win-x64.zip` | Includes portable Notepad++ x64, the plugin, viewer and .NET runtime. |

**With an existing editor** close Notepad++ and copy the entire `CutSight` folder from either plugin ZIP into its `plugins` folder. Check that you have `plugins\CutSight\CutSight.dll` and `plugins\CutSight\viewer\CutSight.exe`. When switching packages, move the old CutSight folder out of `plugins` first to avoid mixing runtime files. Restart Notepad++.

**With the full portable ZIP** unzip anywhere you can write and start `Notepad++\notepad++.exe`. No installation or admin rights are needed. See `PORTABLE.txt` in the ZIP.

Open a program and click **CutSight** in the toolbar or **CutSight → CutSight viewer** in the menu. The viewer opens next to the text. Click the same button to hide it.

Prefer a separate window (a second monitor, say)? Untick **CutSight → Dock viewer next to the text**. In its own window, **On top** (or T) keeps the viewer in front of every other window. A file opened in the viewer opens in Notepad++ too.

A CutSight that you start by itself is apart from Notepad++, also while that is open: it has its own editor and its own files.

**Without Notepad++** start CutSight and open a file (Ctrl+O), or drag one onto it. The program is beside the 3D view, in an editor for CNC programs.

### Linux

It is CutSight with its own editor; Notepad++ is not there. For 64-bit PCs, with a graphics card that has OpenGL 3.3 and a system from 2020 or newer:

| Package | For |
|---|---|
| `CutSight-<version>-linux-x64.deb` | Debian, Ubuntu, Mint and others made from them: `sudo apt install ./CutSight-<version>-linux-x64.deb`. CutSight is then in the menu, and `cutsight part.nc` starts it in a terminal. |
| `CutSight-<version>-linux-x64.AppImage` | Every other distribution. One file, nothing is installed: allow it to run (`chmod +x`, or in its properties) and start it. |

CutSight speaks English and Romanian. It follows the language of the system; **Settings** (the gear on the bar) has the choice, with a dark or a white window, the size of the texts, the direction of the mouse wheel and the precision of the stock.

**Updates** are a page of the same window. Once a day at most, CutSight asks GitHub for the list of versions, and a dot on the gear says that there is a newer one; **Update and restart** downloads it, checks that it is [signed by the project](docs/signed-updates.md) and puts it in place of the old one, with the plugin of Notepad++ too (which is used after Notepad++ is started again). A CutSight that was installed is updated by the new installer, so Windows asks for permission. On Linux the AppImage updates itself; for the `.deb` the page with the new one is opened. *Finished versions* or *Test builds* says which ones are offered. Nothing about you or your programs is sent, and the look at the start can be turned off.

**Claude and other AI programs** on the same computer can use the open window, if you allow it in Settings: open a program, read its messages, measure the program and the stock, move the simulation and take pictures of it. With a second setting, off at first, they may also change its lines in Notepad++, where one Undo takes a change back and saving stays with you. See [docs/ai-tools.md](docs/ai-tools.md).

| In the 3D view | |
|---|---|
| Left drag | Orbit |
| Right or middle drag, Shift + left drag | Pan |
| Wheel | Zoom at the cursor |
| Click a move | Go to its line in Notepad++ |
| Click a cut surface | Go to the line that cut it, with its tool |
| Click a code in the status line | Go to the line that set it (G90, F, G54, H …) |
| F · 1 · 2 · 3 · 4 | Fit toolpath and visible stock · Iso · Top · Front · Right |
| Shift+F or Shift+click Fit | Frame the stock without distant retracts. Falls back to the full path if no stock is defined. |
| Space · ← / → · Home / End · Esc | Play/pause · Previous/next move · Start/end · Hide the tool |

## Features

- 🎨 **G-code colouring in Notepad++**: G0/G1/G2-G3/G40-G49, M-codes, axes, arc centres, feed/speed, tools, comments and macros each in their own colour; editable in the Style Configurator.
- 🔗 **Live Notepad++ link**: the viewer follows the active document and the caret; a click on a move in 3D moves the caret to its line, and the lines of the current operation are marked in the margin.
- 📝 **An editor of its own** for who does not use Notepad++: colours of each control, several programs in tabs, codes and `CUTSIGHT` comments that come up while you type, codes explained under the mouse, find and replace, operations folded and in their colours, and what is wrong underlined, with a button that puts it right where that is clear. A file keeps its encoding and line ends.
- ✏️ **Editing tools**: number the lines or remove the numbers (jumps follow), spaces between words, arcs R ↔ I J K, G90 ↔ G91, mm ↔ inch, feeds and speeds by percent, shift of the origin, mirror, rotate and scale. The changes are shown first, the path is checked move by move, and one Undo takes them back.
- 🎬 **Tool simulation**: a 3D tool and holder run along the path at a chosen speed; step move by move, scrub the whole program on a bar that shows its operations, and let the Notepad++ caret follow the tool. Holders of your own (`D32 L50 D50 L30`), checked against stock and fixture, with every hit in red on the path, the clamp, the tool and the time bar; a double click on an operation shows only its path.
- 🧱 **Setup**: stock, fixture and zero points in three steps beside the 3D view. Click where you took the zero, pull the arrows, put a clamp on an edge. What the tool would run into is said at once, with a button that moves the clamp to where it is free.
- 🔁 **Several clampings**: a program starts from the part that the one before it leaves, turned to the side that is up now. One line in the program says so, `(CUTSIGHT STOCK FROM OP1 UP BACK)`; a collision of an earlier program is told in the later ones too, the programs of the part are listed together, and a change in one goes through to the next.
- ⌨️ **Viewer keys**: Space play/pause, ← → step, Home/End, Esc stop, F fit, 1–4 views, + / − speed, C path colours (motion, feed, tool), M stock (material removal), D measure, F8 next error, I fold the information panel, O fold the operations panel, F1 help.
- ❔ **Help** in the viewer (button on the bar, or F1): the `CUTSIGHT` comments for milling, turning or wire with an example of each, to copy or put into the program, then a chapter for each with all it takes, and the mouse and the keys.
- 🧭 **3D backplot**: rapids dashed, feed moves and arcs in their own colours, orbit/pan/zoom, standard views, fit.
- 🎛️ **Control found from the program**: Heidenhain ISO and Klartext (.h), MAHO Philips 432, LinuxCNC, Haas, Fanuc and Haas lathes, Sodick, Charmilles or Fanuc wire, or Fanuc / Haas when nothing tells them apart. The control's button in the bar shows what was found and lets you choose another one; the choice is kept for that file and the Notepad++ tips follow it.
- 📐 **Real G-code interpretation**: modal state, G17/G18/G19 arcs with I/J/K or R (including R < 0), helices, G90/G91, G90.1/G91.1, G20/G21, Fanuc numbers without a decimal point (optional).
- 🛠️ **Cutter radius compensation**: G41/G42 computed with look-ahead, so you see the real tool-centre path next to the programmed contour, and get an error where the tool does not fit. The radius comes from G10 L12 or the tool comment, e.g. `(T1 D10 FLAT END MILL)`.
- 🧰 **Tools** for milling, turning and wire EDM in one card: shape and sizes of the insert, its holder, mills, drills and wires, drawn to scale while you change them, saved by name and written into the program with one click.
- 🧩 **Custom tools**: a T-slot cutter, a dovetail, a lollipop or a form cutter from its STEP model. Its outline is found by itself, it cuts under material too, and it is kept as one line in the program or under your tools.
- 🔄 **4 axes**: Haas and Fanuc programs with a rotary table on A, indexed or turning while the tool cuts, with canned cycles round the part. A block or a round bar along X is cut from all sides, the chuck of the table is drawn and checked, the table that turns with the tool too low is told, and each side is measured as it was programmed.
- 🌐 **5 axes**: Fanuc, Haas and Heidenhain programs with A or B and C, as tables or heads: tool centre point control (G43.4, G43.5, G234, M128, TCPM), tilted planes with the axes that turn to them, G254, and plain programs from CAM once a comment says where the axes are. The stock is cut by the tool as it leans, and tools and holders are checked against the part, the fixture and the table.
- 🌀 **Turning**: Fanuc and Haas lathe programs with X as a diameter, G96 and feed per turn, the cycles G70–G76, G90, G92 and G94, drilling on the axis, corners and angles, and G41 / G42 with the nose radius of the insert, taken from its code (`CNMG120408`) in a comment, with its holder if you like (`PCLNR2525M12`). The part is cut from a round bar, with a quarter cut away to see inside, and rapids through the material and an insert whose back edge would rub are told. Driven tools with C and Y mill and drill the face and the side of the part. A second spindle takes the part over, and its other end is worked on the same model.
- 📦 **What CAM knows**: with a folder `NAME.sim` beside `NAME.nc`, as [CamCraft](https://github.com/NeoTech/Camcraft) writes it, the part, the stock, the fixtures, the tools with their holders and the zero are there as soon as the program is opened. See [docs/cam-folder.md](docs/cam-folder.md).
- 📤 **Export of the cut stock** as STEP or IGES, a solid with real faces, or as STL, 3MF and OBJ.
- 🧊 **STEP models**: the part, the stock or a fixture straight from a STEP file, without an STL in between. They are read by [solidcore](https://github.com/tangency-labs/solidcraft), the open-source 3D kernel of SolidCraft.
- 🧵 **Wire passes**: each contour with its roughing, finishing passes and tabs, how much every pass takes and leaves, shown or hidden one by one, with the stock after any of them.
- 📏 **Measuring**: points, lines and arcs of the program as in CAD, every surface of the cut stock with its radius and sizes, diameters and lengths of a turned part; dimensions kept in the view with their nominal (`30 ±0.02`, `30 H7`) and deviation, measured again as the program is edited.
- 🏭 **Machines**: your machines saved by name, or [templates](docs/machines.md) with the values their makers publish. A program that needs more travel, spindle speed or feed, or for wire more U / V or angle, gets a warning with its line.
- 🩺 **Program checks**: arcs whose end point is off the circle, R too small for the chord, feed moves without F, conflicting codes; everything the simulator does not handle yet is listed instead of silently guessed. A short list says what was checked, with which data, and what was not.
- ⏱️ **Summary**: feed and rapid length, run-time estimate, size of the toolpath.
- 📄 **Setup sheet**: a PDF for the machine with the part, the stock and its zero, tools with holders, operations or wire passes, times and open problems.

## Simulation assumptions

- A program can bring its own setup in comments, e.g. `(CUTSIGHT STOCK X0 Y0 Z-20 X100 Y80 Z0)` or `(CUTSIGHT T1 D10 FL30)`: stock, tools, work offsets, wire and control. They win over the viewer's settings for that program. Apply in the cards of the viewer writes them, so later you only change a number in the text, and templates carry them to other programs; see [docs/settings-in-comments.md](docs/settings-in-comments.md).
- Automatic stock is the blank written in the program (Heidenhain BLK FORM or G30 / G31, Philips G99) when the program cuts into it; without one it is estimated around the cuts. A blank at least four times larger than the cuts in both X and Y (and by 200 mm or more) is taken for a size that every program gets: the stock goes around the cuts, and Setup has the whole blank one click away. With an estimated stock, a flat XY drawing at Z0 traces the surface without removing material. Set the actual stock bounds to check a different setup. Click an arc for its radius, diameter, sweep, length and centre in the active plane.

- In **Tools**, enter wire diameter and radial spark gap in mm. The cut width is diameter plus twice the gap. H controls path compensation separately, so a finishing allowance can remain on a rough pass. With diameter blank and gap zero, CutSight estimates the cut width from twice the absolute H value.
- Where F is missing, wire time uses the configured estimate (default 3 mm/min). The feed is taken as the average of a contour with all its passes, its length counted once (150 mm at 2 mm/min are 75 minutes for three passes together); it can be given by number of passes (`P3 F2`), for a cutting condition (`C001 F2.5`), or meant for each pass; the condition tables in a program do not predict them. Generic G04 uses seconds for X or decimal P and milliseconds for integer P. Heidenhain ISO G04 F uses seconds.
- Milling shows tool-tip coordinates. The lengths in the H registers of the machine are not known: a missing G43 or the H of another tool gets a warning, a wrong value in the register does not. Check diagnostics and verify programs on the intended control.
- The Notepad++ link accepts documents up to 64 MiB. Larger documents clear the view and report the limit.

## Controls

How far each control is checked. Every code is listed, with its source, in [docs/controls](docs/controls/README.md).
**Confirmed** is the share of what CutSight simulates that matches the control's manual (✅); a simplified code (⚠️) and a code known only from how programs for the control are written (🔸) count half. **Simulated** is the share of the listed codes CutSight simulates at all, the rest (❌) being left out with a message in the program.

| Control | Confirmed | Simulated | ✅ | ⚠️ | 🔸 | ❔ | ❌ |
|---|---|---|---|---|---|---|---|
| [MAHO / Philips 432](docs/controls/philips-432.md) | **94 %** | 91 % | 42 | 6 | 0 | 0 | 5 |
| [Haas lathes (NGC)](docs/controls/haas-lathe.md) | **94 %** | 83 % | 70 | 10 | 0 | 0 | 16 |
| [LinuxCNC](docs/controls/linuxcnc.md) | **92 %** | 87 % | 44 | 9 | 0 | 0 | 8 |
| [HEIDENHAIN TNC 640, ISO and Klartext](docs/controls/heidenhain-iso.md) | **89 %** | 88 % | 107 | 26 | 3 | 0 | 18 |
| [Haas mills (NGC)](docs/controls/haas-mill.md) | **89 %** | 85 % | 60 | 12 | 2 | 1 | 13 |
| [Fanuc lathes (0i-F)](docs/controls/fanuc-lathe.md) | **88 %** | 86 % | 55 | 13 | 5 | 0 | 12 |
| [Fanuc 0i-F / 31i-B milling](docs/controls/fanuc-mill.md) | **86 %** | 74 % | 53 | 17 | 3 | 0 | 25 |
| [Sodick wire EDM, LN2W](docs/controls/sodick-wire.md) | **79 %** | 92 % | 24 | 7 | 0 | 4 | 3 |
| [Charmilles Robofil wire EDM, ISO](docs/controls/charmilles-wire.md) | **73 %** | 92 % | 14 | 4 | 0 | 4 | 2 |
| [Fanuc wire EDM (ROBOCUT)](docs/controls/fanuc-wire.md) | **62 %** | 93 % | 8 | 0 | 0 | 5 | 1 |

For the mills and lathes of Fanuc and Haas, for Heidenhain and for Philips these are all the codes in the lists of the manuals, so Simulated is the real share; a code that is not in them is an error in the program. The wire pages list what is known of those controls. The figures come from `python tools/control_status.py`. What is still to be checked, and how you can help with it, is in [docs/controls](docs/controls/README.md#still-to-check).

## Documentation

- [Architecture](docs/architecture.md): the parts and how they talk.
- [Bridge protocol](docs/bridge-protocol.md): the messages between Notepad++ and the viewer.
- [CutSight for AI programs](docs/ai-tools.md): how Claude and others use the open window (MCP).
- [Settings in the program](docs/settings-in-comments.md): stock, tools and offsets in `CUTSIGHT` comments.
- [Controls](docs/controls/README.md): what each code does, from which source, and what is still to be checked.
- [Building](docs/building.md): build, tests, tools, translations.
- [Roadmap](docs/roadmap.md): what comes next.

The [changelog](CHANGELOG.md) lists what changed in each version.

## Support

CutSight is free and has no ads or telemetry. If it saves you time, you can [buy me a coffee](https://buymeacoffee.com/ovidiu64) ☕. Bug reports and ideas in [Issues](https://github.com/movidiu64/CutSight/issues) help just as much; sample programs that CutSight gets wrong are especially welcome.

## Contributing

Issues and pull requests are welcome; please read [CONTRIBUTING.md](CONTRIBUTING.md) first, including the license terms for contributions.

## License

CutSight is free software under the [GNU General Public License v3.0](LICENSE). You can use, study, modify and share it freely. If you distribute it, modified or not, you must make the source code available under the same license.

The viewer is made with [Avalonia](https://github.com/AvaloniaUI/Avalonia), [AvaloniaEdit](https://github.com/AvaloniaUI/AvaloniaEdit) and [OpenTK](https://github.com/opentk/opentk) (MIT); all licences are in `viewer-licences.txt` beside it.

Both portable packages include the .NET runtime (MIT). The full package also includes Notepad++ unchanged (GPL-3.0), with its license files and a source link in `PORTABLE.txt`.

The installer is made with [Inno Setup](https://jrsoftware.org/isinfo.php); see `src/CutSight.Setup`.

The connection for AI programs uses the [MCP C# SDK](https://github.com/modelcontextprotocol/csharp-sdk) (Apache-2.0).

The Notepad++ plugin is compiled against headers from [Notepad++](https://github.com/notepad-plus-plus/notepad-plus-plus) (GPL-3.0) and [Scintilla](https://www.scintilla.org/) (Scintilla license); see `src/CutSight.NppBridge/third_party`.

CutSight is an independent project, not made or endorsed by any maker of controls or machines, nor by Notepad++. Their names are trademarks of their owners and are used only to say which programs CutSight reads.

© 2026 Ovidiu ([movidiu64](https://github.com/movidiu64))
