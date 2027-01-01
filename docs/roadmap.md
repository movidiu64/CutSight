# Roadmap

What each control's codes do, and how sure we are of it: [docs/controls](controls/README.md).

Order: 3-axis milling first, then wire EDM in 2 and 4 axes, then turning. Small items before large ones (STEP, GPU, multi-axis last).

## F0 – Foundation ✅

- Solution with Core, viewer, Notepad++ plugin and tests; CI on Windows with a ZIP per build.
- Named-pipe bridge: document and caret from Notepad++, "go to line" from the viewer.
- Interpreter for 3-axis milling: modal state, arcs in all planes (I/J/K, R, R < 0), helices, units, distance modes, Fanuc numbers without a point; diagnostics.
- Backplot with picking and line highlighting.

## F1 – Interpreter for real shop programs

- ✅ Cutter radius compensation G41/G42 (G17, G18, G19) with look-ahead: offset lines and arcs, arcs at outside corners, interference errors; programmed and tool-centre paths shown together. Radius from G10 L12/L13 or the tool comment.
- ✅ Fanuc-style outside corners (straight moves) as an option. ✅ Compensation in G18 / G19 too.
- Tool length (G43/G44/G49) and a tool table (number, D/H values).
- ✅ Canned cycles G73, G74, G76, G81–G89 with G98/G99, R, Q, K/L repeats (G17).
- ✅ Subprograms M98/M99 in the same file (with repeats, nesting).
- ✅ Subprograms in separate files (O1234.nc next to the program).
- ✅ Work offsets G54–G59 / G54.1, G10 L2 / L20, G52, G92.
- ✅ Custom macro B: variables, expressions, IF/GOTO, WHILE, G65 calls, G66 / G67 modal calls.
- ✅ Coordinate transforms: rotation G68, scaling G51, mirror G51.1 (Haas G101), polar coordinates G16.
- ✅ Dialects recognised from the program: Fanuc / Haas, Heidenhain ISO and Klartext, MAHO / Philips 432, LinuxCNC, Fanuc and Haas lathes, Sodick wire, Charmilles Robofil wire, Fanuc wire.
  ✅ Heidenhain SL cycles (contours from subprograms or by formula) and the trochoidal slot G275.
  ✅ Philips geometric calculations G64 / G63.
  ✅ LinuxCNC: O-codes, named parameters, splines.
  ✅ Heidenhain face milling G232 / G233 and the deep-hole cycles.
  ✅ Heidenhain point patterns and point tables.
  ✅ Tilted planes (3+2): Heidenhain PLANE and cycle 19, Fanuc G68.2; the stock is cut from the tilted side.
- ✅ 4 axes on Haas and Fanuc: a rotary table on A, indexed or turning while it cuts; a block or a bar is cut from all sides, and the tools are checked against the chuck of the table. Still to do: cylindrical interpolation on Fanuc mills (G07.1; Haas G107 is there), a tailstock beside the table.
- ✅ 5 axes on Fanuc, Haas and Heidenhain: A or B with C, as tables or heads, turned to an angle or while the tool cuts, with tool centre point control (G43.4, G43.5, G234, M128, TCPM), G254 and the tilted planes with the axes that turn to them. The disc of the table is drawn and checked.

## F2 – 3D view

- ✅ Tool and holder models (flat, ball, bull nose, drill; shank and a generic holder as a revolved profile), animated along the path.
- ✅ Playback: play/pause, speed, step by move, slider over the whole program, follow in the editor.
- ✅ Tool table editor for diameter, flute length and stick-out. Holders by their standards ([sizes](holders.md)) or with their own steps (`D32 L50 D50/63 L30`), and a shank of its own thickness.
- ✅ Custom tools from a STEP or STL model: the outline round the axis, with flutes, shank and holder; they cut under material too (T-slot, dovetail, lollipop). Not for lathe inserts, which do not turn.
- Programmed vs. compensated path, colouring by tool/operation/feed.

## F3 – Material removal (3-axis)

- ✅ Stock box (from the program's blank, estimated, or set by hand) and round bar along Z, or along X for a rotary table. Stock from a model, STL or STEP (its top from above), fixture from a model too.
- ✅ The part that another program leaves, turned into the next clamping (milling, turns of 90°). Still to do: other angles, parts that go between a lathe, a mill and a wire machine.
- ✅ Heightmap (Z-map) stock, cut by the tool's swept profile; GPU mesh updated incrementally.
- ✅ Checks: rapid into material, shank above the flutes (drills without a length: DIN 338 / 345), a neck without room in its slot, holder touching the stock, tool and holder against the fixture.

## F4 – Compare with the part

- ✅ Load the part (STL or STEP). STEP is turned into triangles by [solidcore](https://github.com/tangency-labs/solidcraft/tree/main/solidcore) (the open-source 3D kernel of SolidCraft, Apache 2.0, in Rust) in a [small converter of its own](../src/CutSight.Step/README.md). A model with another zero is put in its place by points, or where it fits best on what is cut (`ModelPlace`, `ModelFit`).
- ✅ Part, stock, fixtures, tools and zero from the [folder of the CAM program](cam-folder.md) (the sim job of CamCraft). Still to do: turned setups, drills by their shape.
- ✅ Simulated stock against the part from above (Z-map): gouge / in tolerance / material left, with a user tolerance. Still to do: undercuts and side walls.
- ✅ A turned part against a model or another program, square to its surface: outside, bores, grooves and undercuts.

## F5 – Wire EDM, 2 axes

- ✅ Sodick G41/G42 with H offsets, T90/T91 threading state, and configurable wire diameter, radial gap and estimated feed.
- ✅ Charmilles Robofil 2020 / 4020 / 6020 (ISO): absolute arc centres, number format from the G92 line, G38 / G39, H / W planes, Ø0.25 wire or a (D0.30) comment.
- ✅ Fanuc wire (ROBOCUT and older): D registers (G10 P R), G92 I / J planes, G51 / G52 T, U / V with K / L on arcs, M60 / M50, O subprograms.
- ✅ Cutting speed by condition (Machine setup, or a CUTSIGHT RATE comment); start holes on the side of the part or too near the contour.
- ✅ Mirror G05 / G06, axis exchange G08, figure rotation G26 RA about the G92 point.

## F6 – Wire EDM, 4 axes

- ✅ G50/G51/G52 taper with TP and TN planes.
- ✅ Charmilles twist (G32 with C, K, X, Y) and U / V on the secondary plane (R).
- ✅ Independent U/V (G74) and two shapes in one program (G141 / G142, `XY : XY`), run together move by move.
- ✅ Ruled surface between the lower and upper contours, in the stock and when measuring it.
- ✅ Upper and lower guide, with a warning where a taper needs more than the travel of U / V or the largest angle (Machines, or a CUTSIGHT GUIDES comment).
- The exact taper codes and plane parameters will be checked against the machine's own code manual.

## F7 – Turning (lathe)

- ✅ Fanuc lathe programs, systems A and B, and Haas: XZ plane, X on the diameter, G96 / G97 constant surface speed, feed per revolution, G50 speed limit.
- ✅ Cycles G70–G76 (finishing, rough turning and facing, pattern repeat, peck drilling and grooving, threading) and G90 / G92 / G94, drilling cycles.
- ✅ Tool nose radius compensation G41 / G42 with the tip direction (0–9).
- ✅ Stock as a bar turned about Z: a profile (radius along Z) cut by the shape of the tool, shown revolved, with a quarter cut away.
- ✅ Tool shapes: turning insert (angle, nose radius), grooving, threading, drill on the axis.
- ✅ Tools for milling, turning and wire in one card: inserts and holders by their ISO codes, drawn to scale, saved by name, only into programs of their kind.
- ✅ Rapids through the material, the back edge of the insert against the contour, the holder of a drill.
- ✅ Chuck and tailstock from a few sizes, shanks and boring bars with their stick-out.
- ✅ Setup sheet with the part in half section and its diameters; measuring with diameters, on the program and on the part.
- ✅ Driven tools with C and Y: polar and cylindrical interpolation, drilling on the face and on the side, cut into the part, checked, measured and compared.
- ✅ Second spindle on Haas and on Fanuc lathes: the part goes over, cut off, as a whole, or as a bar that is pulled out; its other end is worked with G14 or with a work offset of its own, and the tools are checked against both chucks where they are.
- Later: a second turret, and two spindles that cut at the same time.

## Proposals (December 2026)

Ideas collected for the road to 1.0. ★ = next in line, ☆ = worth doing after, · = later or only if asked for.
Already there in part: fit that ignores high retracts, per-operation visibility, taking pieces out of the stock,
wire leaning with taper in the stock, comparison with an STL part, error / warning / info messages.

**Release first**
- ✅ 0.1.0 (15 December 2026), with the README and the three packages (plugin, plugin with .NET, portable).

**Checking the program (most use in the shop)**
- ✅ Analyze program (Messages → Analyze): one report before the simulation. Geometry: very short or duplicate segments, contours that do not
  close, self-intersections, unusual jumps; program: missing feed, undefined tools or offset registers, unknown codes,
  G90/G91 and G20/G21 switches, code never reached. Most checks reuse what the interpreter already finds.
- ✅ Two more message kinds, with filters: *Assumption* (a value the simulator chose: tool from a comment, Ø10 default, wire feed,
  stock top) and *Not simulated* (code read but left out). Today both are Info or Warning.
- ✅ Machine state for the selected line or playback, as a readout in the status bar: position, tool and diameter, feed,
  spindle, G41/G42 with D, plane, G90/G91, work offset, cycle; for wire H, taper, threaded, condition, U V, TP / TN.
- ✅ Several lines selected in Notepad++ → their moves highlighted; error markers in the editor margin.
- ✅ Tips in Notepad++ for the G / M codes of the program's control, from docs/controls; code folded by tool.
  The lines of the current operation have a bar in its colour in the margin.

**Settings from comments in the program**
- ✅ What the simulation needs and the program does not carry, written in a comment of its own and applied to that file, so
  the program brings its own setup: the stock (box from two corners, or a bar: diameter and length), the work offset
  values, the control, the wire diameter and part height, a tool's diameter and lengths. Each comes with an
  *Assumption* message naming the comment, and wins over the viewer's settings for that file.
  Already there: the tool diameter from the tool comment (T1 D10), the Charmilles wire from (D0.30).
  The form is one for all: `(CUTSIGHT STOCK X-50 Y-40 Z-20 X50 Y40 Z0)`, see [settings-in-comments.md](settings-in-comments.md).
  The holder too (`HOLDER BT40-ER32-70` by its name, or `HOLDER D32 L50 D50 L30` by its steps), with tips for them in Notepad++.
- ✅ The cards of the viewer write and change these comments in the program; templates put them into other programs.

**Measuring**
- ✅ Measures taken from the G-code geometry, exact to the program's digits, as in CAD: hover shows the element and the snap
  (end, middle, centre, intersection, hole, perpendicular); a line or arc as a whole; distances, angles, parallel gaps,
  circle to circle; dimensions drawn in the view.
- ✅ On the stock: every surface, lit up under the mouse, with its radius and sizes; its edges and corners; distances and angles between two. Exact from the
  tool paths, also for what an earlier clamping cut.
- ✅ Several dimensions kept on the view at once, each with a nominal value and tolerance (±, + / −, H7) and the deviation.

**Wire EDM**
- ✅ Wire page: offsets (H registers, the differences between passes), cut length per contour and in total, start holes.
- ✅ Upper and lower profile of a tapered cut shown, listed and measured separately.
- ✅ Export of the cut stock as STEP and IGES (solids with real faces) and as STL, 3MF and OBJ. Later: what driven tools cut on a lathe, freely curved surfaces as such instead of small flat faces.
- ✅ Export to DXF with arcs kept as arcs: programmed path, the other face of a taper, the centre path and rapids as options.
- ✅ XYUV (G74, independent U/V, and G141 / G142).
- ✅ Pass manager: roughing, finishing passes and tabs of each contour, by H / D, with checks.
- · Pieces taken out lifted off the stock (exploded view).

**Comparing programs**
- ✅ The finished part of two programs compared on the stock grid (Compare → a program shown before, or a file).
- · Path by path comparison with a tolerance (needs matching of moves between different strategies).

**3D view**
- ✅ Section along X / Y / Z with a slider; view cube (faces, edges, corners, arrows).
- ✅ Double-click an operation to isolate it.
- ✅ Smooth walls: round and slanted shapes are drawn on the contour the grid stands for, corners stay sharp.
- · Display presets (path only, part only, both, X-ray), depth colours, edge lines, full screen.

**NC tools (editing)**
- ✅ Renumber / remove N, R ↔ IJK, shift of the origin, each with a preview, a check that the path stays the same, and undo.
- ✅ Tidy spacing; mirror, rotate and scale in X and Y, refused when a variable, a cycle or a turned zero makes the
  result uncertain (a mirror also swaps climb and conventional milling).
- ✅ Feeds and speeds by percent, for all tools or one; threads keep theirs.
- ✅ G90 ↔ G91, mm ↔ inch, for milling programs without subprograms (G90 / G91) or variables.
- · Reverse a contour.
- · Extract one operation to a new document.

**Precision and speed**
- ✅ Quality levels for the stock grid, one chosen from the thinnest tool.
- · Finer grid only around the zoomed area.
- ✅ Restart the material simulation from the first changed line while editing.
- · GPU material removal: only if large programs turn out too slow on the CPU.

**Other ideas**
- ✅ Updates from inside the viewer, finished versions or test builds, [signed by the project](signed-updates.md).
- ✅ Tools for AI programs on the same computer (MCP): see [ai-tools.md](ai-tools.md).
- ✅ Tools for AI programs that answer in numbers: sizes on the program and on the stock, holes, the comparison with a part or another program; and for the view, a section and one operation only.
- ✅ `edit_lines`: an AI program changes lines in Notepad++, if allowed; `settings_help`: the CUTSIGHT comments.
- ✅ Setup sheet (PDF): picture, stock, tools, operations or wire passes, time, open problems.
- ✅ The operations on the time slider: a piece in the colour of each, tool changes marked, name, tool and time under the mouse.
- ✅ A warning for cutting with the spindle stopped, counter-clockwise (M04) or without S, and for an operation that stays above the material.
- ✅ Machines saved by name and templates of known ones (travel of X / Y / Z, spindle, feed, control, guides of the wire, largest diameter of a lathe): a program that does not fit is named with its line.
- ✅ Travel in programs with 5 axes, when the place of the tables is given. · In 3+2 programs that do not say how the machine is built.
- ✅ A short list of what was checked for a program (rapids, holder, fixture, spindle, travel): in order, with problems, or not checked and why.
- ✅ [Programs that crash](../tests/crashes/README.md), each with a safe twin, and crashes made at random: what is not told is the worst fault here.
- ✅ A warning for a tool without its length (no G43) or with the H of another tool.
- ✅ Clamps and a vise from a few sizes, without an STL.
- ✅ Rapid moves of machines whose axes run each at its own speed: G00 is then no straight line.
- ✅ What changed between two versions of a program, for each tool: lowest Z, feeds, speeds, registers, distance to the clamps, path.
- ✅ The closest passes to the clamps and the vise, also when nothing touches.
- ✅ Where the tool hits, in red: the path, the clamp, the tool in the simulation and the time bar.
- ✅ Click on G90, F or G54 in the status line → the line that set it.
- ✅ Click on a machined surface → the line and tool that made it.
- · Time heatmap; geometry search (all Ø12
  holes, all R5 arcs).
- ✅ STEP models for the part, the stock and the fixture (with solidcore, see F4).

## Later

- ✅ One window for Windows and Linux, with Avalonia, dark or white, with an editor for CNC programs of its own for who does not use Notepad++. ✅ Packages for Linux, a `.deb` and an AppImage. Still to do in the editor: own colours, two programs compared line by line, changes by AI programs.
- 5 axes: compensation in space, a head with its length (so without tool centre point control too), the housing of the spindle, machines saved with their rotary axes, a stock that is as fine from the side as from above (tri-dexel).
- ✅ An installer with everything in it. Still to do: the listing in the Plugins Admin of Notepad++.
- After everything else: CL data files from a CAM system (.ncl): tool types, diameters and lengths read from them, and the
  CAM path compared with the G-code that came out of it.
