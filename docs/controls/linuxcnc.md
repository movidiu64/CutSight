# LinuxCNC

Source: the LinuxCNC documentation on linuxcnc.org (docs/html/gcode, read December 2026): pages G-code overview,
G-codes, M-codes, O-codes and Coordinate systems, named below as *overview*, *G*, *M*, *O* and *coordinates*.

The control is found from what only it writes: O-codes (`o100 sub`, `o<hole> call`, `o10 while […]`),
named parameters (`#<depth>`), G33.1, G59.1–G59.3 and G64 P. Another program can be read as LinuxCNC with the
**Control** button. Where LinuxCNC stops with an error, CutSight gives the error and goes on with the next line.

Marked *rs274*: seen with LinuxCNC's own interpreter without a machine (2.10.0~pre2, December 2026), where the pages say nothing
or something else. `tools/linuxcnc_compare.py` compares its moves with those of CutSight for any program; the programs in
`tests/programs/linuxcnc` give the same.

| Code | On the control | CutSight | Status |
|---|---|---|---|
| Lines | Upper and lower case, blanks anywhere; comments in ( ) and after `;`; a program ends at M2, M30 or the second % (*overview*) | Simulated | ✅ |
| Numbered parameters | #1–#30 belong to the subroutine; the others are 0 until they get a value; parameters set on a line change after all its values are read; `##2` (*overview*) | Simulated; the values a machine keeps from one program to the next are not known (0) | ✅ |
| Named parameters | `#<name>` belongs to the subroutine and must have a value; `#<_name>` is global; EXISTS, also of a number (*overview*, *rs274*) | Simulated | ✅ |
| Predefined parameters | `#<_x>`, `#<_metric>`, `#<_feed>`, `#<_current_tool>`, `#<_task>` …; #5161–#5183 the positions of G28.1 / G30.1, #5210 whether G92 is applied, #5211–#5390 offsets, #5061–#5070 probe, #5400–#5428 tool and position, which a program cannot change; 5601 is the last (*overview*, *rs274*) | Simulated. #5161–#5183 are places on the machine, in the units of the program: with a warning while the place of G54 is not known (G10 L2 P1), or when the program gave them no value; `#<_task>` is 0 (a preview); `#<_ini[…]>` and `#<_hal[…]>` are read as 0, with a warning. #5061–#5063 after a probing move are its programmed end, with a warning when they are read | ⚠️ |
| Expressions | `**`, then `* / MOD`, `+ -`, comparisons, and AND OR XOR (logical); FIX rounds down, FUP up; ATAN[ ]/[ ] in four quadrants (*overview*) | Simulated | ✅ |
| `sub`, `endsub`, `return`, `call` | Up to 30 values become #1–#30, the others are the caller's; a value comes back in `#<_value>`; 10 levels (*O*) | Simulated; also the number worked out: `o[#1 + 100] call` | ✅ |
| `o<name> call` from a file | name.ngc in the machine's subroutine folders (*O*) | The file is looked for in the folder of the program | ✅ |
| `if`, `while`, `do`, `repeat` | With elseif / else, break and continue (*O*) | Simulated | ✅ |
| M98, M99 | `O100` … M99, M98 P L: Fanuc's subprograms: they share #1–#30 with the program; L0 does not run them (*O*) | Simulated; M99 in the main program ends the simulation instead of starting again | ✅ |
| `(MSG, …)`, `(DEBUG, …)`, `(PRINT, …)`, `(LOG, …)` | Messages and log files (*overview*) | Read as comments | ❌ |
| G0, G1 | Rapid and feed move, both coordinated: a straight line; the axes need a motion code in force (*G*) | Simulated | ✅ |
| G2, G3 | Centre with I / J / K or radius R; P turns; the two radii may differ by 0.005 mm or 0.1 % (*G*) | Simulated | ✅ |
| `@` and `^` | Polar coordinates about X0 Y0; with G91 they add to the point's own (*overview*) | Simulated | ✅ |
| G4 | Pause, P in seconds (*G*) | Simulated | ✅ |
| G5 | Cubic spline: I / J the first control point from the start, P / Q the second from the end; without I and J it goes on from the G5 before (*G*) | Simulated, in straight pieces within 0.002 mm | ✅ |
| G5.1 | Quadratic spline with one control point I / J (*G*) | Simulated, in straight pieces within 0.002 mm | ✅ |
| G5.2, G5.3 | NURBS: points X / Y with their weight P, order L; marked as experimental (*G*) | Simulated with the knots of its own source (2.9.4, `knot_vector_creator`), which the page does not describe | ✅ |
| G7 | Lathe: X as a diameter (*G*) | Left out with a warning | ❌ |
| G8 | X as a radius, as at the start (*G*) | Accepted | ✅ |
| G10 L1, L10, L11 | Tool table (*G*) | R (the radius) is used by G41 / G42; the lengths are not | ⚠️ |
| G10 L2, L20 | Offsets of a coordinate system P1–P9 (P0: the one in force) and its rotation R; L20 so that the tool is at the coordinates given, the axes that are not given stay as they read, also in a turned system; L20 with R is an error (interpreter of 2.9.4); G91 does not change them (*G*). L and P are whole numbers: 2.9.4 cuts P1.5 off to P1 without a word; I or J, and the system in force with compensation on, are errors | Simulated; an error for a P or L that is not whole, and the block is left out | ✅ |
| G17, G18, G19 | Planes XY, ZX, YZ (*G*) | Simulated; drilling cycles in G17 only | ✅ |
| G17.1, G18.1, G19.1 | Planes of the axes U, V, W (*G*) | Left out with a warning | ❌ |
| G20, G21 | Inch, millimetre (*G*) | Simulated; a program without them is read in millimetres. Those on a line that the program does not come to do not count | ✅ |
| G28, G30 | Through the block's point to the position kept with G28.1 / G30.1; all axes without a point (*G*) | Simulated when the program keeps the position, also by #5161–#5163 / #5181–#5183; otherwise Z as a move home, X / Y left out. With cutter compensation on: an error | ⚠️ |
| G28.1, G30.1 | Keep the position, on the machine, in #5161–#5163 / #5181–#5183 (*G*) | Simulated | ✅ |
| G33 | Move with K per turn of the spindle, for threads (*G*) | A feed move at K times the speed | ✅ |
| G33.1 | Rigid tapping: in and back out with the spindle reversed, I times faster (*G*) | Simulated; the way the spindle needs to stop is not drawn | ✅ |
| G38.2, G38.3, G38.4, G38.5 | Probing: moves until the probe touches or lets go; the point is in #5061–#5069, and #5070 is 1 when it worked, 0 when not. G38.2 and G38.4 stop the program when it did not, G38.3 and G38.5 go on (*G*) | Where it touches is not known: the move is drawn to its programmed end without cutting, and the straight way back out of it is no contact. The tip may touch what it comes to; the shank and the holder are checked against the stock, the fixture and the chuck: an error before the tip can have touched the stock, a warning after it. #5070 is 1; after G38.3 and G38.5 a warning says so when it is read. With cutter compensation or feed per turn (G95) on: an error | ⚠️ |
| G40 | Cutter compensation off; the next move in the plane is a straight one, not shorter than the cutter diameter (*G*) | Simulated, with an error for an arc or a shorter move | ✅ |
| G41, G42 | Compensation with the radius of tool D, or of the tool in the spindle; the lead-in ends beside the point it is programmed to and is longer than the radius (*G*); the corners as its interpreter 2.10 makes them | Simulated, compared with that interpreter; a lead-in that is too short gets an error | ✅ |
| G41.1, G42.1 | Compensation with the diameter D (*G*); below zero it is the other side (interpreter 2.10) | Simulated in the same way | ✅ |
| G43, G43.1, G43.2, G49 | Tool length offsets; G43 without H, or with H0, takes the tool in the spindle; H not below 0 (*G*) | The path shows the tool tip; an error for a negative H, a warning for a tool that comes down without a length or with that of another tool | ⚠️ |
| G52 | Shift of the coordinate system, in the same registers as G92 (*coordinates*) | Simulated | ✅ |
| G53 | Move in machine coordinates, not with cutter compensation on (*G*) | Z as a move home, X / Y left out; with compensation on an error | ⚠️ |
| G54–G59, G59.1, G59.2, G59.3 | Nine coordinate systems; not changed with cutter compensation on (*G*) | Simulated from G10 or the setup (G54–G59), as differences to G54; with compensation on an error | ✅ |
| G61, G61.1, G64 | Exact path or blending within P and Q (*G*) | Accepted: the path is drawn exactly | ⚠️ |
| G70, G71, G71.1, G71.2, G72, G72.1, G72.2, G76 | Lathe cycles (*G*) | Left out with a warning | ❌ |
| G73, G83 | Peck drilling with Q; back 0.254 mm, or to R and down to 0.254 mm above the last depth (*G*); newer versions 1 mm (*rs274*) | Simulated with 0.254 mm | ⚠️ |
| G74, G84 | Tapping, left and right hand, out at feed (*G*) | Simulated | ✅ |
| G81, G82, G85, G86, G89 | Drilling and boring, with a pause P, not below 0; G86 needs the spindle turning (*G*) | Simulated, with an error for these | ✅ |
| Cycle rules | R and Z stay; with G91 R counts from where the tool was when the cycles began (*rs274*), Z from R, and L repeats, with `^` round the circle (*rs274*); from below R up to it first; G98 back to where the cycle began if that is higher than R; not with cutter compensation or inverse time (G93) on (*G*) | Simulated, with an error for these | ✅ |
| G80 | Cycle off; no motion code in force after it (*G*) | Simulated, axes after it are an error | ✅ |
| G87, G88 | Do not exist (*G*) | An error | ✅ |
| G90, G91, G90.1, G91.1 | Absolute and incremental positions and arc centres (*G*) | Simulated | ✅ |
| I, J and K as places, without G90.1 | They are distances from the start of the arc then (*G*) | A message when the arcs of a program fit only as places; drawn so with `(CUTSIGHT CENTRES ABSOLUTE)` | ✅ |
| G92 | The tool gets the coordinates given; an axis that is not given keeps its offset (interpreter of 2.9.4) | Simulated | ✅ |
| G92.1, G92.2, G92.3 | The G92 offset off and forgotten, off, and on again (*G*) | Simulated | ✅ |
| G93, G94, G95 | Feed as inverse time, per minute, per turn; with G93 every line with G1, G2 or G3 needs its own F (*G*). G94 and G95 forget the F of before, also when they were on already (interpreter of 2.9.4); M72 brings it back | Simulated; without the F an error, and the one of before is used | ✅ |
| G96 | Constant surface speed (*G*) | Left out with a warning | ❌ |
| G97 | Spindle speed in rpm (*G*) | Simulated | ✅ |
| G98, G99 | Cycles: back to the first level or to R (*G*). G99 when the program has neither (*rs274*) | Simulated, with a note when the program has neither: the machine may have G98 from its settings or from the program before | ✅ |
| M0, M1, M60 | Stops (*M*) | Passed | ✅ |
| M2, M30 | Program end (*M*) | Simulated | ✅ |
| M3, M4, M5, M19 | Spindle; $ picks one (*M*) | S is used for the feed; one spindle; a cut with it stopped gets a warning | ⚠️ |
| M6, M61 | Tool change; the number of the tool in the spindle (*M*) | Simulated; Z is drawn going up before a change; a cut after it without a new Z gets a warning | ✅ |
| M7, M8, M9 | Mist on, flood on, both off (*M*) | Accepted | ✅ |
| M48–M53 | Feed and speed override (*M*) | Accepted | ✅ |
| M62–M68 | Digital and analog outputs and inputs (*M*) | Left out with a note; #5399 is 0 after M66 | ❌ |
| M70–M73 | Keep and bring back units, plane, distance mode, offsets, F, S …; M73 at the end of the subroutine (*M*) | Simulated | ✅ |
| M100–M199 | Programs of the machine's owner (*M*) | Left out with a note | ❌ |
| A, B, C, U, V, W | More axes (*overview*) | Left out with a warning | ❌ |
