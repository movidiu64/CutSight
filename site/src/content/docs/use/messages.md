---
title: Messages and checks
description: What errors, warnings, assumptions and codes not simulated mean, and the report that Analyze makes.
---

The button with the counters on the bar opens the messages. Click one to go to its line.

| | |
|---|---|
| **Error** | The program is wrong, or the control would stop: an arc that does not end on its circle, a tool that does not fit in the contour, a jump to a block that is not there. |
| **Warning** | It may run, but look at it: conflicting codes, a rapid move into the stock, a cut with the spindle stopped, a tool without its length (G43) or with the H of another one, an operation that stays above the material, something CutSight cannot be sure of. |
| **◇ Assumption** | CutSight chose a value that the program does not give: the tool, the stock, a wire feed. Check it, or give the real one. |
| **⊘ Not simulated** | The code was read but left out, or is shown simplified. What you see is not all that the machine does. |

**Read the last two even when there are no errors.** They say where the picture can differ from the machine.

## Two that leave the choice to you

- **The centres of the arcs look absolute.** In some programs `I` and `J` are the place of the centre, without `G90.1`. Fanuc, Haas and LinuxCNC have them as distances from the start of the arc, so the arcs come out wrong, as they would on the machine. If your machine has places there, write `(CUTSIGHT CENTRES ABSOLUTE)` at the top of the program; in the editor of CutSight, a button does it. If not, the program has to be made again.
- **A space inside the number.** `X1 0.5` is read as `X10.5`, as Fanuc reads it, which takes the spaces out. Each such line gets a warning, for it may also be a letter that is missing. That Haas does the same is assumed.

## What was checked

No message does not mean that everything is right: perhaps it was not checked. The **Program** page has a list with each check, and the setup sheet has it too:

| | |
|---|---|
| **✓** | In order, with the data written under it. |
| **◇** | Nothing found, but a value was assumed or a part was left out: the stock is estimated, the stick-out of T3 is not given. |
| **⚠ ⛔** | Problems were found. A click goes to the first line, the next click to the next one. |
| **○** | Not checked, and why: no fixture chosen, no machine, the stock is off. |

To have more of it checked, give the real tools and stock, a fixture and your machine. When a line of the program could not be read, nothing below it is shown as simply in order.

## Analyze

**Messages → Analyze** goes through the program once more and looks for what is allowed but rarely meant:

- very short or doubled moves, and moves straight back over the one before;
- contours that nearly close, or cross themselves;
- tools that cut without being defined;
- units or G90 / G91 switched after the start;
- code after the end that nothing calls;
- on wire programs, a pass on the wrong side of the contour, or a start hole on the contour or in the part.
