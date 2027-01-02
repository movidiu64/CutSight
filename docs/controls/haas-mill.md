# Haas mills (NGC control)

Source: Haas Mill Operator's Manual, Next Generation Control, 96-8210 rev. U, December 2024 (haascnc.com):
G-code list p. 298–302, G-code descriptions p. 308–407, cutter compensation p. 199–200, canned cycles
p. 209–211, M-code list p. 409–411, settings p. 439–. Haas follows Fanuc in most of what is not listed here;
see [fanuc-mill.md](fanuc-mill.md). The list of the 2025 edition (G p. 317–322, M p. 433–436) is whole here, so a code that is in no
row does not exist on the control: it is an error in the program, and its block is left out. Rows marked 🔸 are known only from how programs are written.

## G codes

| Code | On the control | CutSight | Status |
|---|---|---|---|
| G00 | Rapid; E is the speed in per cent, this block (2025 manual p. 322); generally not a single straight line: each axis goes at its own highest speed (2025 manual p. 322). Setting 335 can make it a straight line (p. 517) | Simulated: with corners when Machines says so, as the Haas templates do; otherwise a straight line, and the way with corners is checked too. Without acceleration | ✅ |
| G01–G03 | Linear, arcs (p. 308–) | Simulated | ✅ |
| ,C / ,R at the end of a G01 block | Chamfer / corner round to the next move: ,C is the distance from the corner to each end of the chamfer, ,R the radius of a tangent arc; between two G01 blocks (Haas mill programming workbook) | Simulated in G17; a chamfer next to an arc stays sharp, with a message | ✅ |
| G04 | Dwell: P with a point in seconds, without a point in ms (p. 318) | Simulated | ✅ |
| G09 | Exact stop, this block (p. 318) | Accepted | ✅ |
| G10 | Set offsets: L2 / L20 work, L12 / L13 diameter or radius by Setting 40 (p. 319) | L2 / L20 work offsets; L12 / L13 as a radius, or a diameter when chosen in the setup (Setting 40) | ✅ |
| G12 / G13 | Circular pocket CW / CCW from its centre: I first (or only) radius, K finished radius, Q step, L passes with G91 Z, D tool radius (p. 320) | Simulated, with the tool radius taken off as the control does and the circles joined with tangent half circles that start at 3 o'clock (figure F7.7 of the 2025 manual) | ✅ |
| G17–G19 | Plane (p. 323); cutter compensation in G17 only (p. 200) | Simulated; G41 / G42 in G18 / G19 gets a warning (the control stops) | ✅ |
| G20 / G21 | Inch / mm (p. 323) | Simulated | ✅ |
| G28 | Return to machine zero (p. 323) | Z as a move home, A back to its zero, X / Y left out | ⚠️ |
| G29 | Return from the reference point: through the point of the last G28 to the point given (p. 324) | Simulated | ✅ |
| G31 | Skip: feed until a signal comes (p. 324) | Drawn to the programmed end, without cutting, and the straight way back out of it is no contact, with a message. The tip may touch what it comes to; the shank and the holder are checked against the stock, the fixture and the chuck: an error before the tip can have touched the stock, a warning after it. #5061–#5063 are that end, as if no signal came, with a warning; an alarm (#3000) or a jump that depends on them is told as such, and does not end the simulation; an alarm that comes either way does. An IF … GOTO whose way without a signal ends only in an alarm goes the other way, as if the signal had come, and a GOTO whose target comes from the signal goes to that of the programmed end, both with a warning. Without F in its block, or with G41 / G42 on, which Haas does not want: a warning (NGC 2025 p. 338). | ⚠️ |
| G35–G37, G136 | Tool or part measured with a probe (p. 325–329, 374) | Not simulated | ❌ |
| G40–G42 | Cutter compensation (p. 331); a negative offset works as the other side; no program stop or end with it on (p. 200) | Simulated; M00 / M01 / M02 / M30 with compensation on get a warning | ✅ |
| G43 / G44 / G49 | Tool length (p. 331; 2025 edition p. 346, 353): H0 and M30 cancel it too; H should be the number of the tool, with Setting 15 on alarm 332 otherwise (p. 209, 475); from NGC 100.21.000.1100 the length changes with the tool by itself | Path shown at the programmed tip; a warning for a tool that comes down without a length or with another H than its number; the lengths of the control are not known | ⚠️ |
| G47 | Text engraving: P0 with the text in brackets, P1 serial number (#599), P2 date and time, P32–P126 one character; X Y start, I angle, J height, Z depth, R return plane, E plunge feed (p. 347–353 of the 2025 manual) | Simulated with plain letters of the same height: those of the control are not in the manual, so the width of the text is not exact, with a note; the date is drawn as zeros | ⚠️ |
| G50 / G51 | Scaling off / on (p. 337–338) | Simulated | ✅ |
| G52 | Shift added to all work offsets, with Setting 33 FANUC or HAAS; G52 X0 / Y0 / Z0 cancels that axis; a G92 sets it to zero (p. 343, 453) | Simulated; G92 sets it to zero | ✅ |
| G53 | Machine coordinates, this block (p. 343) | Z as a move home, A counted from the zero of the table, X / Y left out | ⚠️ |
| G54–G59 | Work offsets (p. 343) | Simulated | ✅ |
| G60 | Uni-directional positioning, this block: past the point by Setting 35 and back from the positive side (p. 344, 454) | Ends at the point; going past and back is not drawn (a note) | ⚠️ |
| G61 / G64 | Exact stop mode / off (p. 344) | Accepted | ✅ |
| G65 | Macro call (p. 344); I, J and K more than once are sets for #4–#6, #7–#9 … #31–#33 (alternate addressing, Haas macro manual). With L the arguments are given for the first repetition only, and the local variables go on with what they have (NGC 2025 p. 273) | Simulated | ✅ |
| G66 / G67 | Macro after every block that moves / off (2025 manual p. 361) | Simulated | ✅ |
| G68 / G69 | Rotation (p. 345) | Simulated | ✅ |
| G70 / G71 | Bolt hole circle / arc around the current position, with the active drilling cycle (p. 349–350) | Simulated | ✅ |
| G72 | Holes along a line: I spacing, J angle, L holes, with the active drilling cycle (p. 350–351) | Simulated; the first hole is at the current position (figure F7.19 of the 2025 manual), so the cycle's own block needs L0 or that hole is drilled twice | ✅ |
| G73 | High-speed peck: I / J / K pecks; Q with K back to R each time K is drilled; Q alone all pecks equal; between pecks Z backs off by Setting 22 (p. 351–352, 451) | Simulated; the back-off between pecks is fixed (0.5 mm), not Setting 22 | ⚠️ |
| G74 | Reverse tap (p. 353) | Simulated | ✅ |
| G76 | Fine boring; Q or I / J shift before retracting (p. 353) | Simulated, the shift not shown | ⚠️ |
| G77 | Back bore (p. 355) | Simulated (as Fanuc G87) | ✅ |
| G80–G86, G89 | Canned cycles (G83: Q, or I / J / K — not both); P of G82 and G89 is a pause at the bottom (p. 357–366) | Simulated, the pause in the time; G83 feeds again from 0.5 mm above the last depth, not Setting 22. With G41 / G42 on, the holes are where they are programmed, as on Fanuc: an assumption, with a note | ✅ |
| G87, G88 | Boring with a retract by hand; not in the 2025 list any more | Read as Fanuc's G87 / G88 | ❔ |
| G90 / G91 | Absolute / incremental (p. 367) | Simulated | ✅ |
| G92 | Work coordinate shift (p. 367) | Simulated | ✅ |
| G93 / G94 / G95 | Inverse time / per minute / per revolution; G93 needs F in every cutting block (p. 368; 2025 manual 7.1.50) | Simulated: G95 times the spindle speed S, G93 from each move's length. A cutting block in G93 without F is an error | ✅ |
| G98 / G99 | Cycle return level (p. 369–370) | Simulated | ✅ |
| G100 / G101 | Mirror off / on (p. 371) | Simulated; together with G68 the whole figure is mirrored, so it turns the other way, as on Fanuc (an assumption, with a note) | ✅ |
| G103 | Limit block buffering (p. 372) | Accepted | ✅ |
| G107 | Cylindrical mapping: Y runs round a cylinder about A, of radius R or diameter Q; G107 alone ends it (p. 391–392 of the 2025 manual) | Simulated for Y about A. The direction is an assumption, with a warning: the drawing is not mirrored on the part. With X or Z, or about B or C: an error, the moves are shown flat | ✅ |
| G110–G129 | Work offsets #7–#26 (p. 374) | Simulated (= G154 P1–P20) | ✅ |
| G141 | 3D+ cutter compensation, with I J K the direction to the part (p. 376) | Not simulated: drawn on the programmed path | ❌ |
| G143 | Tool length for 5 axes (p. 379) | Not simulated: X, Y, Z are drawn as programmed | ❌ |
| G150 | General pocket: the closed outline is a subprogram (P, at most 40 moves): N of this program first, then O, otherwise alarm 314; no macro variables in it (Haas's page on G150); started from inside; Q depth of each pass from the R plane, I or J step between strokes, K left for a finishing pass at the final depth, G41 / G42 with D (p. 381) | Simulated, with islands traced in the same outline; at each depth the outline first, then the strokes; the way between the strokes is an assumption (the finished pocket is the same). A macro variable in the outline gets a warning | ✅ |
| G154 | Work offsets P1–P99 (p. 388) | Simulated | ✅ |
| G156 | Broaching cycle (p. 390) | Not simulated | ❌ |
| G167 | Changes a setting of the control: P which, Q its value (2025 manual p. 412) | Not simulated: the settings are not known here | ❌ |
| G174 / G184 | Rigid tapping at an angle to the Z axis, left / right (p. 394) | Not simulated | ❌ |
| G187 | Smoothness (p. 395) | Accepted | ✅ |
| G234 | Tool centre point control for 5 axes: X, Y, Z are the tip on the part, whose coordinates turn with the table. H in its block; G49, G43 and G44 end it. The tip is not held on rapids that turn an axis, and not together with G254 (2025 manual p. 414–419) | Simulated, as G43.4 on [Fanuc](fanuc-mill.md); a rapid that turns an axis gets a warning | ✅ |
| G253 | Turns the spindle at right angles to the plane of G268 (2025 manual p. 419) | Simulated; of the two ways to stand the one nearer to where the axes are is taken, as on Fanuc (an assumption: the manual does not say which) | ⚠️ |
| G254 / G255 | Dynamic work offset on / off: the zero goes round with the part, X, Y and Z stay along the axes of the machine; for work with the rotary axes standing still (2025 manual p. 419–423) | Simulated: where the tool is on the part does not depend on the place of the rotary axes | ✅ |
| G266 | Rapid of one axis to a machine position at a part of the speed: P which axis, I where, E per cent (2025 manual p. 424) | Not simulated | ❌ |
| G268 / G269 | Tilted plane on / off: origin X Y Z, angles I J K about X, Y, Z in the order Q (123 when left out); without angles the plane the spindle stands square on (2025 manual p. 424–427) | Simulated: moves, arcs and cycles are drawn on the part. A cut with the tool not square to the plane is an error in programs with rotary axes | ✅ |
| G280 / G281 | Safe run off / on (2025 manual p. 426) | Nothing to show | ✅ |

## Rotary table (A)

| Item | On the control | CutSight | Status |
|---|---|---|---|
| A | Turns the table to an angle, at rapid or together with X, Y and Z at feed; the angle is not limited to one turn (±99999.999°, Haas service notes on rotary axes), so A720. is two turns from A0. | Simulated, indexed and turning: the part stands still and the tool goes round it. The axis is along X at Y0 Z0 of G54, or where `(CUTSIGHT ROTARY Y0 Z-25)` says, with a message when it is assumed | ⚠️ |
| Direction of A | The right hand with its thumb along X+: the fingers show where the tool goes for a positive A, and the table turns the other way (Rotary Tables Operator's Manual, 2.6, p. 9–10). So A90. brings the front of the part (−Y) up. The same page says that the movement of the table can be another one, depending on the equipment | As the manual; `REVERSED` in the comment turns it round | ✅ |
| F with A | The feed is that of the tool on the part, reckoned with the diameter of Setting 34; with G93 the time of the move | The real distance from the axis is taken, not Setting 34, with a message; G93 exactly | ⚠️ |
| G10 L2 / L20 with A | Zero of A in a work offset | Simulated: the difference to the A of G54 counts | 🔸 |
| G52 / G92 with A | Shift of the zero of A for all work offsets; G92 gives the table's place the angle A and ends a G52 A (2025 manual p. 358, 385) | Simulated | ✅ |
| M10 / M11 | Brake of the table on / off | Accepted | 🔸 |
| B, C, A with C | Two rotary axes, as on a UMC (B and C) or with a trunnion (A and C), or one that is not A | Simulated for A or B with C: `(CUTSIGHT AXES B TABLE X0 Z-50 C TABLE X0 Y0)` says where they are. Without it two tables through the zero of G54 are assumed, C on the one that tilts, with a note; cuts in the coordinates of the machine (without G234, G254 or G268) depend on it and get a warning. A and B together are not simulated | ⚠️ |

## Cutter compensation (p. 199–200)

| Item | On the control | CutSight | Status |
|---|---|---|---|
| Outside corners | Setting 58: Fanuc – a sharp corner up to 270°, a linear extra move over 270°; Yasnac – an arc | Option in the machine setup: straight (Fanuc) or arc | ✅ |
| D value | Radius or diameter by Setting 40 (Tool Offset Measure, p. 455); with diameter the shift is half of it | Option in the machine setup (Setting 40 DIAMETER): G10 L12 / L13 R halved; radius otherwise | ✅ |
| Plane | X-Y only (G17) | Warning for G41 / G42 in G18 / G19 | ✅ |

## M codes (p. 409–)

| Code | On the control | CutSight | Status |
|---|---|---|---|
| M00 / M01 / M02 / M30 | Stops and end (p. 412–418) | Simulated | ✅ |
| M03–M05, M06, M07–M09, M19 | Spindle, tool change, coolant, spindle at an angle (p. 413–415; 2025 manual p. 436–439) | Accepted / simulated; a cut with the spindle stopped, or after a tool change without a new Z, gets a warning | ✅ |
| M10–M13 | Brakes of the 4th and 5th axis on / off (2025 manual p. 439) | Nothing to show | ✅ |
| M16 | Tool change, the same as M06 (2025 manual p. 439) | Simulated as M06 | ✅ |
| M21–M25, M29, M51–M55, M61–M65, M59, M69 | Outputs of the machine: what is connected to them is the shop's own (2025 manual p. 440–446) | A note: what they switch is not known | ✅ |
| M31, M33–M35, M73, M74, M83, M84, M116, M117, M158–M163, M183, M184 | Chips, coolant nozzle, air, mist (2025 manual p. 442–461) | Nothing to show | ✅ |
| M36, M48, M50 | Pallets: part ready, check, change (2025 manual p. 443–445) | Nothing to show: the program is drawn for the part that is there | ✅ |
| M39 | Turns the tool magazine without a tool change; for service (2025 manual p. 444) | Not simulated | ❌ |
| M41, M42, M138, M139 | Gear, spindle speed that varies (2025 manual p. 444, 458) | Nothing to show | ✅ |
| M46 | Jump to block P if pallet Q is loaded (p. 420) | Not simulated: the program goes on with the next block | ❌ |
| M70, M71, M90, M91 | Clamps closed / open, watched (2025 manual p. 447, 450) | Nothing to show | ✅ |
| M75, M78, M79, M104, M105 | Probe: first point, alarm with or without a signal, arm out / in (2025 manual p. 448, 454) | Nothing to show | ✅ |
| M80, M81, M95, M130, M131, M180, M181 | Doors, sleep, pictures (2025 manual p. 448–461) | Nothing to show | ✅ |
| M82, M86 | Lets the tool go / holds it; for service (2025 manual p. 448) | Not simulated: the tool stays in the spindle | ❌ |
| M88 / M89 | Through-spindle coolant on / off; the spindle is stopped first and does not start again by itself after M89 (2025 manual p. 449) | Accepted | ✅ |
| M96 | Jump to block P if an input is off (p. 426) | Not simulated: the program goes on with the next block | ❌ |
| M97 | Local subprogram (P = N number, L repeats) (p. 427) | Simulated | ✅ |
| M98 | Subprogram (P = O number, 5 digits too) (p. 428) | Simulated | ✅ |
| M99 | Return, or loop; M99 P back to N…, in the main program on at N (p. 429) | Simulated; M99 that would repeat the main program without an end ends the simulation | ✅ |
| M109 | Question to the operator, the answer goes into a variable (2025 manual p. 454) | Not simulated: the variable stays empty | ❌ |
| M199 | Part or pallet load, or end of the program (2025 manual p. 462) | Simulated as the end, as M30 | ✅ |
| M300 | Sequence of a robot or loader (2025 manual p. 462) | Not simulated | ❌ |

## Other rules

| Item | On the control | CutSight | Status |
|---|---|---|---|
| Spaces inside a number (`Y- 5`, `X1 0.5`) | The manual does not say it | Read as on Fanuc, as if the spaces were not there, with a message; a warning on each line with a space between the digits, for a letter may be missing there | ❔ |
| I, J and K as places (absolute arc centres) | Not on this control: they are distances from the start of the arc (G02 / G03) | A message when the arcs of a program fit only so; drawn so with `(CUTSIGHT CENTRES ABSOLUTE)`, with a warning that this control does not | ✅ |
| Optional block skip: / | With the switch on the control leaves out what follows the slash in its line, also in the middle of it (2025 manual) | Run as with the switch off, with a note | ✅ |
