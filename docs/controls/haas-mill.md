# Haas mills (NGC control)

Source: Haas Mill Operator's Manual, Next Generation Control, 96-8210 rev. U, December 2024 (haascnc.com):
G-code list p. 298–302, G-code descriptions p. 308–407, cutter compensation p. 199–200, canned cycles
p. 209–211, M-code list p. 409–411, settings p. 439–. Haas follows Fanuc in most of what is not listed here;
see [fanuc-mill.md](fanuc-mill.md). Rows marked 🔸 are known only from how programs are written.

## G codes

| Code | On the control | CutSight | Status |
|---|---|---|---|
| G00 | Rapid; generally not a single straight line: each axis goes at its own highest speed (2025 manual p. 322). Setting 335 can make it a straight line (p. 517) | Simulated: with corners when Machines says so, as the Haas templates do; otherwise a straight line, and the way with corners is checked too. Without acceleration | ✅ |
| G01–G03 | Linear, arcs (p. 308–) | Simulated | ✅ |
| ,C / ,R at the end of a G01 block | Chamfer / corner round to the next move: ,C is the distance from the corner to each end of the chamfer, ,R the radius of a tangent arc; between two G01 blocks (Haas mill programming workbook) | Simulated in G17; a chamfer next to an arc stays sharp, with a message | ✅ |
| G04 | Dwell: P with a point in seconds, without a point in ms (p. 318) | Simulated | ✅ |
| G09 | Exact stop, this block (p. 318) | Accepted | ✅ |
| G10 | Set offsets: L2 / L20 work, L12 / L13 diameter or radius by Setting 40 (p. 319) | L2 / L20 work offsets; L12 / L13 as a radius, or a diameter when chosen in the setup (Setting 40) | ✅ |
| G12 / G13 | Circular pocket CW / CCW from its centre: I first (or only) radius, K finished radius, Q step, L passes with G91 Z, D tool radius (p. 320) | Simulated, with the tool radius taken off as the control does and the circles joined with tangent half circles that start at 3 o'clock (figure F7.7 of the 2025 manual) | ✅ |
| G17–G19 | Plane (p. 323); cutter compensation in G17 only (p. 200) | Simulated; G41 / G42 in G18 / G19 gets a warning (the control stops) | ✅ |
| G20 / G21 | Inch / mm (p. 323) | Simulated | ✅ |
| G28 | Return to machine zero (p. 323) | Z as a move home, A back to its zero, X / Y left out | ⚠️ |
| G29 | Return from the reference point (p. 324) | Not simulated | ❌ |
| G31, G35–G37, G136 | Skip, probing (p. 324–329, 374) | Not simulated | ❌ |
| G40–G42 | Cutter compensation (p. 331); a negative offset works as the other side; no program stop or end with it on (p. 200) | Simulated; M00 / M01 / M02 / M30 with compensation on get a warning | ✅ |
| G43 / G44 / G49 | Tool length (p. 331; 2025 edition p. 346, 353): H0 and M30 cancel it too; H should be the number of the tool, with Setting 15 on alarm 332 otherwise (p. 209, 475); from NGC 100.21.000.1100 the length changes with the tool by itself | Path shown at the programmed tip; a warning for a tool that comes down without a length or with another H than its number; the lengths of the control are not known | ⚠️ |
| G47 | Text engraving (p. 332) | Left out with a message | ❌ |
| G50 / G51 | Scaling (p. 337–338) | Simulated | ✅ |
| G52 | Shift added to all work offsets, with Setting 33 FANUC or HAAS; G52 X0 / Y0 / Z0 cancels that axis; a G92 sets it to zero (p. 343, 453) | Simulated; G92 sets it to zero | ✅ |
| G53 | Machine coordinates, this block (p. 343) | Z as a move home, A counted from the zero of the table, X / Y left out | ⚠️ |
| G54–G59 | Work offsets (p. 343) | Simulated | ✅ |
| G60 | Uni-directional positioning, this block: past the point by Setting 35 and back from the positive side (p. 344, 454) | Ends at the point; going past and back is not drawn (a note) | ⚠️ |
| G61 / G64 | Exact stop mode / off (p. 344) | Accepted | ✅ |
| G65 | Macro call (p. 344) | Simulated | ✅ |
| G68 / G69 | Rotation (p. 345) | Simulated | ✅ |
| G70 / G71 | Bolt hole circle / arc around the current position, with the active drilling cycle (p. 349–350) | Simulated | ✅ |
| G72 | Holes along a line: I spacing, J angle, L holes, with the active drilling cycle (p. 350–351) | Simulated; the first hole is at the current position (figure F7.19 of the 2025 manual), so the cycle's own block needs L0 or that hole is drilled twice | ✅ |
| G73 | High-speed peck: I / J / K pecks; Q with K back to R each time K is drilled; Q alone all pecks equal; between pecks Z backs off by Setting 22 (p. 351–352, 451) | Simulated; the back-off between pecks is fixed (0.5 mm), not Setting 22 | ⚠️ |
| G74 | Reverse tap (p. 353) | Simulated | ✅ |
| G76 | Fine boring; Q or I / J shift before retracting (p. 353) | Simulated, the shift not shown | ⚠️ |
| G77 | Back bore (p. 355) | Simulated (as Fanuc G87) | ✅ |
| G80–G89 | Canned cycles (G83: Q, or I / J / K — not both) (p. 357–366) | Simulated | ✅ |
| G90 / G91 | Absolute / incremental (p. 367) | Simulated | ✅ |
| G92 | Work coordinate shift (p. 367) | Simulated | ✅ |
| G93 / G94 / G95 | Inverse time / per minute / per revolution (p. 368) | Simulated: G95 times the spindle speed S, G93 from each move's length | ✅ |
| G98 / G99 | Cycle return level (p. 369–370) | Simulated | ✅ |
| G100 / G101 | Mirror off / on (p. 371) | Simulated; together with G68 the whole figure is mirrored, so it turns the other way, as on Fanuc (an assumption, with a note) | ✅ |
| G103 | Limit block buffering (p. 372) | Accepted | ✅ |
| G107 | Cylindrical mapping (p. 373) | Not simulated | ❌ |
| G110–G129 | Work offsets #7–#26 (p. 374) | Simulated (= G154 P1–P20) | ✅ |
| G141 / G143 | 3D+ compensation, 5-axis length (p. 376, 379) | Not simulated | ❌ |
| G150 | General pocket: the closed outline is a subprogram (P, at most 40 moves), started from inside; Q depth of each pass from the R plane, I or J step between strokes, K left for a finishing pass at the final depth, G41 / G42 with D (p. 381) | Simulated, with islands traced in the same outline; at each depth the outline first, then the strokes; the way between the strokes is an assumption (the finished pocket is the same) | ✅ |
| G154 | Work offsets P1–P99 (p. 388) | Simulated | ✅ |
| G156, G174, G184 | Broaching, non-vertical tapping (p. 390, 394) | Not simulated | ❌ |
| G187 | Smoothness (p. 395) | Accepted | ✅ |
| G234, G253–G269 | 5-axis (p. 395–) | Not simulated | ❌ |

## Rotary table (A)

| Item | On the control | CutSight | Status |
|---|---|---|---|
| A | Turns the table to an angle, at rapid or together with X, Y and Z at feed; the angle is not limited to one turn (±99999.999°, Haas service notes on rotary axes), so A720. is two turns from A0. | Simulated, indexed and turning: the part stands still and the tool goes round it. The axis is along X at Y0 Z0 of G54, or where `(CUTSIGHT ROTARY Y0 Z-25)` says, with a message when it is assumed | ⚠️ |
| Direction of A | The right hand with its thumb along X+: the fingers show where the tool goes for a positive A, and the table turns the other way (Rotary Tables Operator's Manual, 2.6, p. 9–10). So A90. brings the front of the part (−Y) up. The same page says that the movement of the table can be another one, depending on the equipment | As the manual; `REVERSED` in the comment turns it round | ✅ |
| F with A | The feed is that of the tool on the part, reckoned with the diameter of Setting 34; with G93 the time of the move | The real distance from the axis is taken, not Setting 34, with a message; G93 exactly | ⚠️ |
| G10 L2 / L20 with A | Zero of A in a work offset | Simulated: the difference to the A of G54 counts | 🔸 |
| G52 / G92 with A | Shift of the zero of A | Not simulated, with a message | ❌ |
| M10 / M11 | Brake of the table on / off | Accepted | 🔸 |
| B, C | A second or another rotary axis | Not simulated, with a message | ❌ |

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
| M03–M05, M06, M08 / M09, M19 | Spindle, tool change, coolant, orient (p. 413–415) | Accepted / simulated; a cut with the spindle stopped, or after a tool change without a new Z, gets a warning | ✅ |
| M46 | Jump to line (Q n P m) (p. 420) | Not simulated | ❌ |
| M88 / M89 | Through-spindle coolant on / off (p. 425) | Accepted | ✅ |
| M96 | Jump if no input (p. 426) | Not simulated | ❌ |
| M97 | Local subprogram (P = N number, L repeats) (p. 427) | Simulated | ✅ |
| M98 | Subprogram (P = O number, 5 digits too) (p. 428) | Simulated | ✅ |
| M99 | Return, or loop; M99 P back to N… (p. 429) | Simulated | ✅ |
