# Programs with their expected moves

Each program here, and each in `samples/`, has a file `….expected.txt` with what CutSight has to make of it: the
control, the messages, and every move with its line, ends, feed, speed and tool. Arcs are arcs, with their centre and
plane, as they are before the viewer cuts them into short lines. `ExpectedMovesTests` compares them in every test run.
The folder is the id of the control that the program is read for, `auto` when it is found from the program.

The idea is that of LinuxCNC's `expected` files. What needs more than a comparison (its `checkresult`) is a test in C#, next to the others.

## What a file is worth

A file written by CutSight itself shows only that nothing changed, not that the moves are right. So its first line says who checked them:

| `checked` | Meaning |
|---|---|
| `LinuxCNC …` | LinuxCNC's own interpreter makes the same moves of it: `tools/linuxcnc_compare.py` |
| `by hand` | Every point was worked out from the program, with the rules in `docs/controls` |
| `no, only recorded …` | Nobody did. It shows a change, no more |

## A change

When moves differ, the test shows the lines of the program with what was expected (-) and what is there now (+). If the change is meant:

```bash
CUTSIGHT_RENEW_EXPECTED=1 dotnet test tests/CutSight.Core.Tests --filter "DisplayName~contour-g41"
git diff tests/programs
```

Without the filter all files are renewed. Only files that differ are written. When the moves themselves changed, `checked` goes
back to `no`: check them again, then write how. A new message alone does not touch it.

## A new program

Write it with invented geometry (nothing from a real part or from a CAM system), short and with round numbers, into the
folder of its control. Run the command above for it, read the moves, and write in the first line who checked them.

## Parts at random

These tests make parts up at random and write each one for every control that has it, in the words of its manual. Where the
moves are, or what is left of the stock, is worked out in the test, not by CutSight. So a control that is read in another way than
the others is seen.

| Test | What it makes |
|---|---|
| `RandomProgramTests` | Lines, arcs, helices, contours with G41 / G42, holes, subprograms and loops; shifted, turned, mirrored and scaled, one or all together in the order of each control. Wire contours in one or two passes, upright, leaning, and with a shape of its own on each face |
| `RandomPocketTests` | Pockets, slots, studs and outlines of any shape with islands, cut into the stock: nothing past the drawing, nothing left where the cutter reaches |
| `RandomTiltTests` | Planes tilted in the ways of each control: moves, compensation and cycles in them, and a pocket in the stock |
| `RandomPlaneTests` | The parts of the first row in G18 and G19, with G41 / G42 where the control has them there |
| `RandomWireStockTests` | What the wire leaves of the stock, at three heights: the wall of the drawing, upright, leaning or from one shape to another, in one or two passes, before and after the waste is taken out |
| `RandomWireCornerTests` | Corners of a leaning wire, sharp, with R or as a cone, on both faces of the part |
| `RandomThreadTests`, `RandomTrochoidTests` | Heidenhain's milled threads (G262–G265, G267): all turns on one screw. Its trochoidal slots (cycle 275), in ISO and Klartext |
| `RandomFkTests` | Free contours (FK) of which only some sizes are written: the contour is found, or it is told that the data allow others or are not enough |
| `RandomFormulaTests` | Heidenhain contours by formula: circles and rectangles put together with `\|`, `&`, `\` and `^`, cut into the stock |
| `RandomTurnTests` | Turned contours, outside and in a bore, roughed with G71, G72 or G73 and finished with G70, with G41 / G42, in mm, inches and G code system B |
| `RandomTurnCycleTests` | The simple cycles of a lathe: G90, G92 and G94, G74, G75, G76, drilling |
| `RandomLatheProgramTests` | Lathe programs without cycles: arcs, angles, corners, threads, loops, zeros, and the time that every move takes, also with G96 |
| `RandomInsertTests` | What inserts of any shape and holder leave on a slope, and when their back edge cuts |
| `RandomTurnCollisionTests` | Inserts, bars, blades and drills that run anywhere through the bar, the chuck and the tailstock, in a straight line and with each axis at its own speed: what is cut and what is hit |
| `RandomCrashTests` | Mills of every control, also with a rotary table: moves round a stock, clamps and a chuck, half of the programs with one that runs into something. That crash has to be told, and nothing else |
| `RandomSameCrashTests` | The same crash with the setup from comments, a template or the viewer, in inches, under another zero, with models for the stock and the clamps, and at the second spindle of a lathe |

When a part fails, the message has its number, what is wrong and the whole program: save it and look at it with
`tools/inspect.cs`. After a change to the interpreter, raise the count at the top of a test (`Parts`,
`Pockets`, `WireStocks`, `TurnedParts` …) for one run. What only one control has is in there where the table says so; the rest needs a program of
its own above. Not made at random yet: driven tools of a lathe (`DrivenToolTests`, `MilledStockTests` and `DrivenMeasureTests` have them).

## Against LinuxCNC

`tools/linuxcnc_compare.py` sets the moves of a program against those of LinuxCNC's own interpreter, and `tools/linuxcnc_random.py` makes
such programs at random, with codes that LinuxCNC, Fanuc and Haas read the same way, also with a rotary table on A. Both say at their top
how they are used. It is not part of the CI: do it after a change to the interpreter.

Programs that crash, each with a safe twin, are in [tests/crashes](../crashes/README.md).

## Is it Core or the viewer?

Core gives these moves, the viewer draws them. Look at the moves of a program that looks wrong, with arcs as arcs:

```bash
dotnet run tools/inspect.cs -- program.nc --moves          # to read; also --csv FILE and --json FILE
```

Wrong moves are Core's. With right moves the fault is in the drawing. The second test in `ExpectedMovesTests` also checks that
the short lines of every arc, which the viewer takes from Core, stay on their circle.
