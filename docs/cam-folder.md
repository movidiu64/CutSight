# The folder of the CAM program

A CAM program knows what a G-code program does not say: the model of the part, the stock, the clamps, the tools with their holders, and
where the program zero is on the model. When that is in a folder with the name of the program and `.sim` at the end, beside it, CutSight
takes it over by itself when the program is opened:

```
bracket.nc
bracket.sim\setup.json, tools.json, part.stl, …
```

`bracket.nc.sim` is found too, and first. There is a [sample](../samples/mill-cam-folder.nc) with its folder.

## What writes it

[CamCraft](https://github.com/NeoTech/Camcraft) from 0.33, an open-source CAM program. Its command line writes the *sim job* of a setup:

```
camcraft-cli sim-job bracket.camproj -o bracket.sim
```

The folder has to be new or empty, so take the old one away before you write it again. CutSight reads the form `camcraft.sim-bundle.v1`, and any
other program may write it too.

## What is taken over

| From | What it becomes |
|---|---|
| `wcs_frames`, `origin` | The place of everything else: a coordinate of the program is one of the setup minus the origin |
| `sim_bundle.part` | The part for **Compare**. The comparison itself is switched on with its button |
| `analytic_stock` or `stock` | The stock: a block, a round bar along Z, or an STL |
| `workholding` | The fixture, drawn and checked. The table of the machine is left out, with a message |
| `tools.json` | Diameter, corner radius, flute length, stick-out, shank and holder of each tool. A holder that is marked as assumed there is left out |
| `plan` | Only compared with the program: how far both go in X, Y and Z |

## What wins

1. The `CUTSIGHT` comments of the program, each for what it sets ([settings](settings-in-comments.md)).
2. The folder.
3. What is set in the viewer: its stock, and the vise, clamps and tools set for this program.
4. The comments of CAM at the tools, completed from the tool table of the viewer. One that gives another diameter than the folder gets a warning; a tool called a drill stays one, for the
   folder has no shapes.

So a stock, a clamp or a tool changed in a card of the viewer goes into the program, as a comment, also when **Write it in the program** is not ticked.

In **Setup**, the stock and the fixtures of the folder have a choice of their own, **From CAM**. **Without** at the fixture leaves out what the
folder has, with `(CUTSIGHT FIXTURE NONE)` in the program, and **From CAM** takes that comment away again.

## When it does not fit

- The program cuts more than 0.05 mm farther or less far than the planned paths: a warning, for one of the two was written again without the
  other. A change that stays within the same limits is not seen.
- The program does not use the work offset of the folder: a warning. With an offset other than G54 everything stands where that offset
  is drawn.
- Nothing is taken over, with a warning, when the form or the units are not known, when there is more than one work offset or when it is turned.
- A file that cannot be read is told, and the others are used.
- For a lathe or a wire program the folder is left out.
