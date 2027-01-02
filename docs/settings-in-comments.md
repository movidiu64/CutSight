# Settings in the program

What the simulation needs and a program does not carry can be written in the program itself, in comments that start
with `CUTSIGHT`. They go wherever the program goes, hold for that program only, and win over what is set in the viewer.
The machine skips them, as any comment. Each one is confirmed in the message list, or named there with the reason when it cannot be read.

```
(CUTSIGHT STOCK X0 Y0 Z-20 X100 Y80 Z0)
(CUTSIGHT T1 D10 FL30 SO45 HOLDER D32 L50 D50 L30)
(CUTSIGHT T2 D8 DRILL)
```

In Heidenhain programs, where a comment starts with a semicolon:

```
; CUTSIGHT STOCK D60 L40
```

| Comment | What it sets |
|---|---|
| `STOCK X0 Y0 Z-20 X100 Y80 Z0` | A block, from two opposite corners |
| `STOCK D60 L40` | A round bar along Z, its top at Z0; with one Z, that is the top (`D60 L40 Z2`) |
| `STOCK D60 Z-40 Z0 X10 Y5` | The same from bottom to top, with its centre |
| `STOCK D50 X-120 X0` | A round bar lying along X, as a rotary table holds it, from one end to the other; it lies round the axis of the table (`ROTARY`, or Y0 Z0 without it), unless `Y` and `Z` say where its middle is; `B20` is a hole along it. When its middle is given and `ROTARY` is not, the table is taken to turn round it |
| `STOCK FROM OP1 UP BACK ZERO LEFT FRONT`, `STOCK FROM OP1` | What another program leaves, for a part that is machined in several clampings. `OP1` is the file of the program before, beside this one, with or without its extension. `UP` is the side that is up now, as the part stood in that program: `TOP`, `BOTTOM`, `FRONT`, `BACK`, `LEFT` or `RIGHT`. It is taken as tipped the short way there, and for `BOTTOM` as turned over from side to side; `TURN 90`, `180` or `270` then turns it on the table, against the clock seen from above. `ZERO` is the point of the part where the zero is now, on the box round what is left of it: `LEFT` or `RIGHT`, `FRONT` or `BACK`, the middle where neither is said, and on top unless `BOTTOM` or `MIDDLE` is said. `X5 Y0 Z-2` after it is how far the zero is from that point. `STOCK FROM OP1` alone is for a part that stays clamped, with the same zero. The program before can start from another one in the same way. When it is not found or has an error, there is no stock and an error says so |
| `STOCK D50 B20 Z-80 Z1` | On a lathe: a bar with a hole along its axis. `B` is the diameter of the hole; without it the bar is solid |
| `VISE Y Z-12 W150 T40` | A vise that holds the stock between its jaws: the axis it presses along (`X` or `Y`), top of the jaws, width and thickness of a jaw; `C50` puts the middle of the jaws at X50 (at Y50 when they press along X), a position in the program and not a distance; without it, they stand at the middle of the stock |
| `CLAMP X-20 Y10 Z-20 X15 Y40 Z12` | A clamp, from two opposite corners; a line for each. Round, as a bolt: `CLAMP D20 X-10 Y25 Z0 Z30` |
| `CHUCK D160 X-110 L30 J110` | The chuck of a rotary table, which holds the end of the bar: its diameter and the X where its jaws end. `L` is how far the jaws stand out of its body and `J` the diameter over them; `W55` is how thick its body is, 60 mm without it. It holds the end at the left and the part goes towards X+; with `RIGHT` at the end it is the other way round. It stands on the axis of the table (`ROTARY`) and turns with the part |
| `CHUCK D160 Z-70 L30 J110` | On a lathe: the chuck, its diameter and the Z where its jaws end. `L` is how far the jaws stand out of its body and `J` the diameter over them; without both it counts as one round piece. `W55` is how thick its body is, 60 mm without it |
| `CHUCK2 D160 Z-25 L30 J90` | On a lathe: the chuck of the second spindle, its diameter and the Z up to which its jaws reach over the part, in the coordinates of the first side. `L`, `J` and `W` are as for `CHUCK`. It is there while the program has it closed |
| `TAILSTOCK D60 Z0 L35` | On a lathe: a centre in the face at `Z0`, with a point of 60° and, `L` behind the face, a body of diameter `D`. It is there all the time; in a Haas program from `M21` on, and not after `M22` |
| `FIXTURE NONE` | Nothing holds the part: for a program whose CAM folder has fixtures that are not to be used, or to leave out those kept in the viewer for it. What does hold it is given with the words above |
| `ROTARY Y0 Z-25` | A rotary table that turns the part about X, with `A`: where its axis is, in the coordinates of G54; without it at Y0 Z0. A90 brings the front of the part (−Y) up to the tool; `ROTARY Y0 Z-25 REVERSED` is for a table that turns the other way |
| `AXES A TABLE Y0 Z-50 C TABLE X0 Y0` | A mill with five axes: `A` or `B`, which tilts, and `C`, each a `TABLE` under the part or a `HEAD` that holds the tool. After a table stands a point of its axis in the coordinates of G54, with all axes at 0. As tables, C lies on the one that tilts; as heads, C carries it. `FROM -30 TO 120` is the travel in degrees, `REVERSED` turns the direction round. `Z-60 D400` after C is the disc of the table, its top and its diameter: it is drawn and checked for contact, e.g. `AXES B TABLE X0 Z-50 FROM -35 TO 110 C TABLE X0 Y0 Z-60 D400`. Without this comment two tables through the zero of G54 are assumed. One axis alone is all right too: `AXES B TABLE X0 Z-50` |
| `CENTRES ABSOLUTE` | The `I`, `J` and `K` of arcs are places in the program, for a mill that has them so without `G90.1`. With `CENTRES INCREMENTAL`, or without the comment, they are distances from the start of the arc, as on Fanuc, Haas and LinuxCNC. CutSight says when the arcs of a program fit only as places, and never takes them so by itself |
| `SPINDLE 2`, `SPINDLE 1` | On a lathe: from this line on the program works on the part in the second spindle, or at the main spindle again. Only needed where the codes of the machine do not tell it. This comment stands at its place in the program and not at the top |
| `POLAR RADIUS` | On a lathe: X between `G12.1` and `G13.1` is a radius, `POLAR DIAMETER` a diameter. Fanuc machines are set up either way; without it the arcs of the program tell, or the manual (a radius), with a message |
| `T1 D10 R1 FL30 SO45` | A tool: diameter, corner radius, flute length, stick-out; `BALL`, `DRILL`, `SPOT`, `CHAMFER` as in CAM tool comments |
| `T1 D10 FL22 SO35 HOLDER BT40-ER32-70` | A tool with its holder, by name: the taper (`BT40`, `SK40`, `CAT40`, `HSK-A63` …), what holds the tool with its size (`ER32`, `WELDON16`, `HYDRO12`, `SHRINK12`, or `ARBOR22` for a face mill) and the length from the nose of the spindle. The [sizes](holders.md) are those of the standards |
| `T1 D6 FL13 SH8 SO30` | `SH` is the shank where it is not as thick as the tool cuts |
| `T1 D10 FL30 SO45 HOLDER D32 L50 D50 L30` | The same with its holder: a diameter and a length for each step, from the tool up; a cone has two diameters, `D32/50 L30`. Without it, a collet chuck sized after the tool |
| `T5 FORM D25 L8 D12 L20 D12/16 L2 D16 L50 FL8 SO60` | A tool of any shape: its outline from the tip up, a diameter and a length for each step. `D12/16` is a cone; `R5` after the length a round side that bulges out, as of a ball (`D0/10 L5 R5`), and `R-5` one that goes in. Up to `FL` it cuts, also under material, as a T-slot cutter or a dovetail does. Above that it is the shank, which only must not touch, and what is above `SO` is the holder, unless one is given with `HOLDER`. Without `FL` it cuts up to the end of its widest part. **Tools** makes such a line from a STEP model |
| `T1 CNMG120408`, `T4 ID CCMT09T304` | On a lathe: a tool by the code of its insert (ISO, or ANSI as `CNMG-432`); `ID` for one that works inside. `R0.8` is the nose radius where no code gives it, `INSERT 35DEG` the angle of the corner, `TIP3` the direction of the tip as on the control (3 outside and 2 inside, both towards the chuck) |
| `T2 GROOVE W3 R0.2` | On a lathe: a grooving tool with its width; with `FACE`, one for grooves in the face |
| `T3 THREAD 60DEG`, `T3 THREAD 16ER 60DEG` | On a lathe: a threading tool with its angle. `16ER`, or `16IR` inside, is the size of the insert (11, 16, 22 or 27), which says how far it reaches beside the thread; without it the usual size for the lead is assumed |
| `T5 D8.5 DRILL` | On a lathe: a drill, as on a mill |
| `T1 CNMG120408 PCLNR2525M12`, `T4 CCMT09T304 A16R-SCLCR09 SO50` | On a lathe: the insert with the code of its holder, the second one a boring bar. It gives the size of the shank, and the angle of the edge, from which follows how steeply the contour can go down behind the nose |
| `T1 CNMG120408 KR95 SH25 WF32 LH28` | On a lathe: a holder by its sizes, without a code. `KR95` is the angle of the edge and `SH25` the size of the shank, or the diameter of a boring bar. `WF32` and `LH28` are, from the catalogue, the distance from the tip to the far side of the shank (to the middle of a bar) and the length of the head. `SO50` is how far a bar stands out of its holder or a grooving blade out of its shank. Shank and stick-out are checked against the part and the chuck when they are given |
| `T7 D8 RADIAL`, `T3 D12 AXIAL` | On a lathe: a driven tool, a mill or a drill with the sizes it has on a mill. `RADIAL` stands across the spindle, along X; `AXIAL` along it. Without the word the plane, the cycle or the first cut into the part tells |
| `G55 X100 Y0 Z0`, `G54.1 P2 X50` | A work offset, where that zero is from the one of G54; an axis left out is 0. Only the differences to G54 matter |
| `G55 X0 Z-100` | On a lathe: a work offset, where that zero is from the one of G54, with X as a diameter. For the second spindle it says where on the part the zero of the second side is, in the coordinates of the first one |
| `WIRE D0.25 G0.02 H40 F2` | Wire EDM: wire diameter, gap on each side, height of the part (only where the program sets none), average speed of a contour with all its passes (its length counted once), for the time where the program gives no F; any of them |
| `GUIDES U120 L27 T35 A30` | Wire EDM: from the table up to the upper guide and down to the lower one, travel of U and V to each side, largest angle of the wire in degrees; any of them. A taper that needs more gets a warning |
| `RATE C001 F2.5 C002 F6` | Wire EDM: the speed each cutting condition reaches (mm/min, or inches), for the time where the program gives no F; `S1 F2.5` on Fanuc. `RATE P3 F2`: a contour with 3 passes takes its length, counted once, at 2 mm/min for all of them together |
| `MACHINE Haas VF-2` | The machine, by the name it has under **Machines** in the viewer or among the [templates](machines.md), a mill, a lathe or a wire machine: its travels, spindle, feed and guides are checked, its rapids run as set there, and its control is used unless `CONTROL` is given |
| `CONTROL haas` | The control that the program is written for: `fanuc`, `fanuc-increments`, `haas`, `heidenhain-iso`, `philips-432`, `linuxcnc`, `fanuc-lathe`, `haas-lathe`, `sodick-wire`, `charmilles-wire`, `fanuc-wire` |
| `TEMPLATE Vise 150` | A template saved in the viewer, by its name: what the program does not say itself is taken from it, each value for itself and the fixture as a whole. So a CAM program that writes this one comment, with its own stock and tools, gives programs that open with the machine and the fixture already there. A tool of the template counts only where the program does not describe that tool, and not on a lathe. Signs, accents and capitals of the name make no difference. Change the template, and every program that names it follows |

- Positions are in program coordinates and in the units of the program (mm, or inches with G20 / G70 / INCH).
- The stock of a comment also wins over the blank of the program (BLK FORM, G30 / G31, G99).
- Capitals or not makes no difference. A comment that does not start with `CUTSIGHT` is never read as a setting.
- In Notepad++, the mouse held over such a comment shows what it takes.

## Written by the viewer

You do not have to type them. **Apply** in the cards of the viewer (stock, vise and clamps, tools, machine setup, machines)
writes the comment at the top of the program, under its number, or changes the one that is there. From then on, change
a number in the text and the picture follows.

- With Notepad++, one Undo takes it back, and the file is not saved until you save it. Without Notepad++, the file that is open is changed.
- Only what you change is written. *Auto* for the stock, or an empty field in **Machine setup**, takes the comment away.
- What has no comment stays in the viewer: a model (STEP, STL), the speed of each pass of the wire, how corners are rounded, the quality of the stock.
- Untick **Write it in the program** in a card to keep its values in the viewer, for every program without such a comment. The stock, a vise, clamps and the model of a fixture are kept for this program alone, and so is a tool that the program describes itself. The chuck of a lathe stays for every program.
- **Edit → Write them all** puts in all that the program is shown with: machine, stock, vise and clamps, work offsets it uses, tools, wire. A size that is only assumed is left out, but for the stock.
- **Setup → Template** has the templates. **Save a new template** keeps the setup that is on the screen under a name, also when nothing of it stands in the program, and you choose what of it. **Import a template** puts it into another program with all its values as comments, or only by its name (`TEMPLATE`). **Edit a template** changes its values or its name, or deletes it. Comments of the same kind that are there are replaced, the others stay. Millimetres and inches are converted. The templates are text files in `%APPDATA%\CutSight\Templates`.
- The editing tools take a block and the clamps along when the program is shifted, mirrored, rotated or scaled; a round stock, a vise, the chuck and the axes of rotary tables (`ROTARY`, `AXES`) only when it is shifted, and what stays is named. For the part of a program before (`STOCK FROM`) a shift changes where the zero is on it; the others leave it as it stands and say so. What comes from a `TEMPLATE` stays where it is.
