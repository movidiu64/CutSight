# Changelog

All notable changes to CutSight are listed here. Versions follow [Semantic Versioning](https://semver.org/):
a new major version may need changes on your side, minor versions add features, patches fix bugs.

## [Unreleased]

### Added
- **A tool that is too large for the contour (`G41` / `G42`): the message says what your control does.** Fanuc and Haas stop with alarm PS0041, Heidenhain with "Tool radius too large", LinuxCNC with an error. **MAHO / Philips 432 stops only at an inside arc smaller than the tool.** In a slot narrower than the tool it goes on: backwards along a straight bottom, and round nearly the whole circle when the bottom is an arc, through the part. That path is drawn and cut as the control runs it, with the angle and the radius in the message.
- **A neck or a slot narrower than the tool is told also when its sides are not next to each other in the program**, as between two pockets. The tool cut into both sides without a message, and a control that looks only a few blocks ahead may not stop either. The warning names both lines and how deep it cuts.
- **Programs with absolute arc centres.** In some programs `I` and `J` are the place of the centre, without `G90.1`. When the arcs fit only so, a message says it, and `(CUTSIGHT CENTRES ABSOLUTE)` in the program draws them so; in the editor of CutSight a button writes it. Nothing is taken so by itself, for Fanuc, Haas and LinuxCNC would stop or cut other arcs.
- **Spaces inside a number** (`Y- 5`, `X1 0.5`) are read as Fanuc reads them, as if they were not there. They were errors, and the line was left out. A space between the digits gets a warning with the number that is read, for a letter may be missing there; that Haas does the same is assumed, with a message. **Tidy the spaces** takes them out.

### Changed
- **MAHO / Philips 432: outside a corner the tool goes on to where the two offsets meet**, as the manual has it, and round an arc only when the path turns by more than 90°. It was an arc at every corner. The part is the same; the tool goes further out at the corners, and a step smaller than the radius is no longer an error.
- **Haas: `G65` with `L` gives the arguments for the first repetition only**, as its manual says; the local variables go on with what the repetition before left in them. Until now every repetition started with the arguments again, so a macro that counts up drilled the same place each time.
- **`G31` with cutter compensation on is an error on Fanuc** (the control stops with alarm PS0035) and a warning on Haas, which also gets one when `F` is missing in the block of the `G31`.

### Fixed
- **A probe's shank and holder are checked again.** Since `G31` no longer cuts, a holder that ran into a clamp, the vise, the chuck or the part on a probing move was not told, on mills, lathes and with a 4th or 5th axis; with `G38` of LinuxCNC it never was. The tip may still touch whatever it comes to. Where the tip can have touched the part before, and so stopped the move in time, the message is a warning that says so.
- **LinuxCNC, as its own interpreter does it**:
  - `G94` and `G95` forget the `F` of before, also when the same one was on already: a feed move without a new `F` is an error.
  - `G20` or `G21` in a place that the program does not come to (after `M2`, in a subroutine that is not called, in an `IF` that is not true) no longer changes the units of the program.
  - `#5161`–`#5163` and `#5181`–`#5183` give the position kept with `G28.1` and `G30.1`, and `G28` / `G30` go to one that is written there. They were 0.
  - `#5210` is 1 while an offset of `G92` or `G52` is applied.
  - An error for `G38` with feed per turn, for `G10` with a `P` or `L` that is not a whole number (`P1.5` changed the offset of `G54`) or with `I` / `J`, for a value given to `#5400`–`#5428`, and for `T1.5`, `H1.5` and `D1.5`.
- **MAHO / Philips 432 and Heidenhain ISO: inch or millimetres after the end of the program** no longer change what runs before it.
- **Fanuc and Haas with straight outside corners: a step smaller than the cutter radius** was an error and was drawn with the tool going back into the floor of the step. The control goes straight on, without an alarm.
- **`G31` (probing) no longer cuts the stock.** It was drawn like `G01`, so a rapid that came later through the same place gave no message. The way straight back out of the probing is no contact, also with `G38` of LinuxCNC, where it was told as a rapid in the stock.
- **An alarm (`#3000`) that comes either way ends the simulation again.** One condition on the place that the probe found was enough for every later alarm to be only a warning. Now it is one as long as the condition decides whether the program comes there.
- **A check that the probe found the part (`IF … GOTO`, else `#3000`) no longer ends the simulation in the alarm.** It goes on as if the part was there, with a warning, and the cuts after it are seen. A `GOTO` whose target comes from the probing gets a warning too.
- **Another program in the same file no longer changes the one that runs.** After `M02` or `M30`, or in a subprogram that nothing calls, units, and on wire machines `H` registers, `TP` / `TN`, `FLAG3D`, part height and wire threading, were taken as if they belonged to it. CutSight says when it leaves such lines out.
- **Charmilles and Fanuc wire: the part height is read in the units of its own line** when a program has both inches and millimetres; it could be 25.4 times too large or too small.
- **Fanuc wire: a `G10` that is left out** no longer changes the offset or the feed of the cuts after it.
- **LinuxCNC**: `G10 L20` with only some of the axes in a turned coordinate system, `G92` with only some of them after another `G92` or `G52` (the other axes keep their offset), and an error for `G10 L20` with `R`.
- **Heidenhain: `IS DEFINED` and `IS UNDEFINED`** (`D09`, `FN 9`) jump to the label. The line was left out, with a warning.
- **Haas lathes: a place read with `G171` on** (`#5041`, `#5061`) gets a warning: whether the control gives a radius or a diameter there is not in the manual.
- **After the export of a large part, the memory that it took is given back.** CutSight could stay at several gigabytes until another program was opened.
- **The window no longer stops for a moment while a large part is exported.**
- **STEP and IGES: a slot that runs out through a side is one floor, two walls and its round end.** It came out in split faces, and now and then as a solid that CAD had to repair. So did the rounds at the foot of a slot where it ends, an arc of more than half a circle beside another cut, and a small rest of a round, which could show as a whole ring in CAD.
- **STEP and IGES: the bottom of a hole that a ball mill cuts in a circle smaller than itself** is read by CAD as it is. It could be taken for another part of the same round.
- **STEP and IGES: the faces no longer depend on how fine the stock is.** The same hole could come out as one round face at one setting of the quality, and with patches of small flat faces in it at another.
- **STEP and IGES: CAD no longer tells that it repaired a part with round holes.** A wall or a floor that goes all the way round is written cut open along one line, the seam, as CAD has it. Until now it added that line by itself, and SolidCraft showed a yellow sign. The line between the floor of a round pocket and the round at its wall is an exact circle now, the wall, the chamfer and the floor of one hole have exactly the same axis, and a rounded floor closes exactly on it: SolidCraft told of such holes that they need repair. The sign can still come where a cut is given in small flat faces.
- **Export of a part cut on a 4- or 5-axis mill from below too**: it could end with an error where a cut from below comes out of the bottom of the block.
- **An angle typed wrong, such as `A99999999.`, no longer fills the memory.** More than 1,000 turns in one move are an error, and the move is only drawn roughly. Fewer turns are drawn as round as they are: on 5-axis mills a long spiral in one move had corners.
- **While you type a program, nothing unfinished stops the reading**: a letter that hangs on another word on a 5-axis mill (`GA43.4`), and an arc with `R` on a lathe that ends where it starts. Both give a message now.
- **A jump far ahead in a heavy program no longer holds the window.** Right after it was opened, or when **Stock** was turned on in the middle, the window could stand still until the stock was cut up to there. Now it goes on, and the stock follows in steps. Until it is there it cannot be measured or exported.
- STEP and IGES still have their limit where several rounded cuts run through each other: there the faces can be split into small flat ones, and now and then CAD has one to repair.

## [0.12.0] - 2027-01-02

### Added
- **Export the cut stock: STEP, IGES, STL, 3MF or OBJ.** In **File → Export stock…** choose the format. The part is written as it is shown: after the whole program, or in the middle of the simulation, without the pieces that were taken out.
  - **STEP and IGES are solids with real faces**: planes, cylinders, cones, spheres and rounds, with exact corners, not thousands of triangles. For milling, turning and wire.
  - **Steps of hundredths of a millimetre are there, at their depth**: a recess of 0.02 mm, a place finished 0.03 mm deeper than the floor round it. So is the top of a wall much thinner than the cells of the simulation.
  - Freely curved surfaces, as a ball mill leaves them, become small flat faces; the message at the end says how many and how near they are. It also says when a face is only nearly what was cut.
  - STL, 3MF and OBJ are closed for printing and CAM: every edge belongs to two triangles, also where two parts only touch.
  - The card says which moment of the simulation is exported, and on a lathe, before you save, that the cuts of driven tools will be missing.
  - It is worked out in the background and only when asked for, with a bar that shows how far it is and can stop it.
  - On a lathe, what driven tools cut is not in the file yet (it says so), and a thread is written as rings.
  - Known limits of STEP and IGES: a slot that runs out through a side can come out in split faces, and now and then as a solid that CAD has to repair; a small rest of a rounded edge can show as a whole ring in CAD. Look at the volume there, or take STL.
- **Compare with a model that has another zero than the program.** The page of **Compare** has **Zero of the model**: choose the side that is up and the point of the model where the zero is, on the page or by a click on the model in the view, as for a part from the clamping before. Until now such a model gave nearly everything out of tolerance, and had to be moved in CAD.
  - **Find the place** does it by itself for milling: it tries every side and every turn of 90°, and takes the place where the model fits best on what the program cuts. When two places fit equally well, it says so. The numbers of the place stay on the page: a zero that is wrong in the program shows there.
  - The place is kept for the program. **In a part with several clampings it goes along**: put the model in its place once, in the first program, and choose it in the menu of **Compare** in the others.
  - When a model does not lie where the program cuts, the page says so.
  - On a lathe, choose the side of the model that is at the free end, and where Z0 is.
- **In a part with several clampings, a program says when one before it has a collision of its own.** It took over the part as if nothing had happened, and the message stood only in the other program. Now a warning names the file, the line and what runs into what, in the stock or in the fixture; the setup sheet has it too, and the list of checks says that the programs before were looked at. It is worked out after the open program, which is not slower for it, and goes away once the other program is corrected and saved.
- **Every surface of the cut stock can be measured, and you see which one it is.** With **Measure → Stock**, the surface under the mouse lights up in green with its outline, also where it goes on behind the material; the ones you click stay lit.
  - **Radius**: rounded corners and holes in any direction, also on a part that lies on its side and in what an earlier clamping cut; rounds at a floor, cones, spheres. With it come the diameter, the centre, the length and how far it goes round.
  - **Sizes**: a surface gives its length and width, its angle when it is tilted, the free space in front of it and the material behind it. A floor also gives its depth from the top and the pocket round it.
  - **Edges and corners** are exact, with the length of a straight edge and the radius of a round one.
  - **Between two**: distance and angle between two surfaces, edges, corners or axes, in any direction; from a hole to a wall or to another hole it is measured from the axes.
  - The sizes are drawn as dimensions on the part, and can be kept in the view as before.
  - A surface that is not quite the shape it is measured as, such as an arc that CAM wrote in short lines, says how far off it is.

### Fixed
- **A rapid through a thin web is told wherever the web stands.** What two slots leave between them, or circles in the middle of a hole, could be thinner than a cell of the stock: then a tool that came down on it at rapid gave no message, or gave one only when everything was shifted a little. It is now looked for between the cuts themselves, from 0.04 mm on, and for the shank and the holder too.
- **In a part with three clampings or more, a change while the programs before were being read** could leave the later readings cut off.
- **A program before that is replaced by another file with the same date and length** is read again as soon as this one is. Until now the old part stayed.
- **Measuring in a later clamping knows what the clampings before have cut.** It took their walls and pockets as steps of the grid, or missed them.
- With **Section** open, a click while measuring takes the surface and no longer moves the section.
- **Haas lathes: X is a radius after `G171`, until `G172`, `G170` or the end of the program.** It was read as a diameter, so the part came out half as thick. A program with one of these codes is also known as one for a Haas lathe by itself.
- **Macro calls with `I`, `J` and `K` more than once** (`G65 P9010 I1. J2. K3. I4. J5.`) give them to #4 – #33 in their order, on Fanuc and Haas. The second one was an error, and the macro got wrong values.
- **An alarm in a program with `G31` no longer ends the simulation** when only the skip signal of the machine can tell whether it comes. #5061 – #5063 are the programmed end of the move, and a warning says what depends on them. The same for #5070 of LinuxCNC after `G38.3` and `G38.5`.
- **Haas `G150`** finds its outline at `N` in the same program, as the control does, and only then looks for a subprogram `O`. A macro variable in the outline gets a warning, because Haas does not allow one there. New block numbers keep `P` and `N` together.
- **Heidenhain**: `FN 0: Q5 = SET UNDEFINED` (`D00 Q5 SET UNDEFINED`) works: a move with such a parameter is left out with a warning, as on the control. It went to 0. The old pecking cycle `G83 P01 …` starts to feed again 0.6 mm above the last depth, and no longer 0.5 mm.
- **LinuxCNC**: `M7`, `M8` and `M9` are no errors any more.
- **Sodick**: `FLAG7D` counts from its line on, so one after `M02` no longer changes the offsets of what was cut before. When `TP` / `TN` change for a later contour, the angle of the wire and the travel of U / V are checked with the heights of each contour; the part is still drawn between the first ones, and a warning says so. `R` without `G41` or `G42` gets a warning: the control needs one of them.
- **Fanuc wire**: a `G10` line with cutting conditions in X and Y no longer draws a cut.
- **Fanuc and Haas mills, with a rotary axis: `G10 L2` with A, B or C in the middle of a program turns the table** for what follows, as does a new external offset (P0). Until now the next side was cut on top of the one before, without a word.
- **A bolt circle with `G16` and repeats** (`G91 Y30. K3`) has its holes round the circle. They were all drilled at one place.
- **P beside `G54` is the pause of the cycle or the number of the subprogram** that stands in the same block (`G54 G82 … P500`, `G54 M98 P1000`). It was read as G54.1 P, with a wrong warning, or with the hole at another work offset. On Haas a P with G54 alone has no meaning, and that is said.
- **`M99 P…` in the main program goes on at its block**, for example `/M99 P100` in front of an operation. The simulation ended there. When it would go round without an end, the program is simulated once.
- **Words beside the number of a subprogram are run** (`O2000 G91`). They were skipped, so the subprogram went to other places.
- **The variable `#4005`** gives G93, G94 or G95, whichever is in force, and no longer always 94; `#4109` is right with G93 in inch programs.
- **Optional block skip: `/1` to `/9`, several of them, and a slash after `N` or in the middle of a block** are read. They were errors on good programs. New block numbers keep them in place.
- **A drilling cycle with `G41` / `G42` still on** has its holes where they are programmed, as the control does, with a note. They were drawn beside by the radius.
- **`G68.2` and `G268` with numbers without a point** are read in increments when "Fanuc increments" is the control: X50000 is 50 mm.
- **Fanuc: `G92` ends the `G52` of the axes that it names**, so a later `G52 X0` no longer shifts the program.
- **`POPEN`, `PCLOS`, `BPRNT[…]` and `DPRNT[…]`** are no errors any more.
- **Fanuc programs with names**: `<PART1>`, `M98 <SUB1>` and `G65 <SUB1>`, in the same file or as SUB1.nc beside it.
- **`G93` without F in a cutting block** is an error: every block needs its own there.
- **The pause P of `G76`, `G82`, `G88` and `G89`** is in the time of the program.
- **I, J and K in the block of `G40`** no longer ask whether a G02 is missing. They are the direction in which the tool leaves the contour, and a warning says that it is not simulated. A new plane in that block no longer makes the path jump.
- **`G28` and `G53` in Z under a mirror or a scale in Z** go up. The rapid was drawn down through the part.
- **Forms of `G10` that are not read** (without L or P) get a warning.
- **`DO1` … `END1` without `WHILE`** goes round until a GOTO leaves it.
- **M in the arguments of `G65`** is a number for the macro: no more note about an unknown code.
- **A turn of the table with the tip on its axis** is in the time of the program.
- **A neck thinner than the cutter that goes through solid material is told also on arcs, on ramps and in paths of short lines**, as CAM writes them. It was told only on a long straight line.
- **A thin pin or web is told also when the rapid comes out under the part**, as in a hole or slot that goes through. It was told only when the rapid stopped inside.
- **Good programs get fewer false collisions**: a rapid over a hollow that an arc in `G18` or `G19` has cut; a slanting rapid of a custom tool (`FORM`); a tool with a neck that plunges; on a tilted plane, a holder that is narrower above its nut, or a collar on the neck of a custom tool, which counted as wide as its widest place all the way up.
- The wall over a T-slot has the colour of the same operation however the program is played up to it.
- **Heidenhain: a cycle value written as a Q parameter counts** (`Q374=+Q5`, `Q379=+Q20` on a line of its own). In many cycles it was left out without a message, so a slot turned by `Q374=+Q5` lay along X.
- **Heidenhain `CYCL CALL POS`** (in ISO `G79:G00 X… Y… Z…`) goes as on the control: first in the plane and then down, or first up when the tool is below the surface. Its Z shifts the cycle for that call. The tool went straight down to that Z on a slant, which gave collisions on good programs, and the hole ended at the wrong depth.
- **Shifting, mirroring and turning a Klartext program** changes the X and Y of `CYCL CALL POS` too. They stayed as they were.
- **Heidenhain Klartext: what stands after `M103`, `M118`, `M120`, `M124` or `M128` in a block is read.** `L X+20 R0 FMAX M103 F20 M99` drilled no hole, and after `M128 M3` a warning said that the spindle stands still.
- **Heidenhain tool calls with `DL`, `DR` or `DR2`** get a message whenever one of them is not 0, `DR+0.5` too, and none for `DR2+0`. In ISO programs they gave errors, and `DL+1` called label 1.
- **Heidenhain tool calls `TOOL CALL 12.1` and `TOOL CALL Q5`** change the tool: 12.1 is read as tool 12, with a warning, and Q5 by its value. They were passed over without a message. A name in a string parameter (`QS5`) gets a warning.
- **Heidenhain `M89` ends with the next cycle definition**, not only with `M99`, and a datum shift (`CYCL DEF 7`) no longer makes a hole while it is on.
- Heidenhain: a string parameter (`QS1 = "MILL"`) no longer changes `Q1`; labels and tools with names are no longer mixed up with labels and tools that have high numbers; `M140 MB+Q5` is read; the arc of `DEP LCT` has the feed and the line of its own block; comments before `BEGIN PGM` are passed over.
- Heidenhain: subprograms may be nested 19 deep, and programs that call each other 19 more, as on the TNC 640. From the 16th on they were an error that named an alarm of Fanuc.
- **Heidenhain programs in inches: `F` is in tenths of an inch per minute**, as on the control, and the feeds of the cycles too. The feeds were ten times too high and the times too short.
- **Lathes: a subprogram called between `P` and `Q` of `G70`–`G73`** was skipped without a word, and its part of the figure was missing. On a Haas it now runs as a part of the figure. On a Fanuc, which allows no call there, it is an error and the cycle is left out.
- **Lathes: the tip direction that no comment gives** is worked out from the cuts and from the figures of `G71`–`G73`, and no longer from the way in with `G41` / `G42`. A tool could be drawn turned over, with a wrong path and rapids "in the stock".
- **Lathes: the way out of a thread is clear wherever the thread ends.** A thread without run-out that ends after a part of a turn (`G32`, `G76` with a run-out of 0, `G92` after `M24` on a Haas) was told as a rapid into the stock.
- **Lathes: a threading insert is as wide as the usual ones**, and no longer 3.5 mm to each side: it is clear of a shoulder behind a normal thread undercut, and leaves its corner standing. Its size can be given (`T3 THREAD 16ER 60DEG`); without it that for the lead is assumed, and a contact that comes only from this is a warning.
- **Lathes: the bar of a threading or grooving tool for inside** stands beside the insert, as far off as `WF` says, and not ahead of it. A bar of 16 mm was told to hit the wall of a bore of 23 mm.
- **Lathes: a part that was cut off is gone for the next tool** where no second spindle takes it. The next part from the same bar, or a bar stop, seemed to run into it. A message says where it was cut off.
- **Lathes: home is outside the part also when `X` is written with variables** or in another file. `G28 U0` could go back into the bar.
- **Haas lathes: `G10 L10`, `L1` and `L11`** set the nose radius and the tip direction. They were left out without a word.
- **Haas lathes: `D` of `G74` and `G75`** is the relief at the bottom of the groove, as on the control. It was left out without a word.
- **Lathes: a boring tool given with `TIP2`** (or `TIP1`, `TIP6`, also from `G10 … Q2`) is held by a bar, and not by a shank across the part.
- **Lathes: `G98` or `G99` inside a figure** no longer changes the feed of the roughing, which could take hours.
- **Lathes: the cone `R` of `G90`, `G92` and `G94`** ends with their other values, after a code such as `G50 S` or `G28`.
- **Lathes: `G96` is told to have no limit only when it cuts without one.** `G50 S` may stand in a later block.
- **Lathes: an insert that is too large for its hole** is told, where its code says how large it is.
- **Wire: a taper that does not fit into a corner of the other face is an error.** A small inside radius, or a step shorter than the lean, closes up there, and the wire cuts into the part: until now this was drawn without a word. For Sodick, Fanuc and Charmilles.
- **Wire: a side with taper angle 0 between leaning sides stays upright.** It was drawn leaning by the angle of the next side, in the view, in the stock and in the DXF of the other face. Where the angle changes at a corner, the two sides now meet there on both faces, also round the outside corners of a punch.
- **Wire: the first contour of a program whose wire is threaded by hand is cut too.** With a contour before the first `T91`, `M60` or `M06`, the wire was taken as not threaded: no kerf, no pass, no check of the clamps. Now it cuts, with a warning.
- **Charmilles `U` / `V` and Fanuc wire `G10 … R` follow the `G90` / `G91` and the units of their own block.** They were read in those of the block before, so the other face or the offset came out wrong.
- **Sodick `M06` (a move without power) is checked against the clamps and the stock** while the wire is threaded, as a rapid is.
- **Wire: a taper angle in the same cut as `U` / `V`, or as a shape of its own for the other face, gets a warning.** The angle was left out without a word. On Fanuc wire, `U0 V0` in a block with a taper angle brings the wire upright first.
- **Sodick: a taper with a mirror or an axis exchange on** (`G05`, `G06`, `G08`) gets a warning: the manual says the machine may not turn the taper over by itself, so check it on a dry run.
- **Sodick**: `M98`, `M99` and `M199` no longer get the note that they are not known, and have their tips. `FLAG7D` also adds to a register that `G83` has set.
- **Analyze no longer says that a wire contour crosses itself when it is cut a little past its start**, nor that a block that only leans the wire is a very short cutting move.
- **LinuxCNC: errors in more places where the control stops**: `G28`, `G30`, `G53`, `G54` – `G59.3` and `G38` with cutter compensation on, a cutting line without `F` in `G93`, drilling cycles in `G93`, `G86` with the spindle stopped, a negative `P` or `H`, and a move after `G40` that is shorter than the cutter diameter. Its messages no longer name alarms of Fanuc, and a `G40` in the block of a drilling cycle is no error.
- **Edits look at blocks with `/` both ways.** From places to distances (G90 / G91) and back, rotate, mirror, scale, shift, arcs and units are now checked with the skip switch off and on. Until now the program could end somewhere else when the machine left those blocks out. Where a line cannot be right for both, it stays as it is or the edit says why it does nothing.
- **Feeds and speeds by percent leave a thread in a subprogram its pitch.** The speed of the tool was raised and the feed of the tap in the subprogram, or in a program in another file, was not.
- **Feeds by percent for one tool name what goes along and what stays**: a tool without an `F` or `S` of its own, which goes on with that of the tool before; the feeds in a subprogram. When that would change the pitch of a thread, nothing is changed.
- **Shift, mirror, rotate and scale say when a called program is not found.** It stayed at its old place without a word. When places are handed to it (`G65 P9010 X50. Y30.`), nothing is changed.
- **A shift takes a round stock along that is written without its centre or its Z** (`STOCK D60 L40`), and the axes of a 5-axis machine (`AXES`). What stays when the program is mirrored, rotated or scaled (a round stock, `BLK FORM CYLINDER`, `ROTARY`, `AXES`) is named.
- **Stock, clamps and tools written with a decimal comma or with `=`** (`X0,5`, `X=100`) are changed right by the edits. They came out as `X0.5,5`.
- **New block numbers leave the parameters of `G10 L50` / `G10 L52` alone.** `N1820` between them and `G11` is the number of a parameter, and it was written anew like a block number: the program would have written to other parameters. Such a program is not changed into other units.
- **New block numbers keep the jump of `M96 P` on Haas**, and a block that is a target of it keeps its number.
- **Millimetres to inches and back**: `G64 P Q` of LinuxCNC, `E` of Haas `G187`, and `AXES` and `G154` in `CUTSIGHT` comments are changed too; `J` of Haas `G84` and `G74` (how much faster the tap comes out) and `R` of `G05.1` stay, for they are no lengths. An ordinary drilling with pecks is no longer refused.
- **Haas lathes: `N5 G107`**, the end of a cylinder with a block number, is no error any more.
- **Lines taken into a comment all come back**: also `N10 #101=5.`, `END1`, `STOP`, `Q5 = Q1 + 2`, `POPEN`. They stayed comments among the others, and the program ran without them. A note such as `(END OF THE ROUGHING)` stays a note.
- **A file that begins with the mark of UTF-8 or UTF-16 and is not in it all through** keeps its bytes when it is saved. Letters with accents were lost.
- **Closing the viewer while Notepad++ does not answer** no longer leaves it running without a window.
- A work offset with an endless number (`G54.1 P99999999999`) in a `CUTSIGHT` comment no longer stops the settings from being written.
- An update that was cut off half way is completed at the next start; the file that was missing was deleted.
- A file with a very long line of blanks no longer holds up Notepad++ when it is opened.
- Romanian: "saniile", "saniilor" are now "săniile", "săniilor".
- **What you type while an update is downloaded is no longer lost.** CutSight asks again about changes that are not saved before it restarts. With **Cancel** it goes on, and the new version starts the next time, or with **Restart now** in the settings.
- **Letters typed while the simulation plays stay where you type them.** The caret went along with the tool, so they were put into the lines that the tool was on, and lines that were chosen were lost. Now the caret goes along only until you click or type in the text; then the line of the tool is marked in blue instead, until the next start or step. In Notepad++ the caret stays too, once you put it somewhere else.
- **A save that fails half-way leaves the old file whole.** On a full disk, the program in the file was cut off in the middle.
- **Step forward goes through every move.** At a move shorter than a thousandth of a second, as in a fine profile or at the end of a thread, it stopped for ever.
- **The control, stock, fixture and tools that you choose for a program stay with it when you save it** for the first time or under another name. Until then the program could be read in another way after the save, as with X1000 in increments. Those of a new program that was closed without saving no longer come back with the next "new 1".
- **Replace all in the chosen lines** replaces in those lines also after something was written above them. It took the lines that had come to their place.
- **A subprogram that is written anew, or comes later,** is read when you come back to the window.
- A program that was still being written when you came back to the window is read the next time. It was left out for good.
- **Subprograms in files with an old encoding** keep the accents and signs of their comments: `(FREZA Ø16)` gave no tool size there. The same for the other program in **Compare**: two equal files with such a comment could differ.
- One value in the settings that this version does not know, as after going back to an older version, no longer drops all the others at every start.
- An empty entry in the file of the tool table no longer keeps CutSight from starting.
- Closing the window twice no longer asks twice about changes that are not saved.
- On Linux, `part.nc` and `PART.nc` are two programs: the second one took over the time and the hidden operations of the first.
- The questions have the size of the other texts, and with large texts the buttons of the next step go below each other where they were cut off.
- **Measuring sees walls and ribs that are thinner than a cell of the stock.** The free space and the material behind a surface went through them, and close beside an edge the material under a floor was wrong.
- **A custom tool can be made from a coarse STL**, as CAD writes it with its usual settings. It was refused with "This is not a tool that turns".
- **A model in another unit no longer holds up "Find the place"** in Compare: it says at once that the model fits nowhere. An STL with a corner that is no number is refused with a message.

## [0.11.0] - 2026-12-29

### Added
- **A part in several clampings, each with its own program: a program can start from the part that the one before it leaves.** No model is needed in between. In **Setup → Stock → Clamping before**, choose the program, the side that is up now (or click that side on the part) and the point of the part where the zero is. It is one line in the program: `(CUTSIGHT STOCK FROM OP1 UP BACK ZERO LEFT FRONT)`. For milling, with turns of 90°; the programs stand in the same folder.
  - The program before is cut again on the part as it lies now, so walls, pockets and holes are as exact from every side, and collisions and measures count with them.
  - The zero points are on what is left of the part, not on the block it began as.
  - **All programs of the part are listed over the operations**, in their order, as soon as one names another. A click opens a program, in Notepad++ too.
  - When a program before is changed and saved, the ones after it start from its new part, and a message says so. When it is missing or has an error, that is an error here too, and there is no full block in its place.
  - When CAM writes the program anew and the line is gone, CutSight offers to put it back.
  - There are [three programs to try](https://github.com/movidiu64/CutSight/tree/main/samples/three-clampings).

### Changed
- **The view turns over the top and under the bottom without an end.** It stopped when it looked straight down or straight up, which came in the way of a part that lies on another side. On a mill it now turns about the middle of the stock, and no longer about that of the path with its high retracts, so a part turns in the same way in every clamping.

## [0.10.2] - 2026-12-29

### Changed
- **The errors are counted over the list of messages**, with the warnings and the notes: *4 errors · 0 warnings · 3 notes*. The report of **Analyze** said *0 checks flagged* there, which was only what it had added itself. When the filters hide errors, a button says how many and shows them.
- What the tools run into, in the stock and in the fixture, is now under **Checks** in that list, no longer under *General*.
- **Without a program, the panel on the right says how to begin**, with a button that opens one, and there is no empty list of operations.
- For a wire program, the next step asks for the machine because of its travels, and no longer speaks of speeds.

### Fixed
- **After an edit, collisions could be told on the wrong line and with the wrong depth.** The moves that an edit leaves as they were are not cut again, but their collisions were kept as they had been put together for the lines before it. So with a loop written out as blocks, four plunges into the stock were one error, with the depth of the last one on the line of the first; the other way round, one line had four errors; and a loop with one turn less kept the depth of the turn that was gone. Opened anew, the same program was told right. An edit now tells exactly what opening the program does.
- **A rapid that goes a little into a wall could pass without a message**: the stock is made of cells, and only their middles were looked at. Back into a slot 0.1 mm beside its middle, it depended on where the cells lay whether it was told; now it is told anywhere, from about 0.025 mm on, and with its full depth. The same went for a holder or a thick shank beside a wall, also with the tool leaning, and for **a mill or a drill thinner than a cell**, which could go at rapid into the full block of a large part.
- **Two tools that come to the same line, in a subprogram, were told as one**, with the depth of one and the number of the other: an error of T2 could so become a warning of T1. Each tool now has its own message, in milling, in turning and in the chuck of a lathe.
- `tools/inspect.cs --stock` calls a shank or a holder in the stock an error where the viewer does, and ends with exit code 1. It was only a warning there.
- **Fit put the part under the list of operations** on a small screen or with large texts, where that list is long, as with a turned part of five tools. The part now goes to the place where it is seen largest, clear of the panels and of the cube, and a long list leaves room for it and scrolls.
- **In a narrow window the time could not be dragged**: nothing was left of its bar. What stands beside it now makes room, a little at a time, and first what has another way too.
- In a narrow window the operations and the panel on the right lay over each other. Where there is no room for both, the one that was asked for last is shown.

## [0.10.1] - 2026-12-28

### Changed
- **Settings has a window of its own**, with six pages: General, View and mouse, Editor, Updates, AI programs, Log and about. It stays open while you try them on the simulation, and what was set before stays as it was. In Notepad++ it has no Editor page. The editor of CutSight has there the size of its letters, long lines and signs too.
- **Each setting has one place.** What stood in two of them is now only here:
  - how fine the stock is cut: Settings → View and mouse;
  - G54 to G59: Setup → Zero points;
  - the diameter of the wire and its gap: Tools, where a button also forgets them;
  - how see-through the stock is: Display, and beside Measure;
  - the white and the dark colours: Settings → General;
  - numbering, spaces, feeds and speeds: the Edit menu on the bar.
- **3D model** is the new name of *From a model*, for the stock and the fixture.
- **The list of messages goes down to the play bar**, with the view cube beside it, so that more of them are seen at once.
- **Fit keeps the part clear of the cards.** Where the panels leave little room between them, as on a small screen or with large texts, the part is shown below the list of operations.
- **Less memory with several long programs open.** Of the programs in the other tabs only the finished stock is kept, no longer all their moves: seven programs
  of 100,000 lines took about 360 MB for that, now about 10. Going back to one still shows its stock without cutting it again.

### Fixed
- On a small screen with large texts, as 1366 × 768 at 130%, the lower rows of the setup were hidden under the next step.
- **The Messages button keeps its name** when there are errors or warnings.
- **Close on the Template tab of Setup no longer drops in silence** a stock, a vise or a zero that was chosen on the other tabs and not applied. The page says so now, with **Cancel** and **Show it**.
- After another program or a new tab is opened, the status line no longer shows a line of the program before.
- A name too long for its tile goes on a second line instead of being cut.
- The tabs of the panel stay on one row when there are both errors and warnings: **Measure** went to a second one.
- The opacity beside Measure did nothing when it was moved.
- **A thin tool in a tilted plane was told to run into a clamp that it only passed.** The more room the fixture took on the table, the thicker a small cutter was taken: with a second clamp 100 mm away, one of 0.5 mm that passed at 0.05 mm was an error. A tool that leans is now held against the fixture exactly as it is. Contacts of up to some tenths of a millimetre, at an edge or with the rim of the tool, that went untold before are told now, and the check is several times faster.
- **A program with a tilted plane anywhere in it lost the warnings about close passes**, those of its upright moves too. They stay now, and the list of checks says that a leaning tool is only checked for contact, not for how near it passes.
- `tools/inspect.cs`: with `--json -` or `--csv -` it said nothing about the stock and the fixture and ended as if all was well, and a JSON file left those messages out. The exit code is now the same however the answer is written, and the JSON has all messages, and what was checked and what not.
- Programs opened while the window is minimised, as an AI program can do, each left their stock in memory until the window was back.

### Security
- **Updates from inside CutSight are signed.** Before, a download was only compared with the digest that GitHub gives beside it. Now each version, and each test build, has a list of its files signed with the key of the project, and **Update and restart** installs nothing without it: not a file that somebody else has put in the place of ours, and not an older version under a new number. This holds for updates made from this version on; the update to it is still checked the old way.

## [0.10.0] - 2026-12-28

### Added
- **CutSight has its own editor.** Without Notepad++, the program is beside the 3D view, in an editor for CNC programs:
  - the colours of each control, and each operation with its colour beside its lines, folded with a click;
  - the codes that fit come up while you type, with what they do, and the `CUTSIGHT` comments too; Tab writes one and goes from number to number;
  - the mouse over a code says what it does; what is wrong is underlined, with a button that puts it right where that is clear;
  - several programs in tabs, with arrows, the mouse wheel and a list to reach them all when there are many; files dragged onto the window, find and replace, bookmarks, the keys of Notepad++;
  - the programs that were open come back at the next start, each at its line (Settings → At the start turns it off), and File → Recent programs… has the ones before them. Ctrl+Shift+T opens the one closed last. The viewer in Notepad++ does neither: Notepad++ remembers its own files;
  - a file is saved with the encoding and the line ends that it had, and is read again when another program writes it anew.
- **Five axes on mills**, for Fanuc, Haas and Heidenhain programs with A or B, and C, as tables under the part or heads that hold the tool:
  - tool centre point control: G43.4 and G43.5, Haas G234, Heidenhain M128 and FUNCTION TCPM, LN with TX TY TZ;
  - tilted planes with the axes that turn to them: G68.2 in all its ways (P0–P4), G68.3, G68.4, G53.1, G53.6, Haas G268 and G253, PLANE with MOVE, TURN, STAY and SEQ. A cut with the tool not square to the plane is an error;
  - Haas G254, with the zero carried round, and programs in the coordinates of the machine, as CAM systems write them;
  - `(CUTSIGHT AXES A TABLE Y0 Z-50 C TABLE X0 Y0 Z-60 D400)` says how the machine is built, its travel (`FROM -30 TO 120`) and the size of its table, which is drawn and checked for contact. Without it a message says what is assumed;
  - the stock is cut by the tool as it leans, tools and holders are checked at every angle, and so are the travels of the machine. Three samples show it: `mill-5axis-…`.
- **The installer asks where you write your programs**: in Notepad++, with the plugin, or in CutSight, with its own editor. This is in the place of "only the viewer", which showed no code.
- **A white window**, the 3D view too, in Notepad++ and without it: Settings → Colours.
- **A small log** (Settings → Log) for finding out what went wrong: errors, starts and updates, the graphics card, memory, and how long the pictures of the simulation take. It stays on your computer, never takes more than 1 MB, and holds nothing of your programs, not even their names.
- **Feeds and speeds by percent** (Edit menu): every F and S of the program, or of one tool, raised or lowered. A tool that cuts a thread keeps both, since they belong together, and what comes from a variable stays; the list says so before anything is changed.
- **CutSight for Linux** (64-bit), the same window with its editor, STEP files too:
  - `CutSight-…-linux-x64.deb` for Debian, Ubuntu and Mint, with its entry in the menu; `.nc`, `.ngc`, `.tap`, `.cnc` and `.mpf` files open in it;
  - `CutSight-…-linux-x64.AppImage` for the other distributions: one file that needs no installation, and updates itself.

### Changed
- **A CutSight that you open by itself has nothing to do with Notepad++**: it keeps its text and its files, whether Notepad++ runs or not. Only the viewer opened from Notepad++, in its panel or in a window, shows the program there. Both can be open at once, and neither takes back a stock, a tool or a setting made in the other. If you close Notepad++ and go on writing in the window that came from it, that window is yours from then on.
- **The window of CutSight is made anew**, with the same buttons and pages as before. An update brings it as always; settings, machines and tools stay.
- The small package, `CutSight-…-win-x64.zip`, needs the .NET 10 Runtime; the larger Desktop Runtime, which you may have for the version before, is as good.
- The packages for Windows have no parts for other systems, and none that CutSight does not use.
- **The simulation runs without stops at a high speed.** Only what the tool has just cut is drawn anew, level ground takes few triangles, and a long move is not cut again from its start for every picture. Where even that is too much for one picture, as with 500× on a large surface, the program runs as fast as it can be shown in motion; the clock, the tool and the part stay together.
- **The stock of a program in 4 axes is there sooner**, and its simulation has no more short stops. Going back to a program that was open before shows its stock at once.
- The stock of a program with a leaning tool is cut up to three times as fast.
- **In Notepad++ the viewer starts almost half as wide as the window**, no longer in the narrow strip that Notepad++ gives a new panel. This is done once; after that the width is the one you pull it to.

### Fixed
- **A neck or shank that has no room beside a wall is told.** A T-slot cutter with a neck of 12 mm in a slot of 12 mm went through without a message. Now it is a warning that the shank touches the wall, and also when it passes nearer than 0.1 mm. This counts for shanks that are not as wide as the cutter; not where the tool leaves the walls itself, as every end mill does. The sample with the T-slot has wider slots now, since its own necks had no room.
- **The walls over a T-slot or a dovetail keep the colour of the tool that cut them.** They took the colour of the T-slot cutter, as if its neck had cut them.
- **A tool that runs into a clamp by a few hundredths of a millimetre is told as that.** Up to about 0.2 mm at the side, the cutter, the shank or the holder in a clamp or a jaw was only a warning that it touches it. How much was seen even depended on what else stood on the table: a clamp far away could turn the error of another one into a warning. Tools are now held against the shape of the fixture itself, no longer against a grid of cells. A tool that only goes along a jaw is still no error.
- **A leaning wire is held against a clamp at the height where the clamp is.** Before, only its two places on the faces of the part counted: a clamp between, above or below them could be cut without a message, and one beside the wire could be an error that is none. It also counts now how the wire swings round a corner, and its spark gap.
- The wire has a warning when it passes a clamp nearer than 1 mm, as tools do. When its lean is not known without TP and TN, the list of checks says so.
- **The edges between milled surfaces are smooth lines**: the rims of a groove or a pocket by a ball nose, a pocket in a slope, a groove round a bar, and every cut with a leaning tool. They had teeth as large as the cells of the simulation. This changes only the picture, not what is measured.
- **A cut while the table of a 4th axis turns leaves an even floor**, also with G107. The turn was cut in pieces of up to 5 degrees, and the side of a flat mill left a step at each: 0.17 mm with a D6 on a bar of 50 mm. Now they are half a degree at most.
- **The edges of a leaning wire cut are smooth**, on both faces of the stock, with the pieces in or out. They had teeth as large as the cells of the simulation, and grey spots.
- **At a corner between two moves the leaning wire no longer runs a small loop on the other face.** Where the wire goes round a corner on the program's face and the taper leads to its other side, the path of the other face ran past the corner and back, by some millimetres with a large angle. The part's contour, its measures and the DXF had the right corner.
- **Two leaning cuts of a wire close to each other stay open both** in the simulation. Where one lay above the other in the stock, one of them was filled again without a message.
- Contacts with the fixture are looked for to the end of the program, also after 200 lines with one. Messages names the first 200 and says how many more there are.
- **AI programs get their answer at once while the stock is hidden.** They waited for a minute and a half, and were then told that the program was still being read.
- **A new speed counts at once while a program plays.** On a computer that needs long for each picture, as one without a graphics card, the program could stay slow whatever the speed, until pause and play.
- Two CutSights that open the same STEP file at the same moment both show it. One of them could say that the file is used by another process.
- A program without tools no longer has a green tick at Tools, with "0, all their sizes are given". It says "none".
- Analyze no longer says of a Klartext program that subprograms with M99 (a cycle call there) or numbered comments after the end are never run.
- **Slopes are cut exactly as the tool goes**, no longer in small steps. The steps took up to half a cell too much, so that a rapid a tenth of a millimetre into a ramp could stay without a message.
- **The stock is the same however the program got there.** While it played, slopes and arcs were cut in other pieces than in the check of the whole program, which gave differences of a few hundredths of a millimetre, and here and there a cell more or less at the edge of an arc.
- A bull nose that leans took too little away in rare places: single thin spikes stayed on the part.
- A T-slot cutter or a dovetail that leans and goes down along its own axis takes out what is on its way, not only what is at the end of it.
- With a leaning tool, looking whether a rapid hits when each axis runs at its own speed could take material away that was still there.
- **No more long stops while a program with many short moves plays**, such as one where the tool leans round a dome. Where the stock cannot be cut as fast as the speed asks for, the program runs a little slower instead.
- While a program plays in a large window, a graphics card that needs long for each picture gets a short rest between them, so that the other programs stay quick. After an update the older viewer always ends.
- **Memory no longer grows with each program that is opened and played.** What was kept for the simulation of a program is let go when another one comes in front or its tab is closed, the memory for going back to earlier programs has a limit, and what is free is given back to Windows. A fine stock also takes about half as much on the graphics card. A program that is open takes much less too: the states of the stock along the program are kept in small pieces, each only once as long as nothing in it changes. Going back in a long program is quicker with it, and playing forward no longer copies the whole stock each time it comes past one of these states. On Linux, what the graphics driver has freed is given back too.
- While the finished stock is worked out after opening a program, one processor stays free for the other programs, and no more than four work on it at a time.
- An update from inside CutSight could fail with "Could not find file" when another CutSight had just started from the same folder. They now wait for each other.
- A Heidenhain, Philips or LinuxCNC program goes straight at rapid when a Haas is chosen in Machines too. It was drawn with the corners of a Haas, and could tell a rapid through the material that is none.
- A clear tool that stands before the stock is seen in full, no longer as if it were behind it.
- A line that a loop runs many times is marked in the view by its path, no longer by a cloud of points.
- **Setup keeps everything that was changed before Apply.** With "Write it in the program" off, a stock, a fixture or a work offset that the program has in its own `CUTSIGHT` comment went back to the old value, because the comment wins. Apply now changes the comment then, and the box says so. The same for a tool.

## [0.9.0] - 2026-12-26

An installer for Windows, with everything in it. Every code in the manuals of Fanuc, Haas, Heidenhain and Philips is known, and more crashes are told.
A second spindle on lathes, and custom tools from a STEP model.

### Added
- **An installer for Windows**, `CutSight-…-setup-win-x64.exe`, with everything in it, .NET too.
  - It finds Notepad++ and puts the plugin in it, and asks to close Notepad++ when it is open. Without Notepad++ it says so and can install only the viewer (3D, without the code); the plugin can be added later by starting it again. A portable Notepad++ can be shown to it.
  - A CutSight folder copied into `plugins` by hand becomes the installed one: older files go, settings, machines and tools stay.
  - CutSight is in the Start menu and under "Open with". If you want, a double click on `.nc` and `.tap` files opens them in CutSight, `.h` files too.
  - Settings → Updates works as before; Windows asks for permission, since the folder belongs to the administrator.
  - It is removed from the settings of Windows like any program, and asks whether your settings and tools stay.
  - The ZIPs are still there. The installer is not signed with a paid certificate, so Windows may warn about an unknown publisher.
- **Every code of the control is known.** The [control tables](docs/controls/README.md) now have all G and M codes from the manuals of Fanuc and Haas mills and lathes, Heidenhain and Philips. A code that the control does not have is an error and moves nothing, instead of getting the meaning it has on another control. A code that is not simulated says what it does, and an M code of the machine's builder gets a note.
- Codes that were passed over without a word or read wrong are now simulated:
  - Haas: M16 (tool change), M199 and on lathes M299 (end of the program), G28 without an axis (all axes go home), G29; on lathes also G110–G129, G390 / G391, M321 / M322.
  - Fanuc: M198, G27, G28.2, G29, G30.1, G30.2, G33 on mills, G45–G48, G84.2 / G84.3, G70 / G71 as units on mills, G50.3, G92.1. The words of G05.1 and G22 are no move any more.
  - Heidenhain: M136 / M137 (feed per revolution), M140 MB in ISO, and in Klartext together with a move, which was lost; the words of M103, M118, M120, M128 and M197 are no longer read as feed or as a move.
  - Philips: M66 and M67 change the tool where it stands; G196–G199 (drawings for the screen) cut nothing.
- **Haas G107 on a mill**: Y laid round a cylinder about A, with arcs, G41 / G42, cycles and engraving on it. The manual does not say which way the table turns; the drawing is taken as not mirrored on the part, with a warning. When Z0 seems to be on top of the bar, the message gives the `CUTSIGHT ROTARY` comment to write.
- **Haas G47, engraving**: text, serial numbers, the date (as zeros) and single characters, at their place, height, angle and depth. The letters are plain ones of the same height, because the manual does not show those of the control, so the width of the text is not exact.
- **Heidenhain programs that call others**: `%NAME`, `%:PGM:` with `%<>%` and G39 in ISO; SEL PGM, CALL SELECTED PGM and cycle 12 in Klartext. The files are read from the folder of the program. Label names in quotes work in ISO too. A `%NAME` in a block of its own was passed over without a word until now.
- **Heidenhain cycles**: face milling G232 and G233 (all strategies, side walls), single-lip deep-hole drilling G241, back boring G204 and the data G270 of the contour train. G203 and G205 now have their chip breaks, smaller pecks and deepened start; before, they were drawn as plain pecking.
- **Heidenhain Q395 = 1** (the depth is that of the full diameter): G200, G203 and G205 go deeper by the point of the drill. Before, the hole was drawn less deep without a word.
- Heidenhain M97, M98 and M120 LA in cutter compensation: small steps, open corners and places where the tool does not fit are drawn as on the control, no longer as an error.
- G52 and G92 with A shift the zero of a rotary table (Haas, Fanuc). G92.1 takes the shift off.
- Philips G74 with Z is drawn as the tool going up clear of the part; before, it stayed where it was.
- Heidenhain Q parameters that the control sets: Q108 (tool radius), Q109, Q110 and Q113 have their values; they were read as 0 without a word, so a path made with the tool radius was too close to the part. A Q that nothing gives a value gets a warning.
- **Philips G41 / G42 start and end as on the control**: at the point where the offsets of both moves meet, also when G40 stands in a block with a move; the first move may be an arc. Until now the tool started and ended at right angles to the contour, up to a tool radius beside the real place.
- New messages: a tool change with the tool still down (Fanuc), blocks with `/`, I, J, K or R in a straight move (a G02 or G03 may be missing), G96 on a mill.
- **A second spindle on lathes** (sub-spindle), for Haas and Fanuc programs. The part goes over cut off, as a whole, or as a bar that is pulled out of the main chuck, and its other end is worked on the same model. In the view the part stands still and the tools work from its other end; the readout has Z as the program has it on each side, and the list of operations says which ones are at the second spindle.
  - Haas: G14 / G15, G198 / G199, M110 / M111, M143–M145 and the axis B.
  - Fanuc has no codes of its own for it. The chuck codes of DN Solutions / Doosan (M168 / M169) and Mori Seiki (M210 / M211) are known, for Doosan also what turns the second spindle (M103–M105, M203–M206), and the second side begins with its own work offset, such as G55. For other machines `(CUTSIGHT SPINDLE 2)` says where it begins and `(CUTSIGHT SPINDLE 1)` where the program goes back.
  - The zero of the second side is assumed where the part is cut off, with a message. `(CUTSIGHT G55 Z-70)` says where it is, on the first side.
  - **The chuck of the second spindle**: **Setup** → **Chuck** → **Second spindle**, or `(CUTSIGHT CHUCK2 D165 Z-24 L30 J90)`. With the simulation stopped, it is the chuck that holds the finished part. The jaws of the second one close on the diameter that is turned by then. **Hold less of the part** finds where a tool is free of it.
  - **Both chucks are shown where they are.** The second one comes to the part, closes, and goes away with it on A or B, while the main one keeps the rest of the bar. Every tool is checked against both chucks, the part and the bar at that place: a tool that goes home through a second chuck that has not moved away is an error. When the second side begins, the view stays with the part. The home of the second spindle is taken to be 0 of its axis, with a message.
  - Told as mistakes: a part that is cut off before the second chuck holds it, or taken away uncut while the main chuck holds it; two chucks on one part with only one spindle turning; M143 while G14 is on.
  - Not simulated: a second turret, and the next part that the main spindle cuts meanwhile.
  - Two new samples: [Haas](samples/turn-two-spindles-haas.nc) and [Fanuc](samples/turn-two-spindles-fanuc.nc).
- **Custom tools from a STEP model**: in **Tools**, choose **Custom** and give the STEP or STL file of a T-slot cutter, a dovetail, a lollipop, a step drill or a form cutter. Its axis, tip, outline, flutes, shank and holder are found, however the model lies; grooves that run out on a neck or on the shank do not count as cutting there. What could not be told is said, and flute length, stick-out and the end with the tip can be corrected.
  - The tool cuts under material too, upright, in tilted planes, on a rotary table and driven on a lathe, and what it leaves can be measured. A shank thicker than its cutter does not cut: where it touches the material, a message tells it.
  - The shape is one line, in the program and under **Your tools**: `(CUTSIGHT T5 FORM D25 L8 D12 L20 D12/16 L2 D16 L50 FL8 SO60)`, a diameter and a length for each step from the tip up. The file is not needed any more.
  - A new sample, [a T-slot and a dovetail](samples/mill-t-slot-dovetail.nc), with `samples/t-slot-cutter.step` to try it.
- **More crashes are told**, each with its line and in the list of checks:
  - The spindle above a short holder, against a high wall or a high clamp. Its nose is taken as wide as is usual for the taper of the holder (Ø88.9 for a 40), so this is a warning.
  - A tool that goes more than 10 mm below the bottom of the stock, as with a depth that has a figure too much: what is under the part is not known.
  - On a lathe, a turret that turns to the next tool less than 10 mm from the bar.
  - On a lathe, a shank whose size is not given (no `SH`), as it is drawn, against the part, the chuck and the tailstock: a warning, where before only a note said that it was not checked.
  - A wire that runs through a clamp or a vise. That the two heads of the machine are not checked is said.
- The list of checks says what is left out: a chuck with a tool tilted towards X, a drill beside the axis of a lathe, a rapid that turns the table as well.

### Fixed
- Driven tools with C standing still, and the shank and the holder of lathe tools, were not checked for a rapid whose axes run each at its own speed, though the list said so.
- A drill thinner than the cells of a large stock (Ø0.6 in a plate of 1.6 m) could go through it at rapid without a message.
- After 200 contacts with the fixture the rest of the program was not checked any more: a cycle now counts once for its line.
- **A bar on a rotary table lies round the axis of the table.** `STOCK D50 X-60 X0` with `ROTARY Y0 Z-25` was put at Y0 Z0, so that the tool ran through it and many errors followed. When a middle is given that is not on the axis, one error at the top says so.
- An error about material that is hit now says when a cycle or code before it is not simulated: the material may still stand only here.
- When a program was changed between millimetres and inches, `SH` and the second diameter of a cone in a `HOLDER` of a CUTSIGHT comment kept their old numbers.

## [0.8.0] - 2026-12-25

Milling in 4 axes for Haas and Fanuc programs with a rotary table on A. STEP models for the finished part, the stock and the fixture.
Templates: a setup saved from the screen, put into other programs or named in them with one comment.

### Added
- **Milling in 4 axes**, for Haas and Fanuc programs with a rotary table on A. The part is indexed to an angle, or turns while the tool cuts; in the view it stands still and the tool goes round it. The readout has X, Y, Z and A as the machine shows them.
  - Read are A with G0 and G1, with G90 and G91, in the drilling cycles (holes round a shaft, also with L repeats), in G28 and G53, and with G93. G41 / G42 and G2 / G3 work on every side.
  - A block or a round bar is cut from all sides, also from below: flats, pockets, holes, grooves and cams round a shaft. A table that turns while the tool is still too low is a rapid through the material, with its line.
  - `(CUTSIGHT STOCK D50 X-120 X0)` is a bar lying along X. In **Setup** a round stock can stand along Z or lie along X, with its length and diameter pulled in the view. Without a stock one is estimated round the axis: a bar, or a block when it is only cut from its four sides.
  - `(CUTSIGHT ROTARY Y0 Z-25)` says where the axis of the table is. Without it Y0 Z0 is assumed, and A90 brings the front of the part up; a message says so. `REVERSED` is for a table that turns the other way.
  - **The chuck of the table** holds the bar: **Setup** → **Fixture** → **Chuck**, or `(CUTSIGHT CHUCK D160 X-110 L30 J110)`. It is drawn at the end of the bar, at the left or with `RIGHT` at the right, and turns with it. A cutter, shank or holder that runs into it is told at any angle of the table, and **Pull the bar out** finds where it is free. A chuck that was set once gives its sizes to the next program that is held in one.
  - **Measure** takes each side as it was programmed, with X, Y and Z at that angle. The travel of the machine is checked with the table turned.
  - Not simulated yet, with a message: G107 (a contour wrapped round a cylinder by the control), B and C.
  - Two new samples: [a shaft](samples/mill-4axis-bar-haas.nc) with flats, a screw groove, a cam and holes, and [a block](samples/mill-4axis-block-haas.nc) cut from four sides and on its edges.
- **STEP models** (`.step`, `.stp`) wherever an STL is taken: the part in **Compare**, the stock and the fixture in **Setup**, a file dropped on the view, and `compare` for AI programs. Every body of an assembly is placed where the assembly has it, inches become millimetres, and round surfaces are divided within a few thousandths of a millimetre. Most parts take a moment, large assemblies longer: a bar shows it and can stop it. A file that did not change is there at once the next time. What of the file could not be read is told beside the result.
  - The models are read by [solidcore](https://github.com/tangency-labs/solidcraft), the open-source 3D kernel of SolidCraft (Apache License 2.0), in a small program of its own, `cutsight-step.exe`, beside the viewer. Its licences are in `cutsight-step-licences.txt`. It makes the ZIPs about 17 MB larger.
  - `samples/guide-plate.step` is the finished part of `samples/guide-plate.nc`.
- **Templates** are the last part of **Setup**, no longer in the **Edit** menu, with three ways: import one into the program, edit one (its values, its name), save a new one. A new one is taken straight from the screen: machine, stock, fixture, zeros and tools, also when none of it is written in the program. You tick what goes in; an estimated stock and the tools of one job are left out at first.
- `(CUTSIGHT TEMPLATE Vise 150)` names a template in the program. What the program does not say itself is taken from it: with this one comment written by your CAM, its programs open with the machine and the fixture already there, and their own stock and tools win. A change of the template reaches all the programs that name it. **Import a template** puts in either all its values or only this line, which can also be copied.

### Changed
- **Compare** belongs to the program it was started for. In another tab of Notepad++ it is off, or shows what that program is compared with, and it is there again when you come back.
- **The tool in the comment of a program wins over the tool table** of the viewer. The table is the same for every program, so a T1 kept from another job made a pocket too large or gave errors of cutter compensation. From the table comes only what the comment leaves out, such as the holder, when both have the same size; a message tells when they differ. A program that does not describe its tools takes them from the table as before.
- With **Write it in the program** unticked, a tool set over one that the program describes is kept for this program alone.
- In **Tools**, Enter in a field no longer puts the tool into the program: only **Use in the program** does.
- The diameter of a **chuck** can be typed as it was measured, on a lathe and on a rotary table, beside the usual sizes. The thickness of its body too: `W55` in the comment, 60 mm without it.
- In **Setup**, the note that the program has its own stock or fixture shows only on the step that it is about.

### Fixed
- A stock, a vise, clamps or an STL of a fixture that were set without writing them in the program were put on every other program too. They are now kept for the program they were set for. Those kept until now are not taken over: set them again where they are needed.

## [0.7.0] - 2026-12-24

Turning: lathe programs for Fanuc and Haas, with driven tools, inserts and holders, chuck and tailstock. A new interface: a panel on the right
that follows what you choose, setup in three steps beside the 3D view, and a Help button. The folder that CAM writes beside a program is taken over.

### Added
- **Help**, a button on the bar (or F1): the `CUTSIGHT` comments that a program can carry, for milling, turning or wire, each with one line and one example on the first page. A click opens its chapter, with everything it takes. An example is copied or put into the program with one click, as the control writes comments and in the units of the program. There is a chapter for the mouse and the keys too. In English and Romanian, and without the internet.
- Lathe programs, for Fanuc (G code systems A and B) and Haas. X is read and shown as a diameter, the view is that of the operator with Z to the right, and the time follows G96, G50 S and the feed per turn.
  - The cycles G70–G76 (roughing with pockets, facing, pattern, grooves, deep holes, threads), G90, G92, G94 and the drilling cycles, chamfers and rounds (`,C ,R`, I, K), lines given by their angle (`,A`), macros and subprograms.
  - Threads with G32, G34 (a lead that changes), G92 and G76, also with several starts given by an angle (Q) or by the start point: every start has its own groove in the part.
  - G41 / G42 with the nose radius: the path of the tip is drawn beside the programmed one. The radius and the direction of the tip come from G10, from the code of the insert in the comment of the tool (`CNMG120408`), or from `(CUTSIGHT T1 CNMG120408)`. What is not said is worked out or assumed, and a message says so.
  - The part is cut from a round bar by the shape of each insert, drill, grooving and threading tool, with a colour for each operation, also during the simulation. **Section** cuts a quarter of it away, so that bores and the path are seen. The bar comes from Stock setup or from `(CUTSIGHT STOCK D50 Z-80 Z1)`, with `B20` for a hole, and is estimated without them. A click on the part gives its diameter there and goes to the line that cut it.
  - Messages when a rapid goes through the material, when the path goes down steeper than the back edge of the insert allows, when the holder of a drill touches the part and when the spindle stands still in the cut. A rapid is also checked for the way it takes when X and Z run each at its own speed, as on most lathes.
  - **Chuck and tailstock**, from a few sizes: **Setup** → **Chuck**, or `(CUTSIGHT CHUCK D160 Z-70 L30 J110)` and `(CUTSIGHT TAILSTOCK D60 Z0 L35)`. They are drawn round the part, and a tool that runs into them is told and shown in red. In a Haas program the tailstock follows M21 / M22.
  - The size of a shank or a boring bar and how far it stands out (`SH16 SO50` in the comment of the tool) are checked against the part, the chuck and the tailstock: a bar too thick for the hole, a bar or a grooving blade too short.
  - The tool is drawn with its insert, the head of its holder and its shank. The holder can be given by its code too (`CNMG120408 PCLNR2525M12`, `A16R-SCLCR09` for a boring bar): it sets the angle of the insert, and with it how steeply the contour can go down behind the nose. An insert that does not go into its holder, or that is set for facing and turns along the axis, is told.
  - **Measure** gives diameters: a cylinder has its Ø drawn across the part, a cone its angles. On the stock a cylinder, a face, a cone or a corner of the part is picked, and the distance between two of them.
  - **Compare** works for turned parts too, with a model (STL, turned about Z) or with another program. It measures square to the surface, outside and inside, so grooves, undercuts and bores count, and gives the largest difference with its diameter and Z. The threads, which a model has as a plain cylinder, and the bar behind the part are left out. With another program the list of what changed speaks of inserts, diameters, G96 and offset numbers.
  - The setup sheet has the part in half section with the chuck and the tailstock, the inserts, the speeds with G96 and their limit, and the finished diameters with room for what you measure.
  - The control is found by itself, or chosen in the menu of the control. A second spindle is left out with a message.
- **Driven tools on a lathe**, with C and Y. The part stands still in the view and the tool goes round it; the readout has X, Y, Z and C as the machine shows them.
  - Fanuc G12.1 / G13.1 and G07.1, Haas G112 and G107, G17 and G19 with Y, C and H at rapid and at feed, G41 / G42 on the face, and the drilling and tapping cycles on the face and on the side (G83 to G89, Haas G95, G186, G195, G196, G241 to G249), with K repeats round a circle.
  - Holes, flats, slots, keyways and shapes on the face are cut into the part, also during the simulation. Rapids through the material, holders that touch it, the chuck, the tailstock and the travel of Y are checked.
  - `(CUTSIGHT T7 D8 RADIAL)` is a tool across the spindle, `AXIAL` one along it; in **Tools** they are chosen from a list. Without it the plane, the cycle or the first cut tells. Mills can be put into a lathe program now.
  - **Measure** on the part gives the Ø, circle and angle of a hole, the width of a slot and the size across flats, exact as the program has them.
  - **Compare** takes what they cut too, with a model or with another program: holes, slots and flats with their depth, size and place. The largest difference has its angle C. C0 of the program is the X axis of the model.
  - On a Fanuc, X may be a radius or a diameter between G12.1 and G13.1, as the machine is set. It is found from the arcs, or written as `(CUTSIGHT POLAR DIAMETER)`; when neither tells, a warning says what is taken.
  - A new sample: [samples/turn-driven-tools-fanuc.nc](samples/turn-driven-tools-fanuc.nc).
- **Tools** (button in the bar, or the pencil of an operation): the tools for milling, turning and wire EDM in one place. The tools of the program, those you saved by name and common ones to start from are in a list; beside it the tool is drawn to scale while you change it.
  - For turning: shape, relief angle, edge length and nose radius of the insert, style and hand of the holder, shank or bar, direction of the tip. Only the holders in which the insert can cut are offered, and the card says what it reaches: a square shoulder or not, and how far down behind it. Outside, boring bar, groove, thread and drill.
  - For milling: flat, ball, corner radius, drill, spot and chamfer, with flute length, stick-out and holder. For wire EDM: the wire and its gap on each side.
  - The code or the comment can be typed or pasted in one line too, and the fields and the drawing follow.
  - **Use in the program** writes it as a CUTSIGHT comment. A tool goes only into a program of its kind: no wire on a lathe, no insert on a mill. Your tool table is kept as it was.
  - A box above the list searches the tools, and a click on a title closes or opens its group. The fields are under **Insert** (or **Tool**) and **Tool holder**, and the buttons stay at the bottom of the window.
- **Tool holders for milling** by their standards: a taper (BT, SK, CAT, HSK), what holds the tool (ER collet, Weldon, hydraulic, shrink fit, face mill arbor), its size and the length from the spindle, picked in **Tools** or written as `HOLDER BT40-ER32-70`. The holder is drawn whole beside the tool, checked against the stock and the clamps, and the card gives the length from the spindle to the tip.
  - A holder of your own may have cones: `HOLDER D32 L50 D50/63 L30`.
  - `SH8` gives a shank that is not as thick as the tool cuts. A thicker one is checked against the edges of a slot or pocket, and one that does not go into its holder gets a warning.
- **The folder of the CAM program**: a folder `NAME.sim` beside `NAME.nc` is taken over when the program is opened, with the part, the stock, the fixtures, the tools with their holders and the program zero, so that nothing has to be set by hand. [CamCraft](https://github.com/NeoTech/Camcraft) writes such a folder. `CUTSIGHT` comments win over it, and it wins over the settings of the viewer. A warning tells when the program and the folder no longer belong together. In **Setup** its stock and fixtures are the choice **From CAM**; **Without** leaves its fixtures out, with `(CUTSIGHT FIXTURE NONE)`. See [docs/cam-folder.md](docs/cam-folder.md).
- **Machines** has lathes too, with one in use for turning: travel of the X and Z slides, largest diameter, spindle, rapids and control, and 19 templates of Haas, DN Solutions, DMG MORI and Mazak with the values that they publish. A lathe program that needs more gets a warning with its line. With G96 the spindle is taken no faster than the machine turns, also for the time.
- Tools, Machines and Machine setup are pages of one window of their own, which stays open beside the program. You go from one to the other at its top, put in one tool after another, and it follows the program when that is changed. It opens where you left it.
- A click on a surface of the cut stock goes to the line of the program that cut it, also in Notepad++, and names its tool: a floor, a wall, a hole, the wall that a wire leaves. A paused simulation goes back to the moment when the tool was there. On the blank it says that no move cut it. A click on a line of the path still goes to that line; lines behind a solid stock no longer take the click.
- For AI programs: `settings_help` explains the `CUTSIGHT` comments, with their letters, units and examples, so that they are not guessed.
- AI programs can change lines of the program in Notepad++, if you allow it: **Settings → AI programs → Let them also change the program in Notepad++**, off at first. One Undo takes a change back, the file is not saved, and nothing changes when the lines are not what the AI read.
- **Properties**, first in the panel on the right, follows what you choose. A click on an operation, or on a move or a surface in the view, shows its tool, speed, feed and depth, with what is only assumed in amber. A size that a check needs, such as how far the tool stands out, is written right there. With no operation it shows what the program runs on: machine, stock, clamping, tools.
- **Stock, fixture and zero points** are three steps of one page in the panel on the right (**Setup** on the bar). It stays open while you work, and nothing changes in the program before **Apply**.
  - A drawing of the stock has its sizes in place: click the point where you took the zero, write a number, or pull the arrows in the 3D view. A bar or a tube for a lathe.
  - A vise by how much it holds, clamps that are put on an edge with one click and pulled along it, a chuck by how far the bar stands out, a tailstock.
  - Everything is **checked at once**, while you pull: which tool runs into what, with its line, what stays on the top or under the part, holes beside the stock. Where there is a sure way out, a button takes it: **Move it to where it is free**, **Lower the jaws**, **Pull the bar out**.
  - When the stock gets another size, what holds it goes along: the jaws, the clamps, and the fixtures that a CAM program wrote. Each piece goes with the side it stands at. A stock that stands in its fixture is told, with how deep.
  - G54 to G59 stand in the view at their places, each with its stock.
- **Section** has a page: X, Y or Z, the place as a number, an arrow in the view, and a click that goes through the middle, the next hole or the deepest cut. A click on the part puts the section there.
- **Edit → Shift, Mirror, Rotate, Scale** show the new path in blue over the old one before anything is changed. A shift can be pulled with arrows in the view, a rotation with a slider. The editing tools are in the panel on the right, each line above what it becomes.
- **Compare** lists the places that are out of tolerance, the worst first, with how far they are off. **Next place** goes from one to the other: it is marked in the view, and the line that cut it is chosen.
- **Templates** say what is in each, and you choose what of it goes into the program and see what it replaces. A fixture takes the place of the whole fixture that was there.
- **The next step**, under that panel: the first error with its line, or the first thing that is not known yet, with the button that goes there. **Later** puts a step aside, and <kbd>F8</kbd> goes to the next error. Hidden, the panel leaves a small button with the number of errors.
- A warning for a feed move after a tool change with no Z before it: it is drawn up at the height of the change, but on the machine the tool may stand lower.
- A warning when the jaws of the vise stand beside the stock, or hold less than half of what they could: a wrong `C`.

### Changed
- Errors are red and warnings amber, on the button of the bar, on the **Messages** tab, in the list, and on the operation whose lines they are on. Errors come first in the list.
- **Display** is a page in the panel instead of a menu: everything, only the part or only the path with one click, and each thing by itself: stock and its opacity, fixture, holder, cuts, rapids, axes, grid.
- **Fit** puts the part between the panels, not under them.
- The tolerance of **Compare** in an inch program is 0.002 in at first; it was 0.05 in.
- **Measure** on the stock while the simulation stands somewhere in the program gives the sizes of that moment, such as the diameter that roughing leaves. A dimension kept from it has the time beside its name, and what was picked goes away when the simulation moves on.
- **Machines**: a box searches the list, the templates are grouped by maker, the values are under headings and the buttons stay at the bottom. **New machine…** starts an empty one, and **Save to your machines** keeps a template among your own.
- **Machine setup** shows only what a program of that kind takes: the wire for wire EDM, X as a diameter and Z for a lathe, whose offsets are written in the program.
- The bar is in the order of the work: the program, then what it runs on (control, machines, tools, stock), the view, measuring, the panels, the settings. **Machines** and **Tools** have buttons there, and the menu of the control has only the controls.

### Fixed
- The simulation with driven tools on a lathe was slow, and the mouse with it: the whole surface of the part was made again for each picture. Now only the pieces that the tool changes are, which takes a few hundredths of the time.
- While a program plays, a stock that takes long to cut (a large cutter on a small part, a fine grid) no longer holds up the mouse and the buttons: the stock may follow the tool a moment later. For mills the picture of the stock is also made faster.
- The 3D view could stay black after Notepad++ had been minimised for long, until another program was shown. It is drawn again when the window is back.
- In narrow fields, such as the tolerance of **Compare**, the button that clears the text covered the number while it was written.
- **Compare** with a part: beside a round corner a few cells could be shown as cut too deep by the whole height of the wall, because the model has short straight lines there. At a wall the tolerance now counts to the side too.
- Mirror and rotation together (G51.1 or G101 with G68) drew the figure turned to the wrong side: with one axis mirrored the rotation goes the other way (Fanuc B-64604EN §15.1). With scaling on (G51), the centre of G68 is scaled too.
- Heidenhain: datum shift, mirror, rotation and scaling (cycles 7, 8, 10, 11; G54, G28, G73, G72) work on each other in the order they are programmed, as the manual says. A shift after a rotation goes along the turned axes, and a rotation after a mirror is mirrored too; before, the order was always the same.
- A new work offset or G92 while the axes are turned, mirrored or scaled: an axis left out in the next block stays where the machine stands.
- Philips 432, G87 with a large corner radius: the inner rounds had square corners and went over the round corner of the pocket. They now have its radius too. A groove (G88) wider than three tool diameters gets a warning, because the control leaves a ridge in it.
- Haas G150: a corner as round as the tool, with K left for the finishing pass, was reported as too small for the tool.
- Heidenhain cycles 21 to 24: where a contour begins or bends by a hair in a side, a full circle could be drawn into the wall. With Q2 over 1 a note says that material may be left in acute corners, as the manual warns.
- Heidenhain cycle 19 and `PLANE AXIAL` with a mirror on get a warning: the control does not mirror the plane, CutSight does.
- LinuxCNC, compared with its own interpreter: drilling cycles without G98 or G99 go back to R after each hole, as LinuxCNC does, not to the height they began at, with a note to write the one you want; G98 after G99 goes up on the way to the next hole; with G91 and G99 the holes of a series no longer climb from line to line; holes repeated round a circle (`G91 G81 ^60 L6`) are on the circle; `EXISTS[#1]` is read.
- LinuxCNC, G41 / G42: the lead-in, the first corner, a turn straight back and an outside corner before a G0 are where LinuxCNC's own interpreter has them, up to a cutter radius away from what was shown before; the lead-in may be an arc; a D below zero (`G41.1 D-6`) is the other side; a lead-in that is not longer than the radius is an error, as on the machine.
- `G10 L13` (wear) counts also when the radius itself comes from a tool comment or the setup; before, it was left out without a word.
- Heidenhain Klartext: `FN 10: IF +Q1 NE +5 GOTO LBL 1` jumps; it was left out with a warning. `FN` lines are read without blanks too, as the manuals have them (`FN11: IF+Q1 GT+10 …`).
- Heidenhain ISO and Philips 432: blocks written without blanks (`N10G01X+Q2Y+Q3F200*`, `N50G98L1*`, `G28XY`) are read whole; with a Q parameter or a label in them they gave errors.
- A G54 that a program sets only after its first moves gets a note: those moves are drawn as with the same offset, because the one from before is not known.
- For AI programs: after another program had written a file that was open in Notepad++, `open_program` answered for the file, and the tools after it for the text in Notepad++. It now answers for the text that stays, and `status` says when the file on the disk is another one.
- Heidenhain FK contours whose sizes are not enough, or allow more than one contour, are told more surely. Now and then a contour far from the part, or one with an arc of almost no size, was drawn without a word.
- Heidenhain ISO in G18 and G19: G73 (cycle 10) turns in the working plane, not always in X and Y. Polar moves and arcs about a pole in Z/X or Y/Z (`I+0 K+0`) are right with G91 in the same block; before, an arc gave an error and a line went to a wrong point.
- Wire EDM with leaning walls in several passes: once the waste was taken out, strips of it could stay beside the wall of the first pass, or a thin fin over the lead-in. Now the wall of the last pass is all that is left.
- Wire EDM: between two leaning passes the wire comes back upright to the start hole. Before, its other end could be drawn far away from it where the two leads run nearly the same way.

## [0.6.0] - 2026-12-23

### Added
- The Program page says what was checked and what was not: the reading of the program, tool sizes, rapid moves, shank and holder against the stock, fixture, spindle, operations that cut nothing, travel and speeds of the machine; for wire EDM the passes with their offsets and start holes, the lean of the wire, rapid moves and travel. Each one is in order, with problems, or not checked, with the data that was used or is missing (no fixture, no machine, a stick-out that is only assumed). A click goes to the first line, the next click to the next one. The list is in the setup sheet too, and AI programs get it with the status.
- Warnings for the tool length on mills, once the stock is cut: a tool that comes down to the part without G43 H in a program that uses it elsewhere, and one that works with the H of another tool, as when the G43 after a tool change was forgotten. On a Haas any H other than the number of the tool gets it (alarm 332 with Setting 15 on). The status line shows the H in force. The value in the register of the machine is not known and stays yours to check.
- A vise and clamps without an STL (**Vise and clamps…** in the stock card): the vise from the top, width and thickness of its jaws, which take their place at the stock, each clamp from two corners. They are drawn, and the tool, its shank and its holder are checked against them along every move, also between the holes of a cycle with G99. A program can carry them: `(CUTSIGHT VISE Y Z-12 W150 T40)`, `(CUTSIGHT CLAMP X-20 Y10 Z-20 X15 Y40 Z12)`.
- **Apply** in the cards writes the settings into the program itself, as CUTSIGHT comments under its number: stock, vise and clamps, tools, work offsets, wire, machine. A comment that is there changes in its place, and one Undo in Notepad++ takes it back. Afterwards you only change a number in the text and everything follows. Without Notepad++ the open file is changed. Untick **Write it in the program** in a card to keep its values in the viewer, as before. This takes the place of **Copy comment**.
- **Edit → Write them all** puts everything the program is shown with into its comments, and **Edit → Templates…** saves the comments of a program under a name and puts them into others, with mm and inches converted.
- The average speed of the wire can be given in the program too: `(CUTSIGHT WIRE D0.25 G0.02 F2)`.
- Rapids that are not straight lines. On many machines each axis of a G0 runs at its own speed, so the tool goes at 45° first and then along the longer axis, and can meet a clamp or a wall that the straight line passes by. **Machines** has a new choice for it, and a rapid of its own for Z; the path, the simulation, the time and the checks then follow the real way. The Haas templates have it set, as their manual says; Heidenhain, Philips and LinuxCNC go straight. Where neither the control nor the machine tells, the rapids are drawn straight and checked both ways, and what only the other way would hit is a warning that says so.
- What changed between two versions of a program, in the card of **Compare**: for each tool the lowest Z, feeds, speeds, H and D, work offset, tool size, time and the distance to the fixture, before → now. What is deeper, faster or nearer than before stands out, and a click goes to its line. Where the figures are the same the moves are compared too, so another path is never called the same. Besides another program or one shown before, **Compare** offers this program as it is saved and as it was first shown, for what was changed in the editor or by a new output from CAM. AI programs get the list with `compare`.
- Where the tool hits is seen in the 3D view and in the simulation, not only in the messages. The stretch of the path that goes through a clamp, a jaw or the stock is red, also inside it; the clamp or jaw that is hit is red and half clear; the cutter, shank or holder turns red while it is in there; and the time bar has a red mark at each place. Amber is for what only may hit: a flute length or stick-out that is assumed, or a rapid that may not be a straight line, drawn dashed on its other way.
- A click on a code in the status line (G90, F, G54, the tool, H, S, a cycle …) goes to the line of the program that set it, also in Notepad++. The tip names the line and shows its text. The simulation stops where it is and the readout stays, so one after the other can be looked up.
- How close the tools pass to the vise and the clamps: the list of checks names the closest pass with its tool, distance and line, also when nothing touches. Nearer than 1 mm is a warning on its line, and so is a tool that slides on a clamp.

### Fixed
- After Stop, or with another program opened during a simulation, the time bar goes back to its start as the clock does. Before, its handle stayed at the end with the time at 00:00.
- The panel on the right no longer runs under the view cube in a small window; it scrolls instead.

## [0.5.0] - 2026-12-23

### Added
- The time bar shows the operations: each in the colour of its tool and as long as it takes, bright where the simulation has been, dim where it has not. With the mouse over it, the tool, its time and the line of the program there.
- Warnings, once the stock is cut: a tool in the material with the spindle stopped (no M03 / M04 after a tool change or M05), turning counter-clockwise (M04) or without S; and an operation that cuts nothing because all of it is at the top of the stock or above it. Tapping cycles turn the spindle themselves and are left out.
- AI programs (MCP) can measure instead of guessing from a picture: the lines and arcs of the program and the distance between two of them, the holes with their tools and depths, the stock at a point (depth, width of a pocket or a wall, diameter of a round hole or boss), and the comparison with a part or another program in figures. They can also open a section and show the path of one operation only.
- More editing tools (Edit menu): mirror the program in X or Y, rotate it by an angle and scale it in X and Y, all about its zero, with arcs, G41 / G42 and the stock changed along; tidy the spaces between the words, or take them out; write X Y Z as distances (G91) instead of places (G90) and back; and turn a program from mm to inches and back, with its feeds and the tool sizes in its comments. As with the others, the lines are shown first and the changed program is read again and compared move by move: what CutSight cannot change surely (variables, a zero turned by the program, a place not known yet) is refused with its line.
- Wire EDM: the Wire page and the setup sheet show how far the wire leans at most and how much U and V travel for it. With the heights of the guides, the travel of U / V and the largest angle of your machine (Machines, or a comment `(CUTSIGHT GUIDES U120 L27 T35 A30)`), a taper that needs more gets a warning on its line, and the simulation draws the wire from guide to guide.
- Your machines saved by name (**Machines** in the menu of the control), one in use for milling and one for wire EDM: travels of X, Y and Z, highest spindle speed and feed, rapid, control; for wire the guides, U / V and the largest angle. A program that needs more than the machine has gets a warning with its line, the Program page shows how much of each travel it takes, and the setup sheet names the machine. With the limits of the axes and G54 they are checked at their place; otherwise by size, and it says so. The control of the machine reads programs that do not show their own.
- 32 templates of machines to start from (Haas, DN Solutions, DMG MORI, Fanuc Robodrill and Robocut, Sodick, GF / AgieCharmilles, Mitsubishi), only with values their makers publish: see docs/machines.md. Check them against your machine.
- A program can name its machine: `(CUTSIGHT MACHINE Haas VF-2)`.
- The simulation speed is kept apart for milling and for wire EDM. A wire program starts at a speed that fits it, worked out from its contours and its time, until you move the slider; a double-click goes back to that. For wire the slider goes up to 10000×.

### Fixed
- Going from a program to one with fewer operations, or from a simulation to a wire program, could end in an "Index was out of range" error, with the new program only half shown.
- Wire EDM with taper: in a corner that is sharp on one face and round on the other, the wire jumped to the other side of the round in the simulation. Now it stands in the sharp corner and swings round the arc, cutting as it goes. The estimated time has these corners too, each as long as half its arc; an average speed for the whole contour already has them in it.
- Shift of the origin: a 0 written without a point (`X0`) gets one when it becomes another number (`X5.`). Without it, some controls read `X5` as 0.005 mm.
- The time slider is no longer cut off at its end when the window is narrow and the texts are large.
- AI programs get a picture of the window also while Notepad++ is minimised.

## [0.4.0] - 2026-12-23

### Added
- CutSight speaks Romanian too: the menus, panels and tips, the messages about the program, the setup sheet, and in Notepad++ the plugin's menu and what each G and M code does. The language is that of Windows, or the one chosen in the settings, and changes at once.
- A **Settings** button on the bar, for what holds for the whole viewer: the language, the size of the texts and buttons (90 to 150 %) and which way the mouse wheel zooms.
- Updates from inside CutSight (Settings → **Updates**): a dot on the gear says that there is a newer version, and one click downloads it, checks it and starts it in place of the old one, with the plugin of Notepad++ too. Finished versions only, or also the test builds. The look at the start, once a day, can be turned off; nothing about you or your programs is sent.
- Claude and other AI programs on the same computer can use CutSight (MCP), once allowed in Settings → **AI programs**: open a program, read its lines, messages and operations, move the simulation, turn the part and take a picture of the window. They cannot change a program, and nothing listens on the network; what they read goes to their AI service. See docs/ai-tools.md.
- Heidenhain Klartext contours by formula for the SL cycles 21–24: SEL CONTOUR with DECLARE CONTOUR and a formula of `|`, `&`, `\`, `^` and brackets, and CONTOUR DEF with pockets and islands, from the files next to the program or from labels. Subcontours with a DEPTH of their own are machined in layers.
- Heidenhain cycle 275 (G275): a trochoidal slot along any contour, open or closed, with its allowances, finishing of the floor and walls, climb or up-cut milling.
- Heidenhain Klartext CALL PGM: programs in files next to the program run with its Q parameters; their moves are shown on the line of the call.
- Heidenhain Klartext APPR PLT, PLN, PCT, PLCT and DEP PLCT (polar coordinates), and Q parameters for LEN, R and CCA.
- Heidenhain FK contours take Q parameters. They are worked out when the program comes to them, so a contour in a subprogram or a repeated section has the values and the start point of each call.
- Heidenhain programs that only other programs read, opened on their own: a contour description is drawn without asking for a feed, a contour formula shows the outline it gives, and Q parameters that come from the calling program are named. Until now they showed errors.
- Notepad++ colours the parentheses of Heidenhain formulas (`Q1 = (Q2 + 3)`, `QC10 = (QC1 | QC2)`) as part of the formula, not as a comment.
- Wire EDM with taper: the upper and the lower profile can be shown together or one at a time (Display menu, or the Wire page), each with its height and cut length per contour, and both can be measured. Two parallel lines or two concentric arcs, one on each profile, also give the angle of the wall.
- Sodick: with taper, a corner rounded with R on G01 has the same radius on both faces, as on the control; arcs (G02 / G03) still open into a cone.
- Sodick 4-axis cutting: independent U / V (G74 / G75) and a shape of its own for each face (G141 / G142 / G140, `G01 X… Y… : G03 X… Y… I… J…`), for example a square below and a circle above. The wire offset H and corners with R work on both faces; both profiles are shown, listed and measured, the wire leans between them in the simulation, and the stock gets the ruled wall that is left when the piece is taken out.
- Charmilles 4-axis cutting: twist mode (G32: the shape above is the one below turned by C, scaled by K and shifted by X / Y) and U / V with G27, given on the secondary plane (R above W) and drawn on the faces of the part. Shown, listed, measured and cut in the stock like the Sodick 4-axis programs.
- Fanuc wire EDM programs (ROBOCUT and older), found from G92 with I / J or T with G51 / G52, or chosen with the Control button: passes by D register (values from G10 P R, otherwise half the wire plus the gap), the part's planes from G92, taper with T, two different shapes with U / V (K / L for arcs), threading M60 / M50, subprograms by O number. No Fanuc wire manual was at hand: what is not confirmed is listed in docs/controls/fanuc-wire.md.
- .hc files (Heidenhain contour programs) in the viewer's Open dialog.
- Heidenhain Klartext point patterns: PATTERN DEF (POS, ROW, PAT, FRAME, CIRC, PITCHCIRC) and point tables (SEL PATTERN with a .PNT file next to the program), machined with CYCL CALL PAT by drilling, milling and SL cycles.
- Settings in the program, in comments that start with CUTSIGHT: the stock (`(CUTSIGHT STOCK X0 Y0 Z-20 X100 Y80 Z0)`, or a round bar `STOCK D60 L40`), tools (`T1 D10 FL30 SO45`), work offsets (`G55 X100`), the wire (`WIRE D0.25 G0.02 H40`) and the control (`CONTROL haas`). They hold for that program and win over the viewer's settings. Stock setup → **Copy comment** writes the one for the stock. See docs/settings-in-comments.md.
- Tilted working planes (3+2): Heidenhain PLANE (SPATIAL, EULER, VECTOR, POINTS, RELATIV, AXIAL, RESET) and cycle 19 / G80, and Fanuc G68.2 with G69. The path is drawn where it is on the part, with arcs, compensation and cycles in the tilted plane, and the tool stands tilted. The stock is cut from the tilted side too: chamfered edges, pockets and holes from the side, undercuts; collisions, sections and measuring follow. How the machine's axes turn into the plane is not simulated, and the tool is lifted to the height it had before the turn.
- Compare with another program: the finished part of the program shown against the one another program leaves, from a file or from the programs shown before (tabs of Notepad++). Green is the same, red is cut deeper here, blue is left higher here, with the place of the largest difference. Both are cut from the same stock with the same zero; pieces taken out are out of both. Comparing with a part (STL) shows the place of the largest gouge and of the most material left too.
- Wire pass manager (Wire page → Passes): each contour with its roughing and finishing passes, found from the path itself, whatever the order in the program (back and forth on one contour, or all the contours roughed first), and with the tabs cut on their own. For each pass: H / D register and offset, condition, direction, time, how much it takes and how much it leaves. Passes can be hidden one by one or shown as roughing or finishing only, and one click shows the stock after a pass. Analyze reports a pass with the wire on the wrong side of the contour or an offset that does not reach the wall, a contour with fewer passes than another, and a finishing pass run with the roughing condition.
- Wire EDM, time where the program gives no F: the feed in Machine setup is the average of a contour with all its passes, its length counted once, as in the machines' technology data (it can still be meant for each pass). An average for a number of passes (`P3 F2`) or the speed of a cutting condition (`C001 F2.5`; `S1` on Fanuc) can be set too, there or in a `(CUTSIGHT RATE P3 F2)` comment. The list of passes shows the time and average speed of each contour.
- Wire EDM: a start hole on the side of the part (the way in would cut through it) is a warning, as is a pass on the wrong side; Analyze also names one on the contour or less than 1 mm from it.
- Wire EDM, status bar: the cutting condition, U / V along the taper and the heights TP / TN.
- Measuring: dimensions can be kept in the view, as many as needed, on the program or on the stock (the distance or its part along X, Y or Z, a radius or a diameter, an angle). Each can have the size from the drawing, `30`, `30 ±0.02`, `30 +0.02 -0.01` or `30 H7`, and shows its deviation, green within the tolerance and red outside. Those of the program are measured again when it is edited. Copy takes the whole list.
- Operations list: a double click leaves only the path of that operation, another one brings the rest back.
- Tool holders of your own: a diameter and a length for each step from the tool up (`D32 L50 D50 L30`), in the tool's card or in a comment, `(CUTSIGHT T1 D10 FL30 SO45 HOLDER D32 L50 D50 L30)`. Drawn, and checked against the stock and the fixture.
- Notepad++: a bar in the margin marks the lines of the operation the tool is in, or the caret, in the operation's colour; the mouse over it shows its tool and time. The operations list follows the caret too. The mouse over a CUTSIGHT comment shows what it takes.
- Setup sheet (File → **Setup sheet**): a PDF for the machine with the finished part from the side it is looked at and from above, the stock with its sizes and the program zero, the tools with their lengths and holders, the operations with lines, speeds, depths and times, the dimensions kept, open problems and room for notes. A wire program has its start holes, and the passes of each contour with register, offset, condition and time.
- Editing tools (Edit menu): number the lines (from, by, every line or only those with a number) or remove the numbers, with GOTO, M97, M99 P and the like following; arcs with R to I J K and back; shift the origin by a distance in X, Y and Z. Each shows the lines it would change, as they are and as they would be, and says why some stay. The changed program is read again and its path compared move by move with the one before. Applied in Notepad++ it is one Undo; without Notepad++ the result is saved to a file, in its own encoding.

- Quality of the stock (Stock setup → **Quality**): Draft, Normal, Fine, Very fine, or Automatic, which takes the size of the cells from the thinnest tool that cuts or from the wire. Each level shows its cell size on the stock at hand.

### Changed
- The stock is drawn with smooth walls: round pockets, bosses, slanted slots and round bars no longer show the steps of the grid, corners stay sharp, and a wall has the colour of the operation that made it from top to bottom. The outside of the stock is drawn in its exact size. Holes cut through are open, and the kerf of a leaning wire is shown inside the part. Sections and the picture of the setup sheet follow.
- Wire with taper: the walls left when a piece is taken out have the colour of their cut.
- The bar over the view is shorter: Open and Export DXF are in the File menu; the path shown, the line colours, the holder and the see-through tool are in the Display menu; Machine setup (work offsets, compensation, wire) is at the end of the control's menu. Iso, Top, Front and Right are no longer in the bar: use the cube or the keys 1–4.
- The menus of the bar have icons, groups with titles, a few words on what each item does and a clear mark on what is on. The Stock, Machine setup, Export DXF and tool cards follow the same style.

### Fixed
- Notepad++: the caret no longer jumps while you type in a document that has messages. The viewer chose the first message of the list by itself and sent the caret to its line; in a file that is not a program, such as JSON, that was mostly the first line.
- Notepad++: a file that is not a program (JSON, a list, notes) no longer replaces the program in the viewer; the simulation stays as it is while you work in it, and playing no longer brings the program's tab back in front. A new document, or one with an extension CutSight does not know, is taken as soon as it has a line of G-code, and only then coloured as such. "Send current document" still sends any document.
- Wire EDM: a wall has the colour of the last pass that went along it. Without a wire diameter in the program or in Machine setup, all the passes end on the same wall, and it kept the colour of the roughing pass.
- Wire with taper: with the pieces out on both sides of a cut, the thin rest between them goes too.
- A blank in the program that is far larger than what the program cuts (the same size in every program) no longer makes the part a dot in a huge block: the stock goes around the cuts, with a note, and Stock setup can show the whole blank for that file.
- Charmilles wire: the operations and the colour legend name the offset as D1, as in the program, not H000.
- Take out: the pieces stay out until "Put back" is pressed on its card, so the part that is left can be measured; turning Measure on, Esc or a right click put them back. After a piece is taken out, clicks select path lines again instead of taking out the rest; "Take out another" goes on. Taken out during playback, a piece also stays out when the playback stops.
- Wire EDM with a taper angle: the cut in the stock follows the wire on both faces, also on the approach where the taper sets in and round sharp corners. The cut on the other face used to run ahead of the wire, or beside it, and past the corners.
- Measuring the stock counts the pieces taken out as gone (an opening is measured from wall to wall, not just its kerf), and the wall of a tapered wire cut is measured where it is at that height.

## [0.3.0] - 2026-12-22

### Added
- LinuxCNC programs (.ngc), found from what only it writes or chosen with the Control button: O-codes (sub / call with values, also from name.ngc next to the program, if, while, do, repeat, break, continue), named parameters and LinuxCNC's own expressions, `O100` … M99 with M98, turns in arcs (P), polar coordinates `@ ^`, splines G5, G5.1 and G5.2 / G5.3, rigid tapping G33.1, coordinate systems up to G59.3 with their rotation (G10 L2 / L20), G92.1–G92.3, G28.1 / G30.1, compensation by diameter (G41.1 / G42.1) and M70–M73.
- MAHO / Philips 432: the geometric calculations G64 / G63. Lines and circles given as in the drawing (an angle, a point on the line, a parallel, a centre), tangents, left and right intersections, roundings, matching circles and chamfers are worked out up to the next programmed point; what is missing or does not fit is named.
- Heidenhain SL cycles, ISO and Klartext: contours put together from subprograms (cycle 14 = G37), pockets and islands that may overlap, with the contour data of cycle 20 (G120): pilot drilling 21, rough-out 22, floor finishing 23, side finishing 24, and the open contour of cycle 25 (G125) with climb, up-cut or to and fro milling. The tool's paths beside the contour are exact lines and arcs.
- Heidenhain Klartext FK contours (FL, FLT, FC, FCT, FPOL): lines and arcs given by angles, lengths, centres, tangents, points on or beside them, closed contours and data relative to other blocks are worked out from all the blocks together. Where the data allow several contours (FSELECT), the simplest is drawn with a warning.
- Heidenhain cycles, ISO and Klartext: G254 (slot on a circle), the studs G256 (rectangle), G257 (circle) and G258 (polygon), and thread milling G262–G265 and G267 (one turn, a long helix or turns apart, right- and left-hand, countersinking, drilling first). Pockets and slots go down as Q366 says, on a helix or to and fro, instead of straight. Q374 turns the slot G253. Feeds by name (Q253=FMAX, Q207=FAUTO) are read.
- MAHO / Philips 432, from the Programming Manual CNC 3460/700: the milling cycles G87 (rectangular pocket), G88 (groove) and G89 (circular pocket), turned with B1=; the bolt circle G77; points G78 with P1, P2… in the moves and cycle calls; polar coordinates (B1= L1=, B2= L2=, B3= L3=, one coordinate with an angle); arcs by their angle B5= and helices by their pitch; E parameters with the control's formulas in any word; block repeats G14, macro and program calls G22 / G23 (in the same file or a file next to it) and jumps G29; chamfers, roundings and intersections with G11; mirror image and scaling G72 / G73; axes turned with G92 / G93 B4=. Until now these blocks were left out. Files that start with %MM or %PM and a number are recognised too.
- Heidenhain Klartext programs (`BEGIN PGM …`, .h files) are simulated: L, CC / C / CR / CT and the polar LP / CP / CTP with helices, single incremental axes (IX), arcs at right angles to XY (CC with Z), RL / RR, RND, CHF, APPR / DEP (LT, LN, CT, LCT), labels and REP by number or name, tools by name, CYCL DEF 200… and 7–11, CYCL CALL / POS / M99, FN 0–13, Q formulas, M140. What is left out (tilted planes, CALL PGM, point tables) is named on its line. Notepad++ colours an .h file as G-code when it starts with BEGIN PGM; C headers stay as they are.
- Heidenhain Q formulas: all the control's functions (also `^`, `%`, LOG, FRAC and SGN, and functions of longer expressions), worked out in the control's order.
- G95 (feed per revolution, times the spindle speed) and G93 (inverse time) give the right feeds and machining times; G95 used to be read as mm/min.
- Heidenhain ISO milling cycles: G251 rectangular pocket, G252 circular pocket and G253 slot (roughing from the inside out, allowances, walls and floor finished, position Q367, rotation Q224, climb or up-cut), G208 bore milling with a helix, and the patterns G220 (on a circle) and G221 (on lines) for any simulated cycle. `G79:G01 X… Y…` in one block is read.
- Heidenhain ISO contour elements: G24 (chamfer) and G25 (rounding, also next to arcs) with their own feed, G26 / G27 (approach and departure on an arc), G06 / G16 (arc tangent to the move before), G07 as a straight move. Until now these blocks were left out.
- Haas G150 general pockets are simulated: the outline from the subprogram (P), also with islands, ,C / ,R corners, rotation and G91; on each depth Q the outline with K left on the walls, then strokes I or J apart, and a finishing pass at the final depth. An outline that is not closed, goes the wrong way round for G41 / G42 or has the start point outside is an error.
- Haas G12 / G13 circular pockets are simulated: circles I, I + Q … K with the tool radius (D) taken off, L passes with G91 Z, back to the centre at the end; a tool too big for the first circle, or K not larger than I, is an error.
- Fanuc / Haas: `,C` (chamfer) between two straight moves and `,R` (corner round) between straight moves and arcs, at the end of a cutting block in G17; anywhere else the corner stays sharp with a warning.
- Chamfer mills and countersinks in tool comments (CHAMFER, COUNTERSINK, TEȘITOR, ZENCUITOR; the angle from `TAPER=45deg` per side or `90°`, 90° when none is given) cut with a cone instead of as a flat end mill.
- .i, .pm and .prg programs in the viewer's Open dialog, and as subprogram files next to the program.
- Sodick, from the LN2W graphic function table: G82 moves to half the distance to the origin; G128 / G129 … G928 / G929 sub-reference points and G60; G83 puts the position into an H register that the offset then uses; G84, G07, G48 / G49, G132–G137 accepted without motion (G84 was a tapping cycle); G959 noted as machine coordinates; O as a sequence number for M98; RX / RY / RI / RJ and KA / KX / KY warned.
- Sodick, from the Mark 25 operation manual: M06 (no EDM power) makes the moves of its block not cut; G28 returns to the G29 point; G11 / G12 skip or run the "/" blocks; FLAG3D scales the program (not the offset); G81 (axis limits), G83 (position into an H register) and G104 X (corner dwell) no longer move the wire or start a drilling cycle; G140–G142 get a warning, G154–G959 a note.
- Charmilles programs without G38 / G39 are found from the W, H, R on their G92 line.
- Charmilles Robofil wire EDM, ISO programming (from the Robofil ISO programming manual, 1996): arc centres I / J in absolute values and kept from arc to arc, numbers with or without a point, the format set by the G92 line (G92X0Y0: X2000 = 2 mm; G92X0.000Y0.000: X2 = 2 mm), G92 with W and H (reference plane and part height: the stock and the taper's other face), G27–G30 with A (taper, positive with the upper guide to the right), G38 / G39, G04 F, Z as the upper guide height, M06 / M12 (threading, wire cut), `:n` block numbers. The D offsets are in the machine's table, not the program: every D is drawn as half the wire diameter plus the gap from Machine setup, with a Ø0.25 wire unless a comment such as (D0.30) or Machine setup gives another. Found from G38 / G39 with G92 and no S or T; also in the Control menu.
- `:n` is read as the program number (O) on the other controls, as in Fanuc's ISO code.

### Fixed
- A drill without a flute length in its comment or the tool table is taken as long as a common drill of its size (DIN 338, above 20 mm DIN 345: Ø6 has 57 mm of flutes), not 2.5 × its diameter like an end mill, which gave shank warnings in ordinary holes. Spot drills, chamfer mills and countersinks stay at 2.5 × the diameter.
- The blank written in the program (Heidenhain BLK FORM or G30 / G31, Philips G99) is the automatic stock. Until now it was only mentioned and the stock was estimated around the cuts, so a rapid move down beside the real blank was reported as cutting into it. A blank the program never cuts into is left out with a message.
- Haas G72 (holes along a line) drills its first hole at the current position, not one step further.
- Notepad++: closing the editor while the viewer is still loading also ends the viewer; it used to open in a window of its own.
- A program with corner rounds inside an endless loop no longer keeps the viewer busy for hours; the loop is reported.
- Work offsets changed while the program runs (G10 L2 P1, `#5221 = #5221 + 50`, the external offset G10 L2 P0) draw the next part beside the first instead of on top of it; the external offset no longer pushes G55 away from a G54 that is not set.
- Fanuc with numbers in increments: Z50000 no longer puts the home height at 50 m, and G04 X1000 is 1 s.
- Heidenhain ISO: a polar helix over more than a turn (G13 G91 H+1080 Z-9) keeps all its turns.
- GOTO finds the next block with its number first, then one above it: a number used twice no longer loops for ever.
- Mirror with G41 / G42 in G18 / G19 keeps the tool on the right side; on wire programs the mirror (G05, G06, G08) turns the taper over too, and FLAG3D scales the corner rounds.
- After an arc with a zero radius (an error) the path goes on from the arc's end, not from its start.
- Text that is not G-code gives one message per line and is left out, instead of an error for each letter; a decimal comma (X10,5) is named.
- Taper cuts: a simulation that goes on from a saved state (scrubbing back, an edit near the end) also cuts the corner the wire swings round.
- Analyze: trim cuts back along the same contour are no longer reported as crossing or going straight back; the units check follows the control chosen for the file.
- Viewer: tool diameters and feeds in the legend and status bar are in inches in inch programs; a fixture STL saved again is read again; the grid stays light for a part far from the program zero; binary STL files with extra bytes at the end are read.
- Notepad++: a new document that gets the id of a closed one is checked for its language again.
- The tips for Fanuc codes no longer say that they are not checked against the manual.
- Fanuc, from the 0i-F operator's manuals: subprograms nest 15 levels (was 10); G51 P from 100000 counts in 0.00001 (P150000 = ×1.5); macro arguments without a point count in increments in standard notation; a hair reversal joined as tangent gets a PS0041 warning on Fanuc / Haas; warnings for G20 / G21 switched during the program or with moves, a G51 factor with a point, G51.1 inside scaling / rotation, a plane change under G68.
- Cutter compensation: a short move that meets the next element at a hair of an angle (CAM rounding to 0.001) is no longer an interference error when the offsets cross a few thousandths before it starts; it is joined as tangent. A tool that really does not fit is still an error.
- Notepad++: .i (Heidenhain ISO), .pm (MAHO / Philips) and .spf programs get the G-code colours. Notepad++ opens these extensions as Visual Prolog, Perl and nncrontab, so the plugin now switches such a file to G-code once, when its first lines read as a CNC program; a language picked by hand afterwards stays.
- Wire: M06 is no tool change (the moves after it lost their H register); the part after ':' in a 4-axis XY : UV block is left out with a warning instead of an error.

## [0.2.0] - 2026-12-19

### Added
- Control button in the viewer: shows the control found from the program and lets you choose Fanuc, Fanuc with numbers in increments, Haas, Heidenhain ISO, MAHO Philips 432 or Sodick wire instead; the choice is kept per file and the Notepad++ tips follow it. Fanuc and Haas are now told apart: chosen as Fanuc, Haas codes stop the program (PS0010), `G04 P` with a point is an alarm (PS0007), K on G73 counts repeats and M97 is no call; a Haas code (G154, G187, M97…) makes a program Haas.
- More of what programs for Fanuc, Haas, Heidenhain ISO and MAHO Philips 432 are written with: the older Heidenhain cycles G83 (pecking) and G85 (rigid tapping) with P01–P05; the MAHO vertical head (G18, tool along Y), drawn with the tool along Z; Haas G73 with Q and K (back to R every K); Philips G83 with J (chip breaking). The control pages mark with 🔸 what is known only from how programs are written.
- README: how far each control is checked, with what is still to check; `tools/control_status.py` counts it from docs/controls.
- Cutter radius compensation (G41 / G42) in G18 and G19 as well, in the plane's own axes (left and right seen from the third axis, as on the control). A plane change while compensation is on is warned.
- Notepad++: hovering a G or M code tells what it does on the program's own control (Fanuc / Haas, Heidenhain ISO, MAHO / Philips, Sodick wire), what CutSight does with it and whether that is checked against the manual yet, from the control tables in docs/controls. On Heidenhain G98 is a label, not the cycle return level.
- Notepad++: the code folds by tool (from each tool change, M6 or a Heidenhain ISO tool call, to the next one or the program end); G28 / G30 / G53 / G91 and the stops and ends (M0, M1, M2, M30, M99) have colours of their own; .pm (MAHO / Philips), .i (Heidenhain ISO) and .prg open as G-code. An existing CutSight.xml gets the new styles and extensions and keeps your colours.
- Measure → Program works as in CAD programs: the line or arc under the cursor lights up and the snap near it shows (□ end, △ middle, ○ centre, × intersection, ⊕ hole, ⊥ perpendicular to the first point). Click a snap for a point, or the line or arc itself for its length, radius, centre and angles. Two picks give what fits them: distance, perpendicular distance to a line, the gap between parallel lines, the angle between two lines, centre distance and gap between two arcs. The dimension is drawn in the view. Right click or Esc clears the picks, then leaves the tool. Measure → Stock works the same way: the top or bottom edge of a wall and the corners snap (made exact from the tool paths), elsewhere the surface is taken as before (a floor gives the pocket size, a wall the gap and the wall behind it); two picks give the size across a wall as a caliper reads it, the step in Z and the distance. The stock opacity can be set in the Measure card (the same value as in the stock settings).
- Control specifications (docs/controls): one table per control — Heidenhain ISO and Haas from their manuals, Fanuc, Philips 432 and Sodick to be checked — with what each code does on the control, what CutSight does and how sure it is.
- Heidenhain ISO: FN jumps D09–D12 to labels, D13 angle, G05 / G15 arcs in the direction of the last one.
- Haas: G77 back boring.
- The Wire panel lists offset changes, start holes and cut lengths. Click a contour to go to its first line in Notepad++.
- The status bar shows the machine state at the selected move or during playback, like a position readout: line, motion, position, feed, tool (D, spindle), compensation and the modes in force (G90 / G91, work offset, plane, canned cycle); wire programs show the H offset, taper and whether the wire is threaded.
- Program check (core): a report of what the interpreter does not flag on its own — very short cutting moves, moves straight back over the one before, wire contours that nearly close or cross themselves, tools that cut without a definition, units and G90 / G91 switched after the start, code after the end that nothing calls.
- Wire EDM (core): the contours of a program with their start holes (where the wire is threaded), length and whether they close; the cut length in total; the offset registers with the difference from the one before; the part's contour on the other face of a tapered cut.
- Select multiple lines in Notepad++ to highlight all their moves. A single caret returns to one-line highlighting.
- Measures from the program's geometry (core): an arc's centre, radius and angles, the holes (where the tool feeds straight down) and the distance between their axes, the angle between two straight moves, and snap points (ends, middles, centres, holes) near a point; exact to the program's digits, not to the stock grid.
- Slice the view along X, Y or Z, slide the section through the stock and flip the visible side. The view cube is bevelled as in CAD programs: click a face, an edge or a corner to look from there (Shift: the opposite side), the arrows around it turn the view by 90°, the house returns to the isometric view; drag the cube to turn the view.
- DXF export (core): moves written as an AutoCAD R12 drawing with arcs kept as arcs (full circles as circles), one layer per path, for programs whose drawing is lost.
- In the information panel, filter messages by kind or choose Analyze for a grouped program report. Click a result to go to its line.
- File → Export DXF saves the programmed contour and the other face of tapered wire cuts. Choose whether to include the centre path and rapid moves.
- Notepad++ marks errors and warnings on G-code lines. Hover for the message or a short explanation of a common G or M code.
- Haas, checked against the Mill Operator's Manual NGC (rev. U, December 2024): a G92 sets the G52 shift to zero; G60 is read (the move ends at the point, with a note) instead of being an unknown code; G41 / G42 in G18 / G19 and a stop or end (M00, M01, M02, M30) with compensation on are warned, as the control stops there; a setup option reads G10 L12 / L13 R as a diameter (Setting 40 DIAMETER). The Haas page cites the 2024 manual's pages.
- MAHO / Philips 432, checked against the Programming Manual CNC 3460/700 (891025): G43 / G44 are modal, axis by axis (each programmed axis ends the radius before / past it, G40 takes the tool tip back onto the programmed point); G0 follows the positioning logic (towards the part the plane first, away from it the tool axis first); after G79 a move in the plane alone goes onto the surface (the G79's Z); G51–G59 cancel a G92 / G93 shift; G53, G51 and G52 are the machine zero and the PRESET AXIS datum (not a pallet), and G25 / G26, G63 / G64, G66 / G67, G72, G74, G77 and G78 are no longer read with their Fanuc meaning; the G83 re-entry stops the clearance (Y) above the last depth; a cycle definition and G79 switch the radius compensation off.
- Sodick wire, checked against the Sodick LN1W / LN2W training manual (2012): G30 goes back to the G92 point; G80, G82 and G192 (edge finding) get a note instead of being dropped silently. The Sodick page cites the manual for the header, offsets, taper (G50–G52, TP / TN), corner rounds, rotation and subprograms.
- Fanuc, checked against the 0i-F Operator's Manual for machining centres (B-64604EN-2): G16 polar radius and angle are modal and start at 0 (a radius with G91 is measured from the tool, as with parameter PCC = 0); the Fanuc page cites the manual for G10 L12 / L13, the type A start-up, the outside corner connection (No. 19607) and the alarm texts. Heidenhain: G80 is the tilted working plane (a tilt gets a warning), no longer a cycle cancel.
- Sodick wire: `FLAG7 D…` (with a space) is read as FLAG7D, other FLAG… settings are left out with a note, G148 / G149 … G748 / G749 machine settings no longer give "Unknown G-code", and U0 V0 (upper guide upright) no longer gives an "Axis U / V" warning.

### Changed
- Messages that match a Fanuc alarm name it (PS0033, PS0034, PS0037, PS0041, PS0045); the Fanuc page lists them with their source.
- Editing a program cuts the stock again only from the first move that changed: the run goes on from a state saved before it (states are kept within 160 MB). An edit near the end of a long program no longer recuts all of it, and playing the simulation after an edit starts from the last state before the change. The saved states of a fine grid (up to 2000 cells a side) now stay within that memory too.
- The panel on the right follows what you do: Program (summary and legend), Messages (with Analyze and the filters), Measure while measuring and Wire for wire programs, as tabs. Starting to measure or opening Wire brings its page; leaving goes back to the page before. The error / warning count in the bar opens the messages. Measuring and the wire tables are no longer separate floating cards.
- Faster material removal: cells already below the tool are skipped before any arithmetic (several times faster on finishing and second passes), arcs are counted without making their points, and the collision list no longer scans itself on every move.

### Fixed
- Milling: before the program's first Z the head is at machine home, not at Z0, so a first X / Y move (straight after M6, before G43 Z…) no longer cuts a slot through the stock at the start of the simulation and is no rapid collision. A tool change (M6) takes the head up to home first, as on Fanuc and Haas. A program without any Z (a drawing in the plane) stays at Z0.
- Notepad++: G-code styles the theme left unreadable (white on white after switching to a light theme, styles without a colour of their own) are drawn in the theme's text colour; the Style Configurator keeps its colours.
- Wire EDM: a leaning wire (taper) cuts a slanted kerf while the program runs, so the section view shows the cut where the wire went; before, the kerf stood upright until a piece was taken out. Round corners and arcs the wire swings with its lean; only where the top face is cut does it take the operation's colour. The kerf still parts the pieces at the program plane.
- Take out: turning it off puts the pieces back; they stayed out, and playing the program took them out again at the end.
- `G68.2 X0. Y0. Z0. I0. J0. K0.` (no tilt, written before every operation in some programs) was read as a rapid to X0 Y0 Z0; a real tilt is now reported as not simulated.
- Haas `G73 … Q… K…` drilled the hole K times (K read as Fanuc's repeat count).
- Philips 432: `G51` (zero point off) was read as scaling.
- The interference message named the XY length in G18 / G19 too.
- Notepad++: a viewer that does not take a document within 5 seconds no longer hangs Notepad++ (the link reconnects); a document too large once converted to UTF-8, or too large for the memory, is reported as too large instead of failing.
- Notepad++: a click in the viewer goes to the line in the file the viewer shows, even when another tab is in front.
- Notepad++: the CutSight button starts the viewer again when the docked viewer was closed or crashed, instead of hiding its empty panel; with no viewer to start, the panel no longer stays open saying it is starting.
- Viewer: stepping back after Stop does nothing (the clock is at the start); Ctrl, Alt and Windows key combinations no longer trigger the one-key shortcuts; a setting changed just before closing is saved.
- A viewer left measuring while another window was in front no longer shows a stream of “NaN is not a valid value” errors; an unexpected error is shown once, not once per frame.
- A drop-down (stock, offsets, export) closes when its button is clicked again, instead of opening again.
- Bar buttons: an "on" button stays blue under the mouse (a little lighter) and an "off" one only lightens, with a short fade, so on and off no longer look alike while the mouse is over them. The Path and Colour buttons look on while their menu is open, as Stock and Offsets do.
- Viewer: changing the program while the simulation runs no longer advances the previous program's stock first; a failure while reading a program is shown as its error instead of closing the viewer; "NaN" or "Infinity" in a size box is refused; a program too long to time no longer locks the time slider; measured points are cleared when another file opens; Reload while a program is being read uses that program's path.
- Heidenhain ISO: G51 (next tool) no longer scales the program; M98 (open corners) is not a subprogram call; G43 / G44, G37, G39, G55, M97 are reported as not simulated; G36, G38 are accepted.
- Heidenhain ISO: Q formulas with parentheses work (they were read as comments), INT, SQ and NEG too; a cycle parameter can take another parameter (Q201=-Q5); a number too large in a line leaves that line out instead of stopping the reader.
- G18 / G19 arcs have their centre at the height of the plane (it was at 0), which measuring uses.
- Program check: codes written without spaces (N100M30, M98P1000, G91G28) are found; going in and out of a hole is not a move straight back; G98 L0 ends a Heidenhain label; Heidenhain units are G70 / G71; a long wire contour says when the crossing check is skipped.
- Wire: the other face of a tapered cut is worked out contour by contour, so separate contours are not joined.
- DXF export: all entities at Z 0, so lines and arcs meet in any CAD program.
- Measuring: snaps at the start of a cut after a rapid, one snap per point, holes bored upwards after a rapid.
- Viewer: a settings or tool file that cannot be read is kept as .bad instead of being overwritten; files are saved through a temporary file; a failed start shows a message and closes instead of staying hidden.
- A second viewer takes the Notepad++ link when the first one closes, instead of never connecting.

## [0.1.0] - 2026-12-15

First release: G-code simulator for Notepad++ (3-axis milling and Sodick wire EDM with taper), with material removal, checks and comparison with the part.

### Added
- Shift+F or Shift+click Fit frames the stock. F frames the full path using its projected size in the current view.
- Reversed compensation moves show the reversal distance, programmed XY length and offset. Arc errors include units, radius difference and tolerance. Rapid collisions on estimated milling stock identify the assumed top.
- `CutSight-<version>-plugin-portable-win-x64.zip` contains the self-contained plugin from the full portable package for existing Notepad++ x64 installations.
- Machine setup accepts wire diameter, spark gap per side and a fallback cutting speed in mm/min. H still sets the centre path. The estimate uses the configured speed only where F is missing.
- Drag a program onto the viewer to open it. A program opened in the viewer (Open or dropped) opens in Notepad++ too when it is connected, so the code is there to read; protocol message `open`.
- On top (T): the viewer in a window of its own stays in front of all other windows, also while you work in another program; remembered between runs.
- Portable package `CutSight-<version>-portable-win-x64.zip`: Notepad++ (portable, unchanged) with the plugin and a viewer that carries its own .NET runtime; unzip anywhere and run, no installation or admin rights.
- Haas: G70 / G71 / G72 bolt hole patterns with the active drilling cycle, G73 / G83 with I / J / K (pecks getting smaller down to K), M97 local subprograms, G154 Pn and G110–G129 work offsets, 5-digit O numbers; M99 P… returns to a block of the caller.
- Macro B: more system variables (#4002, #4005, #4007, #4009, #4010, #4014, #4107, #5041–#5043, #5221… and #7001… work offsets, which can also be set), commons #200–#499, part counter #3901; any other system variable is read as vacant with a warning instead of stopping.
- Heidenhain ISO: files as saved on the control (" *" block end, "~", cycle names), G79 cycle call, FN functions D00–D08 and Q formulas, Q in coordinates (Z-Q5), labels (G98 L n, L n,r: subprograms after the end and section repeats), the circle centre kept from the last I / J and G29, polar moves G10–G13, datum shift G54, mirror G28, rotation G73, scaling G72, M91 / M92.
- Cutter compensation: outside corners as straight moves (Fanuc's default) as an option in the machine setup, instead of arcs.
- Fixture (vise, clamps) from an STL in program coordinates, set in the stock setup: drawn with the part and checked against the cutter, shank and holder along every move.
- Take out: click a piece of the stock cut free (a wire slug, a part off a through profile) to take it out and see what remains; it stays out for the finished part and while simulating, until put back.
- Stock from an STL (a casting or an earlier operation's result): its top, seen from above, is the material; set in the stock setup.
- Compare with the part: load an STL (in program coordinates, as exported from CAM) and the stock is coloured cell by cell, seen from above: in tolerance, gouged or material left, with the percentages and the extremes; the tolerance is set in the card.
- Modal macro calls: G66 P… L… with arguments calls the macro after every block that moves an axis, until G67.
- Wire taper (G51 / G52 with A, also A on a line of its own): the wire's path on the other face (TN) is drawn beside the program plane (TP), with the wire shown between them every so often; in the simulation the wire leans between the two faces. Once the slug (or the frame) is taken out, the walls lean in the stock as the wire did (shown from above and underneath).
- Heidenhain ISO programs (recognised by "%name G71", "N99999999 %" or G200… Q…= cycles): absolute arc centres, G70 / G71 units, T as the tool call, drilling cycles G200 / G201 / G202 / G203 / G205 / G206 / G207 / G240 with their Q parameters, called with M99 or modally with M89; the blank (G30 / G31) is reported. M99 no longer stops these programs.
- MAHO / Philips 432 programs (recognised by "%PM" or G79 with G81…): absolute arc centres, G70 / G71 units, drilling cycles G81… (Y set-up clearance, Z depth, I / K pecks) run at each G79; G43 / G44 approach shown as a move to the point; tool comments on numbered lines are read.
- Sodick wire: header lines with signed columns, QAIC, CRT( … ), BSA and other named machine functions, G149 / G249 are read without errors; a taper angle A on a line of its own is noticed.
- Programmable coordinate transforms: rotation G68 / G69 (any plane, G91 adds to the angle), scaling G51 / G50 (P or per-axis I / J / K, about a centre), mirror G51.1 / G50.1 and Haas G101 / G100, polar coordinates G16 / G15 (also for canned-cycle hole patterns). Mirrored arcs turn the other way and G41 / G42 swap, as on the machine.
- Wire EDM: mirror G05 / G06, axis exchange G08 (G09 cancels) and figure rotation G26 RA (adds up, G27 cancels), all about the G92 point.
- Stock opacity slider (10–100 %) in the stock setup, applied at once and remembered: a clear stock shows the path and the tool inside it.

- Wire EDM, 2 axes, Sodick dialect (LN2W manual): recognised from the header (H000 = …, C001 = …), TP / TN or G92 with T84 / T91 / G29. Offset registers H drive G41 / G42 (the wire offset), each register is a pass in the operations panel; M98 P jumps to a sequence number N and M99 / M199 return; T and C codes are machine functions and cutting conditions; G01 … R rounds the corner; FLAG7D adds to all offsets. The wire is drawn through the part, the stock is a plate between TP and TN (20 mm if not set) and the wire cuts through it. Taper (G51 / G52 A), 4-axis (G74), mirror (G05 / G06 / G08) and rotation (G26 RA) are reported as not simulated yet. Sample: `samples/wire-sodick-punch-die.nc`.
- Custom macro B: variables (#1–#33 local, #100–#199 and #500–#999 common), expressions in brackets with + − × ÷ MOD AND OR XOR and EQ NE GT GE LT LE, functions (SIN COS TAN ASIN ACOS ATAN incl. ATAN[y]/[x], SQRT ABS ROUND FIX FUP LN EXP POW), addresses with values like X#1 or X-[#1+2] (a vacant variable leaves the address out), #i = …, IF […] GOTO n, IF […] THEN, GOTO, WHILE […] DO1–3 / END1–3, G65 P… L… with arguments A–Z as #1–#26, system variables #5001–#5003 (position), #4001 #4003 #4006 #4109 #4119 #4120, #3000 alarms. Endless loops and division by zero are reported.
- Work offsets: G54–G59 and G54.1 Pn switch coordinate systems, G10 L2 / L20 set them in the program, G52 shifts locally, G92 / G92.1 set and cancel the current position. Their values (as on the machine) can be typed in the gear window; the view is in G54, so parts on several offsets show side by side. An offset whose value is not known is drawn on top of G54, with a warning.
- Subprograms in other files: an M98 P2001 that is not in the program runs O2001, O2001.nc, 2001.nc… from the program's folder (any case, the usual extensions; a file without an O number or M99 is the whole subprogram). Its moves and messages show on the M98 line.
- Shank and holder checks with the stock on: material standing above the flutes inside the tool's radius (the shank rubs) and material reaching the holder (a generic collet chuck from the stick-out, widening 30 mm higher) are reported as errors on their lines, with the lengths used. Flute length and stick-out come from the comment (FL, SO) or the tool's pencil; otherwise 2.5 × D and 4 × D are assumed.
- Measuring the stock (Measure, or D), with sizes worked out from the tool paths themselves (to 0.001 mm), not from the display grid. Click a wall: the gap in front of it to the opposite wall and the thickness of the wall behind it, along the wall's normal (snapped to X / Y), at the clicked height. Click a floor: depth, material left under it, and the pocket size in X and Y halfway up its walls. Click the top: the material under it in X and Y. Two walls give the wall-to-wall size along the first one's normal, two floors the step in Z. Values can be copied.
- Stock resolution in the stock window: 800, 1200 or 1600 cells along the longer side, for walls found closer.
- Round stock: a bar standing along Z, with centre, diameter and Z range, chosen in the stock window next to Stock. "Take the auto size" proposes the smallest whole-mm bar around the automatic block. Outside the circle there is no material: nothing is drawn or cut there, and rapids outside it are not reported.
- Tool table: the pencil on an operation opens the tool — shape, diameter, corner radius, point angle, flute length, stick-out. Saved by T number in `%APPDATA%\CutSight\tools.json`; it wins over the program's comments (also for the cutter compensation radius), for every program, until "Use the program's" removes it. Operations from the table are marked "tool table".
- Drill point angle: spot and centre drills (SPOT, CENTER, CENTRU in the comment) get 90°, an angle written in the comment ("135DEG", "140°") is used, other drills 118°. Used for the 3D tool and the material removal.
- Material removal (3-axis, Z map): tick **Stock** (or press M) and the block is cut as the tool runs; stopped, the view shows the finished part. Flat, ball, bull nose and drill (118° point) shapes, surfaces tinted with the colour of the tool that cut them last. The block is automatic (around the cuts, top at Z0) or set by hand from the button next to Stock. Rapid moves that go through material are reported as errors with their depth. Scrubbing back restores saved states instead of cutting again from the start.
- Operations panel, top left over the view (like a CAD browser): one row per tool run, in program order, with the tool's colour, number, diameter and shape, its CAM comment, start line and machining time. Click a row to put the tool at the start of that operation and the Notepad++ caret on its tool change; the eye hides or shows that operation's path. During a simulation the current operation is selected. Folds to a pill (button or O).
- Path colours by motion (rapid, linear, arc), by programmed feed rate or by tool, chosen in the toolbar or cycled with C, with a legend in the information panel. Up to 12 different feeds each get their own colour from blue (slow) to magenta (fast); with more, the colour follows the value. Lines with errors stay red in every mode.
- Subprograms in the same file: M98 P… with L or K repeats, or Fanuc's M98 P*ttttpppp* (repeats in the upper digits), nested up to 10 levels, M99 back. Subprograms may come before or after the main program. Moves keep the line of the subprogram, so "Follow in editor" shows the active line inside it.
- Canned drilling cycles in G17, Fanuc style: G81, G82, G83 (deep hole, back to R after each peck), G73 (chip breaking), G84/G74 (tapping, out at feed), G85, G89 (boring, out at feed), G86, G76, G87, G88 (out at rapid), with G98/G99, R and Z in G90 or G91, Q, and K/L repeats. The peck retract/clearance is 0.5 mm (Fanuc parameters 5114/5115 on the machine).
- Tool simulation: a 3D model of the tool and a generic holder runs along the path. Play/pause, step by move, jump to start/end, a slider over the whole run and speeds from 0.25× to 250× real time (keys: Space, ←/→, Home/End, Esc). The path ahead of the tool is drawn faintly. "Follow in editor" moves the Notepad++ caret with the tool; while paused, moving the caret or clicking a move puts the tool there.
- Path shown "As programmed" by default: the lines are the G-code and the tool, with its compensation, runs beside them, its edge on the contour (the tool-centre path is drawn faintly). "Tool centre" in the toolbar shows the tool-centre path instead. The holder can be hidden (hidden by default) and the tool drawn see-through, so that from the top you see the tool's diameter over the path. View options are kept in `%APPDATA%\CutSight\viewer.json`.
- Tool shapes from CAM comments: flat, ball, bull nose (corner radius `CR=`/`R`), drill; flute length `FL=`/`LC=` and stick-out `SO=`/`OL=` when written, otherwise 2.5 D and 4 D. Unknown tools are drawn as a flat end mill.
- Cutter radius compensation (G41/G42, G40) in the XY plane: the tool-centre path is computed and drawn next to the programmed path. Start-up and cancel as Fanuc type A, inside corners trimmed at the intersection, outside corners rounded with the cutter radius, Z-only moves keep the offset. Interference (a tool that does not fit, or an inside arc smaller than the tool) is reported as an error.
- The cutter radius comes from G10 L12 (and L13 wear) in the program, or from the tool's diameter in a comment as CAM systems write it: `(T1 D10 FLAT END MILL)`, `(T1 D=10. CR=0.)`, `(DIA. - 10.)`, `(Ø10)`. A negative radius swaps the side, D0 cancels the offset.
- G-code colouring in Notepad++: a "G-code" language (Language menu) for .nc, .ngc, .tap, .cnc, .gcode, .mpf, .spf, .eia, .iso, .ptp and .min files. G0, G1, G2/G3 and G40–G49 have their own colours (matching the 3D view), as do M-codes, axes, I/J/K/R, F/S, T/D/H, line numbers, comments and macros. Colours can be changed in Settings → Style Configurator → G-code. A program still shown as normal text gets the G-code language when the viewer opens.
- CutSight button in the Notepad++ toolbar (light and dark icons) and a CutSight menu in the menu bar next to Plugins; the button and "CutSight viewer" show and hide the panel. `[Menu] MenuBar=0` in `plugins\Config\CutSight.ini` removes the menu-bar entry.
- Application icon for the viewer.
- CutSight viewer: 3D backplot of G-code programs with orbit, pan, zoom at the cursor, standard views and fit.
- Notepad++ plugin: the viewer follows the active document and the caret line; clicking a move in 3D moves the caret to its line. Live sync can be turned off.
- G-code interpreter for 3-axis milling: G0/G1/G2/G3, arcs in G17/G18/G19 with I/J/K or R (R < 0 for arcs over 180°), helices, G90/G91, G90.1/G91.1, G20/G21, tool changes, feed and spindle.
- Optional Fanuc reading of numbers without a decimal point (X1000 = 1 mm).
- Program checks: arc end point off the circle, R too small, feed moves without F, conflicting codes, unknown codes; features not simulated yet are reported.
- Summary of a program: feed and rapid length, run-time estimate, size.

### Changed

- The toolbar is a floating command bar over the view, top left (the operations panel under it), in the style of the side panels: icon buttons with captions in groups (File, View, Display, Simulation), view buttons with a cube showing the face, Path and Colour as drop-down buttons, toggles lit when on. It wraps on a narrow view, and the side panels move below it when they would meet. The operations and information panels are shown and hidden from a Panels group at its end, where the error and warning counts are, instead of from pills over the view.
- The information and messages panel floats over the 3D view, top right, half transparent, so the view keeps the full width. A button (or the I key) folds it to a small pill with the error and warning counts.
- Simulation speed is a slider, like a volume control: logarithmic from 0.1× to 500×, sticking to 1×, 2×, 5×, 10×… Mouse wheel and + / − step it, double-click goes back to 1×.
- The viewer opens docked in a Notepad++ panel to the right of the text (CutSight → Dock viewer next to the text turns this off). In a narrow panel the summary and messages move below the 3D view.

### Fixed
- Automatic milling stock keeps its inferred top for level paths and shallow cuts. A circle at Z0 no longer creates a 0.5 mm rapid collision. Manual stock that cannot be loaded is reported instead of silently substituted.
- Recompute the selected line after live edits and show arc plane, radius, diameter, sweep, length and centre. Mark assumed tools and show edits to T0. Avoid shifting the editor viewport on jumps to visible lines.
- Wire stock respects TP/TN thicknesses below 0.5 mm. Sizing and surface measurements skip travel without the wire.
- Centre-only full circles in all three planes, and continuous moves when a rotation, mirror or scale changes the coordinate frame.
- Wire threading uses parsed T words, including compact numbered lines. Comments no longer select Heidenhain cycles or thread the wire. Mill tool changes override weak wire detection hints. Malformed wire numbers produce line diagnostics.
- G04 pauses count in the estimate and playback. The clock, operation list and summary show total hours for multi-day jobs.
- Live sync cancels superseded interpretations.
- Documents above the 64 MiB Notepad++ sync limit clear the old path and show an error.
- Wire stock removal uses diameter plus twice the radial gap when configured. The operation list shows signed H independently of wire diameter.
- The first click on the CutSight button (or menu item) after starting Notepad++ opened the docked viewer and closed it again at once; it now opens it.
- The check marks in the CutSight menu of the menu bar (Dock viewer next to the text, Live sync, CutSight viewer) follow the setting; they only changed in the Plugins menu.
- G87 back boring is drawn (R under the part, up at feed to Z) instead of refused.
- WHILE / END loops are kept per program, so a subprogram's DO1 no longer ends its caller's; G65 / G66 arguments (F, D, T, M) no longer change the feed, the offset or the tool, and M is passed as #13.
- Haas G12 / G13 / G150 / G47 are left out with a warning instead of a rapid plunge; common CAM codes (G187, G103, G05.1, G08, G09) are accepted quietly; an unknown code is reported once.
- Two codes of the same group in a block are a warning (the last one is used), as on the control.
- Heidenhain: G54, G28, G73, G16, G10, G04 F and D no longer take their Fanuc meaning (a false plunge, peck cycles, a lost radius offset, a changed feed); a positive Q201 is an error; G207 / G209 feed from the pitch Q239; G240 depth from Q343 / Q344; pecks counted from the surface with Q200 above the last depth; program names with "-".
- MAHO / Philips 432: G83 pecks K first, smaller by I down to I; I / J from the start point with G91; G98 / G99 (graphics window, blank) no longer move the tool; G92 / G93 shift the zero; G27 / G28 / G29 / G73 no longer take their Fanuc meaning; B retract, G84 J pitch; G87–G89 pockets are not drilled as holes; the surface is the last programmed Z; G43 / G44 stop the tool radius before / beyond the point; G41 with an arc right after G43; NUM / Fagor G79 programs are no longer taken for Philips.
- Cutter compensation: a G40 on a Z-only move ends the offset on the move before (the wall was trimmed short); a full circle after a near-tangent join stays a full circle; a new D straight on no longer makes a 360° loop; offsets that do not meet at an inside corner and cancelling on an arc are errors.
- Stock: the last row of cells no longer reaches past the stock (false collisions just outside it); the holder check matches the drawn holder; a rapid that only grazes a wall (0.02 mm) is not a collision.
- Wire EDM: the automatic plate takes in the path on the other face of a taper, so a large angle no longer runs out of the stock.
- Control characters in a program (Ctrl-Z at the end, tape leaders, a byte-order mark) are skipped instead of reported as unexpected characters.
- Wire EDM: moves before the wire is threaded (T91; after T90) neither cut the plate nor count as rapid collisions, so the positioning to the start hole is no longer an error.
- Cutter compensation: moves that are tangent but written with rounded coordinates (0.001 / 0.0001) are joined as tangent, instead of "offset moves do not meet" warnings and false "arc would run backwards" interference errors on small fillets.
- Automatic stock for programs with Z0 at the bottom of the part: the top is the highest level cut sideways, not the highest feed move, and "high feed" linking moves (G1 at four times the usual feed or more, used instead of G0) are left out like rapids. The stock no longer reaches up to the clearance plane, which made every retract a rapid collision.
- G53 Z… and G28 / G30 Z… (home in Z, as many programs start and change tools) are shown as a rapid up to 25 mm above the highest Z of the program, instead of being left out: the first XY move no longer runs at Z0 through the part. G53 / G28 in X and Y stay left out, with a note. A home in Z before the first move only sets where the tool starts, so no rapid is drawn up from (0,0,0) through the part. Shank and holder contacts found with assumed lengths (no FL / SO for the tool) are warnings, not errors.

- Inch programs: the program's first G20 / G21 now holds from its first line, so a tool list in comments above G20 is read in inches too; wire offsets and TP / TN are scaled in an inch program. The viewer shows sizes, positions, feeds, tools and measurements in the program's units (inches for G20).
- Docked viewer: parts of the window (toolbar, playback buttons, summary) stayed blank after Notepad++ repainted its panel.
- Orbiting, panning or zooming distorted the 3D view (the view matrix reached the shader transposed).
