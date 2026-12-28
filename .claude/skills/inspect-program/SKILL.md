---
name: inspect-program
description: See what CutSight makes of an NC program without the viewer - control, tools, messages, every move, a picture of the path. Use when a program looks wrong or is not read right, for a screenshot of a problem, and to prove that a change leaves other programs as they were.
---

# Inspect a program

```bash
dotnet run tools/inspect.cs -- program.nc --check                  # summary, messages, Analyze
dotnet run tools/inspect.cs -- program.nc --stock                  # also cuts the stock and looks at the fixture: what runs into what
dotnet run tools/inspect.cs -- program.nc --moves 40-55            # the moves of those lines (tool centre)
dotnet run tools/inspect.cs -- program.nc --moves 40-55 --programmed   # before compensation
dotnet run tools/inspect.cs -- program.nc --csv moves.csv --json moves.json   # all moves, arcs as arcs
dotnet run tools/inspect.cs -- program.nc --stock --json -         # only JSON on the output: messages, what was checked, moves; exit code 1 at an error
dotnet run tools/inspect.cs -- program.nc --png /tmp/path.png --view iso   # look at it with Read
```

It reads as the viewer does with its settings untouched, including subprograms and point tables next to the file. The
viewer's own tool table, wire and offset settings are not there: give them in `CUTSIGHT` comments in a copy of the
program, and the control with `--control`. The stock is cut only with `--stock`. A sample goes to the maintainer only after `--stock` finds nothing in it.

## A program that is read wrong

1. Run it with `--check`. The wrong control on the first line explains most of it (`Dialect.Detect`).
2. Find the first line where the path leaves what the control would do, with `--moves` around it.
3. Read what the control does there in `docs/controls`, and what its source says. If the program is right and the
   table is wrong, both change.
4. Cut it down to a few lines with invented numbers that still go wrong. That is the test; it must fail before the fix.
   The program itself stays out of the repository.

## The same path before and after

For a change in the interpreter, compensation or cycles, compare the moves of the samples and of any program at hand:

```bash
git worktree add /tmp/before origin/main
for f in samples/*.nc; do
  diff <(dotnet run /tmp/before/tools/inspect.cs -- "$f" --moves) <(dotnet run tools/inspect.cs -- "$f" --moves) \
    > /dev/null && echo "same    $f" || echo "CHANGED $f"
done
git worktree remove /tmp/before
```

Every difference must be one you meant. The programs in `tests/programs` and `samples` are compared in every test run
([how](../../../tests/programs/README.md)); add one there for what must not change again.

For LinuxCNC there is a judge from outside: `tools/linuxcnc_compare.py` runs its own interpreter on the same program.
