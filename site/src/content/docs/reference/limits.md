---
title: What it does not do
description: What CutSight leaves out or simplifies, so that you know what is left to check at the machine.
---

:::caution
A simulation without errors does not prove that a program is safe. Check it at the machine as you would without CutSight.
:::

- **The machine itself is not simulated**: no axes, travel limits, tool changer or table. The view is in the coordinates of the program.
- **Not checked for a crash**: the housing of the spindle above its nose, the table itself (but for a table C whose size you give in `AXES`), the other tools of a turret, and the two heads of a wire machine. Their sizes are not known. The nose of the spindle is taken as wide as is usual for the taper.
- **Tool lengths (H) are not used.** The path is shown at the programmed tip of the tool, so a wrong H is not seen.
- **Offsets kept in the machine are not known.** Work offsets can be given in **Setup → Zero points** or in the program; only the differences between them matter.
- **Times have no acceleration** and no tool changes that take the machine's own time.
- **[Five axes](../../use/simulation/#five-axes)** are A or B with C, on Fanuc, Haas and Heidenhain mills. Compensation in space is left out, and so are U, V and W. On lathes, a second turret is left out.
- **Comparing, and stock from a model,** see a milled part from above only, also when a rotary table has turned it. A turned part is compared all over, but for its threads.
- **Not every STEP file is read whole.** Faces that are damaged in the file, or bodies made only of surfaces, can be missing; CutSight says so beside the result.
- **Some codes are left out or simplified.** Each gets a message in the program, and the [table of its control](../../controls/) says what is done with it.

## Not checked against a manual yet

The tables of the controls mark what is known only from how programs are written, or not confirmed at all. The least sure at the moment are [Fanuc wire](../../controls/fanuc-wire/), for which no operator's manual was read, and parts of [Charmilles](../../controls/charmilles-wire/) and [Sodick](../../controls/sodick-wire/).

If CutSight reads a program differently from your machine, please [say so](https://github.com/movidiu64/CutSight/issues). A few lines with invented sizes that show the difference are enough; do not send a customer's program.

[What comes next](https://github.com/movidiu64/CutSight/blob/main/docs/roadmap.md)
