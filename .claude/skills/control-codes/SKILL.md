---
name: control-codes
description: Add or change what CutSight does with a G / M code, a cycle, a parameter or a whole control (Fanuc, Haas, Heidenhain, Philips, LinuxCNC, Sodick, Charmilles). Covers the source, the interpreter, messages, tests, control tables and tips that must change together.
---

# Codes of a control

One rule lives in several places. Go through them in this order.

1. **Source.** Look in `docs/controls/<control>.md` first, then in the manual. Note the document and the page. A program written for the
   control shows only the format (🔸). Forums, patents and memory leave it ❔. If two readings are possible, ask the maintainer what the machine does; they run it.
2. **Test**, with invented geometry, in the test class of that control (`FanucReviewTests`, `HeidenhainPatternTests`, …). Assert
   end points, arc centres, feeds and the messages, not only that there is no error. Work the expected numbers out by hand
   from the source, not from what the code prints. Include the case that is wrong on the control.
   A fault that was found stays as a test, and so does what stands beside it: a code that moves the tool, or an existing one that
   stops cutting or starts to, goes into `EveryMotionCheckTests` (each kind of motion × tip, shank, holder × stock, clamp, each with
   its clear twin) and into a program of `tests/crashes`.
3. **Interpreter.** `Interpreter` is a partial class: each control and cycle family has its file in `src/CutSight.Core/GCode`
   (`FanucWire.cs`, `HeidenhainMilling.cs`, …). G codes are numbers times ten inside (G54.1 is 541). Klartext is
   rewritten to ISO first (`HeidenhainKlartext.cs`). Keep the code of one control out of the way of the others: `_dialect` decides.
4. **Messages.** `Error` where the control would stop, `WarnOnce` where the path may differ from the machine, `InfoOnce`
   for the rest. The kind comes from the wording (`Diagnostic.KindOf`): "not simulated" or "left out" for code that is not
   run, "is used", "taken from", "read as" or "assumed" for a value that was chosen. Say what CutSight does about it.
5. **Table.** The row in `docs/controls/<control>.md`: on the control (with the page), in CutSight, status. These rows are the
   tips in Notepad++, so begin the first cell with the code and keep the text short. Fanuc milling has its tips in
   `CodeReference.Fanuc` as well. ✅ needs a source and a test.
6. **README.** Paste what `python3 tools/control_status.py` prints over the Controls table, and correct "Still to check".
7. **Changelog**, and `docs/roadmap.md` when an item is done.
8. Run the skills `inspect-program` (same path before and after) and `check-cutsight`.

## Often forgotten

- G90 / G91, inch, G18 / G19, a tilted plane, mirror, scaling and rotation in force when the code runs.
- Compensation active across it, with the look-ahead; the modal state after it, and at M30.
- The code inside a subprogram, a repeat or a macro, with numbers from variables.
- Wire: both faces with a taper, and the passes (`WirePasses`).
- The editing tools (`src/CutSight.Core/Editing`): a new jump or coordinate word must be renumbered or shifted too, or refused.

## A new control

Also: a `Dialect` with `Detect` rules only it can match (add programs of the others to `DialectTests`), an id in `ControlCatalog`,
the name in `ControlChoice.ReadAs` and the choice in the viewer's menu, the table in `CodeReference.For`, `NAMES` in
`tools/control_status.py`, `docs/controls/README.md` and `docs/settings-in-comments.md`. A new file extension goes into
`ViewerControl.ProgramExtensions`, `kExtensions` in `LexerConfig.cpp`, `tools/inspect.cs`, and `GCodeSniff.h` if another
language of Notepad++ has it.
