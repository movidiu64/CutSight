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

`RandomProgramTests` makes parts up at random: lines, arcs, helices, contours with G41 / G42, shifted, turned, mirrored and
scaled, holes, subprograms and loops; for the wire contours in one or two passes, upright and leaning. Each part is written for
every control in the words of its manual, and its moves are worked out in the test, not by CutSight. So a control that is read in
another way than the others is seen. When a part fails, the message has its number, what is wrong and the whole program: save it
and look at it with `tools/inspect.cs`. What only one control has is not in there and needs a program of its own above.

## Is it Core or the viewer?

Core gives these moves, the viewer draws them. Look at the moves of a program that looks wrong, with arcs as arcs:

```bash
dotnet run tools/inspect.cs -- program.nc --moves          # to read; also --csv FILE and --json FILE
```

Wrong moves are Core's. With right moves the fault is in the drawing. The second test in `ExpectedMovesTests` also checks that
the short lines of every arc, which the viewer takes from Core, stay on their circle.
