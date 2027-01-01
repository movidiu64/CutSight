# Architecture

CutSight is a stand-alone viewer with a thin Notepad++ plugin, not a viewer inside Notepad++:

```
Notepad++ ── CutSight.dll (C++ plugin) ══ named pipe ══ CutSight.exe (viewer, Avalonia)
                                                          └─ CutSight.Core (.NET library)
```

By default the viewer is *docked*: the plugin registers a Notepad++ panel (right side) and starts `CutSight.exe --dock <panel HWND>`. The viewer then makes its window a child of that panel, so it looks and behaves like part of Notepad++ while still running in its own process. The panel resizes the child asynchronously (`SWP_ASYNCWINDOWPOS`) so that a busy viewer can never block the editor; the viewer also follows the panel's size on a timer and exits when the panel or Notepad++ goes away. Without `--dock` the same control is shown in a normal window.

Why a separate process:

- **Crash isolation.** OpenGL drivers and a heavy simulation must never take down the editor with unsaved programs in it.
- **Modern runtime.** Notepad++ plugins written in .NET are limited to .NET Framework and old OpenGL bindings; the viewer uses .NET 10 and OpenTK 4.
- **Use without Notepad++.** The viewer opens files by itself; other editors can talk to it later through the same protocol.
- **A native plugin.** The C++ plugin loads no runtime into Notepad++, needs no redistributable (static CRT) and stays small: it sends text and applies what the viewer sends back.

## Parts

| Project | Responsibility |
|---|---|
| `CutSight.Core` | Lexer, interpreter (modal state → moves), arc geometry, toolpath statistics, bridge protocol and pipe server, finding and installing [signed updates](signed-updates.md) (`Updates`), the tools for AI programs (`Remote`, see [ai-tools.md](ai-tools.md)). No UI, no OpenGL: everything is unit-tested. |
| `CutSight.Desktop` | `CutSight.exe`, with Avalonia: `ViewerControl` (`ViewerControl.*.cs` by feature, with its pages and cards) in a `MainWindow`, or in a `DockedWindow` in the panel of Notepad++. `SceneView` is the place of OpenGL, `Rendering` draws in it and knows no Avalonia. A window that the plugin did not start has no link to Notepad++ and has `ProgramText`, the editor as a card beside the 3D view, under the floating bar; it speaks with the viewer in the messages of the bridge. The editor is AvaloniaEdit with what is ours around it: `CodeTab` is one open program with its file and its marks, which belong to lines and not to their numbers; `CodeMargin`, `CodeMarks` and `CodeStrip` draw them; what can be tested without a window (colours, search, completion, repairs, comments) is in `CutSight.Core/Editing`. The icons are a font made by `tools/icons-font.py`. A colour is always written as it is in the dark look, `{l:Ink #20252E}` in the XAML and `PageParts.Brush("#20252E")` in code: `Palette` gives one brush for each and turns them all when the white theme is chosen, and `PaperColours` does the same for the lines of the 3D view. `PageParts.Fixed` is for what stays the same in both. |
| `CutSight.NppBridge` | Notepad++ plugin: docking panel, sends the document and caret, applies "go to line", starts the viewer. It is also a Lexilla lexer plugin (`GetLexerCount`, `GetLexerName`, `CreateLexer`) that adds the "G-code" language; its default colours are written to `plugins\Config\CutSight.xml` on first start, because Notepad++ refuses a lexer plugin whose XML is missing. |
| `CutSight.Step` | `cutsight-step.exe`, a Rust program that turns a STEP file into triangles with solidcore. `StepFile` (Core, `Parts`) starts it and keeps what it made in `%LOCALAPPDATA%\CutSight\step` (`~/.local/share/CutSight/step` on Linux). A process of its own: a damaged file cannot take the viewer down, and it can be stopped. |
| `CutSight.Core.Tests` | xUnit tests, including every program in `samples/` and `tests/programs/` against its [expected moves](../tests/programs/README.md). |
| `CutSight.Desktop.Tests` | The viewer without a screen (Avalonia.Headless): clicks and keys on the real controls, that a saved file keeps its encoding and line ends, and the editor. All pages are gone through by `CutSight <program> --pictures <folder>` (with `--white` in the white theme), which needs a screen. In Notepad++ it is tried by `tools/docked-check.cs`. |

## Data flow

1. The plugin sends the document text (debounced, 300 ms after the last edit) and the caret line.
2. The viewer interprets the text on a background thread. A newer document cancels the use of an older result.
3. `Interpreter` produces a `Toolpath`: a list of `Move`s (rapid, linear, CW/CCW arc, with plane, feed, tool, compensation state and **source line**) and `Diagnostic`s.
4. The renderer tessellates arcs within a chord tolerance (5 µm) and draws lines; each segment keeps its move index for picking.
5. A click finds the nearest segment on screen, highlights the moves of that line and sends `goto` to the plugin.

The folder that a CAM program wrote beside the program ([cam-folder.md](cam-folder.md)) is read in the same background step by `CamJob` (Core, `Parts`): its tools go into the options of the interpreter, and what it holds is moved to where the program draws its work offset.

## Conventions

- Units inside CutSight are millimetres and mm/min; inch programs are converted while reading.
- Source lines are zero-based everywhere (like Scintilla) and shown one-based.
- Coordinates are those of G54: the other work offsets (G55…, G54.1 P) are drawn where the offset table (Setup → Zero points, or G10 L2 / L20 in the program) puts them against G54. Machine coordinates are not known.
- Arc direction follows ISO 6983 / Fanuc in all planes: in plane coordinates (u, v) with u × v = w (G17: X,Y; G18: Z,X; G19: Y,Z) G3 is counter-clockwise seen from +w.
- The renderer subtracts the toolpath centre before converting to float, so large machine coordinates keep their precision.
- OpenTK matrices are row-major (row vectors, `p * View * Projection`) and are uploaded untransposed, so the shader computes `uMvp * vec4(p, 1)`.
- What the interpreter does not simulate yet is reported as a warning, never guessed silently.

## Stock

`Heightmap` holds the stock of a 3-axis mill as one height per cell; a leaning wire adds a gap to a column (its slanted kerf), and a column with several has a list of its layers. `MaterialSimulation` cuts the moves into it and keeps states along the way, so that scrubbing back and an edit near the end do not start from the first move. What goes into the stock by less than a cell is looked for by `CutHistory`, in the moves before and not in the cells: at points round the tool, and along lines under it, followed from the end of one cut to the next, for a web or a pin that no cell knows of. `StockProbe` tells exactly from the tool sweeps whether there is material at a point, and where a direction goes into it, for measuring; `StockFaces` finds the face at a place with it: the triangles that are drawn say where to look, a plane, cylinder, cone, sphere or torus is fitted to exact points and grown over them, and the outline is made exact again, which `StockEdges` reads as edges, arcs and corners. For drawing, `StockContour` finds the contour that the steps between cells stand for, `StockCrease` the edges where two smooth surfaces meet between two columns, and `StockSurface` makes the triangles, in tiles, for the 3D view and for the setup sheet (level squares in one piece; `Heightmap.IsDirty` tells which tiles a cut has changed); `StockSection` does the same for a section.

The cut stock is exported by `Export/StockExport`, only when asked for. For milling and wire, `SolidFaces` gives every triangle of the drawn stock (`SolidMesh`) to a face that `StockFaces` finds; `SolidBuilder` follows the lines where two faces meet, works out corners and edges from the exact shapes (`SolidMeet`) and joins all into a `SolidShape`. Two things are smaller than the cells it is drawn with: the wall of a low step, drawn as a slope, which `SolidFaces.Steps` gives back to the exact wall, and a narrow strip between two faces, such as the top of a thin wall, which `SolidStrips` puts in. A face whose lines cross each other (`SolidCheck.Crossings`) is opened there, or given up for flat facets. What has no such shape is a `FreeSurface`: its triangles are put exactly on the cut and thinned (`SolidThinner`) into flat faces. For turning, `TurnedOutline` finds the outline of the part exactly from the shapes of the tools, and `TurnedSolid` turns it round the axis. `StepWriter` writes STEP; IGES is made from that by the converter; `MeshWriter` writes STL, 3MF and OBJ from triangles (`SolidTriangles`), which `Tidy` makes sound for programs that read only places: no side with more than two triangles, none that is only a line. Nothing in it goes by the clock, so that the same stock gives the same file. `SolidCheck` refuses a solid that is not closed.

A program can start from the part of another one (`STOCK FROM`). `EarlierPrograms` finds the program beside this one, runs it and keeps it as long as nothing it was read with changes (what is in the files counts, not their date); a program before that one is read in the same way. The finished grid is not turned, for a grid seen from the side has only steps: `EarlierPart` lays the *moves* of all the programs before on the part as it stands now (`PartPlace` is the turn and the zero, `Move.Frame` the direction of the tool), and they are cut first, as an operation 0, into the box of what was left. Swept one by one over a grid that they come to from the side, long programs would take minutes; `Heightmap.Earlier` cuts each side in a grid of its own first, which tells the few moves that have made a face, and `EarlierGridTests` holds the result against the long way. `EarlierCheck` checks each of the programs before against its own stock and its own fixture, as if it were opened, for the warning in the later one; what it finds is kept with the program. `PartPrograms` reads only the comments of a folder, for the list of the clampings.

With a rotary table (A) the part stands still and the tool goes round it, as with driven tools on a lathe. The program is read in the coordinates of the machine and compensated there; then `RotaryPath` lays the moves on the part, those that turn the table in short pieces, and gives each the direction of its tool (`Move.Frame`) and the angles of the table (`Move.Rotary`). From there on it is a tilted tool.

A mill with five axes does the same with two of them (`MachineAxes`: A or B, and C, each a table or a head). `Interpreter.StartAxes` looks through the program first: one with only A stays with `RotaryPath`. What the coordinates are counted from changes in the program: the machine, the part (tool centre point control, a tilted plane) or a zero carried round with the part (G254); `AxesPath` lays the moves on the part and gives them `Move.Frame` and `Move.Axes`.

The second spindle of a lathe is the same idea. The second side is read and compensated in its own coordinates, with the zero that the program has there. Where that zero is on the part is known only at the end (from a comment, the cut-off or the stock); then `SecondSidePath` lays the moves on the part, in a mirror where the control has one, and marks them (`Move.Second`). `Toolpath.ToolFor` gives the tool turned over, and `Toolpath.Stages` tells which chuck holds the part from which move on, and where the two chucks stand in the view (`Toolpath.PlacesAt`). While the second spindle goes along Z the tool stands, on a move of its own (`Move.Slides`). Until the second side begins the main spindle stands still in the view and the part goes with the second one; from then on the part stands still and the main spindle is as far from it as it is on the machine.

A column cut by a tilted tool (3+2, or a rotary table) keeps its layers of material, so holes from the side and undercuts are there. So does one cut by an upright tool that is thinner above, such as a T-slot cutter (`ToolForm`, the outline of a custom tool; `ToolModel` finds it in a STEP or STL model). Still planned: a tri-dexel model, as fine from the side as from above. See the [roadmap](roadmap.md).
