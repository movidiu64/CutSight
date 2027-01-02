# Fanuc 0i-F / 31i-B – milling

Sources: FANUC Series 0i-F Operator's Manual for Machining Center System, B-64604EN-2/01 (2014), with
the 30i/31i/32i/35i-B volume B-64484EN-2/08 (2021) for comparison; page numbers are those of B-64604EN-2.
The common volume, FANUC Series 0i-F Operator's Manual Common to Lathe System / Machining Center System,
B-64604EN/01, is cited by section ("common §8.3"); sections of the machining center volume read in December 2026
are cited the same way ("§6.11"). The list of the codes is table 2 (a) of both volumes (B-64604EN-2 p. 13–15, B-64484EN-2/05 p. 11–14), so a code that is in
no row here does not exist on the control: it is an error in the program, and its block is left out. The builder of a machine can
give G numbers to macros of its own; the message says so. The rest is general knowledge and the review of December 2026. Rows marked 🔸
are known only from how programs are written. Alarm numbers and limits for the 0i-F
come from the alarm list and control files of [cnc-simulator](https://github.com/ismael-figueiredo/cnc-simulator)
(GPL-3.0, built from Romi D-line manuals for the 0i-MF), not from a Fanuc manual.

| Alarm | Text | Where CutSight reports it |
|---|---|---|
| PS0007 | ILLEGAL USE OF DECIMAL POINT | `G04 P1.5` with Fanuc chosen (not chosen, P with a point is read as seconds, as Haas does), and a G51 factor with a point; a point on D, H, L, M, N, O, S, T is an alarm on Fanuc too, not checked |
| PS0033 | NO INTERSECTION AT G41/G42 (p. 234) | Offset moves that do not meet at a corner |
| PS0034 | ONLY G00/G01 ALLOWED IN ST-UP /EXT BLK (p. 203, 218) | G41 / G42 started or G40 given on an arc |
| PS0037 | CAN NOT CHANGE PLANE IN G41/G42 (p. 203) | G17 / G18 / G19 with G41 / G42 on |
| PS0041 | INTERFERENCE IN CRC (p. 235) | The tool does not fit (a move would run backwards) |
| PS0045 | ADDRESS Q NOT FOUND (G73/G83) | G73 / G83 without Q |

Limits on the 0i-F (common §13.3, §16): subprogram calls nest 15 levels, macro calls included, and macro calls
(G65 / G66) 5 of them (PS0077); brackets 5 deep (PS0118); WHILE uses DO1–DO3, nested up to 3. CutSight allows
the 15 levels.

## G codes

| Code | On the control | CutSight | Status |
|---|---|---|---|
| G00 | Rapid: a straight line, or each axis at its own speed, by parameter No. 1401 bit 1 (common p. 38) | Simulated: with corners when Machines says so; otherwise a straight line, and the way with corners is checked too. Without acceleration | ✅ |
| G01 | Straight line at feed (common p. 39) | Simulated | ✅ |
| G02 / G03 | Arcs and helices: I J K from the start point, or R (negative for more than 180°) (common p. 41–47) | Simulated | ✅ |
| G02.1, G02.2, G02.3, G02.4, G03.1, G03.2, G03.3, G03.4 | Circular threading, involutes, exponential curves, arcs in space (30i) | Not simulated | ❌ |
| G04 | Dwell: P in ms, X in seconds (common p. 90) | Simulated | ✅ |
| G04.1, G05.4, G08, G09, G61, G62, G63, G64 | How exactly the machine keeps to the path: look-ahead, exact stop, slower in corners, tapping mode (common p. 83–85) | Nothing to show: the path is the same | ✅ |
| G05 | High-speed machining, high-speed program | Nothing to show for the look-ahead (P10000 / P0); a program of its own is not run | ⚠️ |
| G05.1 | AI contour control, nano smoothing; X0 Y0 Z0 in its block name axes and are no move (p. 19) | Accepted | ✅ |
| G06.2 | NURBS curve (30i) | Not simulated | ❌ |
| G07, G07.1, G107 | Hypothetical axis, cylindrical interpolation (common p. 48) | Not simulated | ❌ |
| G10 | Set offsets: L12 / L13 geometry and wear of D, memory C (p. 271); L2 P0 external, P1–P6 G54–G59; L20 P G54.1 P; G91 adds (common §7.2) | Simulated; an offset changed between two cuts draws the second one where the new offset puts it, and a new A, B or C turns the table. Other forms (without L or P) are left out with a warning | ✅ |
| G10.6, G10.9 | Tool retract and recover; diameter or radius of an axis | Not simulated | ❌ |
| G11 | End of the data input of G10 L50 / L52 | Accepted | ✅ |
| G12.1 / G13.1, G112 / G113 | Polar coordinate interpolation (30i) | Not simulated | ❌ |
| G12.4, G13.4 | Grooves by a circling tool (30i) | Not simulated | ❌ |
| G15 / G16 | Polar coordinates: radius and angle modal, 0 after G16 and after a plane change; a radius with G90 from the program zero, with G91 from the current position; an angle with G91 added to the last one (parameter PCC = 0, p. 33–36) | Simulated | ✅ |
| G17 / G18 / G19 | Planes XY, ZX, YZ (common p. 118) | Simulated | ✅ |
| G17.1 | Plane conversion (30i) | Not simulated | ❌ |
| G20 / G21, G70 / G71 | Inch / mm, in a block of their own (G17–G19, G90, G91 may join), at the start; must not be switched during a program (common p. 122) | Simulated; a switch after moves or a G20 / G21 block with moves or other codes gets a warning. G70 / G71 only with the numbers of table 2 (a): read as the bolt patterns of Haas when no control is chosen | ✅ |
| G22 / G23 | Limits of the travel: X Y Z and I J K are the corners of a box, no move | Accepted; the box is not checked | ✅ |
| G25 / G26 | Watching the spindle speed off / on | Accepted | ✅ |
| G27 | Rapid to the point given, which must be the reference point, else alarm PS0092 (common p. 95–97) | The rapid is drawn; whether the reference point is there is not known (a note) | ✅ |
| G28, G30 | To the reference position (parameters No. 1240–1243) through the point given (common p. 92–) | Z as a move home, A of a rotary table to its zero, X / Y left out (the reference position is the machine's) | ⚠️ |
| G28.2, G30.1, G30.2 | The same without the check at the end, or to a floating position (common p. 95) | As G28 / G30 | ⚠️ |
| G29 | From the reference position through the point of the last G28 to the point given (common p. 94) | Simulated | ✅ |
| G31, G31.8 | Feed until a signal comes (common p. 64) | Drawn to the programmed end, without cutting, and the straight way back out of it is no contact, with a message. The tip may touch what it comes to; the shank and the holder are checked against the stock, the fixture and the chuck: an error before the tip can have touched the stock, a warning after it. #5061–#5063 are that end, as if no signal came, with a warning; an alarm (#3000) or a jump that depends on them is told as such, and does not end the simulation; an alarm that comes either way does. An IF … GOTO whose way without a signal ends only in an alarm goes the other way, as if the signal had come, and a GOTO whose target comes from the signal goes to that of the programmed end, both with a warning. With G41 / G42 on: an error (alarm PS0035, common 4.6). | ⚠️ |
| G33 | Threading at the lead F: straight, with the spindle at one speed (p. 18) | Simulated, feed = F × S | ✅ |
| G34, G35, G36 | Threading with a lead that changes, on an arc (30i) | Not simulated | ❌ |
| G37 | Tool length measured automatically (p. 140) | Not simulated | ❌ |
| G38 | A move that keeps the vector of the compensation (p. 213) | The move is drawn with the usual vector, with a message | ❌ |
| G39 | An arc round a corner with G41 / G42 (p. 214) | Not simulated: the corner is drawn as chosen in the machine setup | ❌ |
| G40 / G41 / G42 | Cutter compensation off, left, right. Start-up and cancel: type A by default (No. 5003 SUP = SUV = 0): the vector at right angles to the next / previous block; on G00 / G01 only (p. 218–221). I, J, K in the block of G40 are the direction in which the tool leaves | Simulated (type A); I, J, K with G40 and a new plane in its block get a warning | ✅ |
| G40.1 / G41.1 / G42.1 | A rotary axis keeps the tool at right angles to the path (p. 231) | The path is drawn, the turning of the tool is not simulated | ❌ |
| G41.2–G41.6, G42.2, G42.4–G42.6 | Compensation in space, for 5 axes (30i) | Not simulated: drawn on the programmed path | ❌ |
| G43 / G44, G49 | Tool length + / −, off (p. 127) | Path at the programmed tip; a warning for a tool that comes down without a length or with the H of another tool; the lengths of the control are not known | ⚠️ |
| G43.1, G43.3 | Tool length along a tilted tool, for 5 axes (30i) | Not simulated: the moves in X, Y, Z are drawn as programmed | ❌ |
| G43.4 | Tool centre point control: X, Y, Z are the tip on the part, whose coordinates turn with the table; A, B, C the angles at the end of the block; F the speed on the part. The move of its own block is made with the tool length alone. G49 ends it (30i, B-64484EN/05, 22.1, p. 746–793) | Simulated. The coordinates are taken as those of the part with the tables at 0 (19696#5 = 0, 19754#5 = 1), with a note when it starts at other angles. How far an axis turns is taken as written, with a warning over 180° in one cutting move | ✅ |
| G43.5 | The same with the direction of the tool as I J K, seen from the part (type 2, p. 752) | Simulated, with the choice of the angles as for G53.1; Q (an inclination) is left out, an arc needs R | ✅ |
| G43.7, G44.1, G44.9, G49.9 | Offsets of a turret, of a spindle unit | Not simulated | ❌ |
| G45–G48 | The move is longer / shorter by the offset D, or by twice the offset (p. 143–147) | Simulated for straight moves; on an arc they are left out with a warning | ⚠️ |
| G50 / G51 | Scaling off / on: P (or I / J / K) without a point in 0.001 or 0.00001 steps (No. 5400 SCR), the centre the position when left out (§6.11) | Simulated: P from 10 to 99999 in 0.001, from 100000 in 0.00001, with a note; a point gets a warning | ✅ |
| G50.1 / G51.1 | Mirror off / on: G02 / G03, G41 / G42 and rotation swap, before scaling and rotation and cancelled after them (common §15.1) | Simulated; a mirror inside scaling / rotation gets a warning | ✅ |
| G50.2, G51.2, G50.4–G50.6, G51.4–G51.6 | Polygon turning, axes that move together | Not simulated | ❌ |
| G52 | A local system in all of G54–G59, G52 IP0 cancels, and so does G92 for the axes that it names (common §7.3) | Simulated | ✅ |
| G53 | Machine coordinates, this block (common p. 101) | Z as a move home, X / Y left out | ⚠️ |
| G53.1 | Turns the rotary axes until the tool stands square on the tilted plane; the slides stand still. Of the two ways the one with the smaller turn of the axis that carries the other, then of the other (B-64484EN/05, 22.6.3) | Simulated in programs with B or C, or with tool centre point control, or with the `AXES` comment; in others the tool is drawn tilted and how the axes turn is not known | ✅ |
| G53.6 | The same with the tip staying on its place of the part, or a point R above it; X Y Z are where the tip ends (22.6.3.2, p. 905–909) | Simulated | ✅ |
| G54–G59, G54.1 | Work offsets, G54 P = G54.1 P (common p. 104–112) | Simulated; a P beside G54 belongs to a cycle, a call or another code of the block that takes one | ✅ |
| G54.2 | The offset of the part turns with the rotary table (30i) | Not simulated | ❌ |
| G54.4 | Workpiece setting error compensation | P0 accepted; P1… not simulated, with a message | ❌ |
| G60 | Single direction positioning: past the point and back (p. 16) | Ends at the point; going past and back is not drawn (a note) | ⚠️ |
| G65 | Macro call: argument specification I (A #1 … Z #26, without G, L, N, O, P) or II (I, J, K up to ten times, #4–#33); without a point an argument is in the least input increment of its address (common §16) | Simulated, with the increments in standard notation. I, J or K more than once: specification II, with a note, because bit 7 of parameter 6008 can switch it off | ✅ |
| G66 / G67 | Macro after every block that moves / off (common p. 328) | Simulated | ✅ |
| G66.1 | Macro in place of every block that follows (common p. 331) | Not simulated: the blocks after it are drawn as they are written | ❌ |
| G68 / G69 | Rotation: R in G91 added (RIN), the centre the position when left out, no plane change under G68; under G51 the centre is scaled too (§6.12) | Simulated; a plane change under G68 gets a warning | ✅ |
| G68.2 | Tilted working plane: origin X Y Z and Euler angles I J K; P1 angles about X, Y, Z in the order Q; P2 three points Q1–Q3, a shift Q0 and a turn R; P3 the directions of X (Q1) and Z (Q2); P4 projected angles (B-64484EN/05, 22.6.1, p. 854–874) | Simulated: moves, arcs, compensation and cycles are drawn on the part, G69 ends it. The stock is cut from the tilted side. A cut with the tool not square to the plane is an error in programs with rotary axes | ✅ |
| G68.3 | The plane the tool stands square on, with the origin X Y Z or where the tool is, turned by R; P1 with the axes of the head (22.6.1.7, p. 875–883) | Simulated, with the X of the plane at right angles to the Z of the machine (12321 and 19697 for a tool along Z), and a note that says so | ⚠️ |
| G68.4 | A tilted plane counted from the one in force, written as G68.2 (22.6.2.2, p. 886) | Simulated | ✅ |
| G70.7, G71.7, G72.7, G73.7, G74.7, G75.7, G76.7 | The turning cycles on a mill that turns (30i) | Not simulated | ❌ |
| G72.1 / G72.2 | A subprogram repeated round a centre / along a line (p. 120–123) | Not simulated | ❌ |
| G73, G83 | Pecking by Q; G73 goes back by d of No. 5114 (p. 42, 51) | Simulated; d is 0.5 mm | ⚠️ |
| G74, G84 | Tapping, left / right (p. 44, 57, 75) | Simulated | ✅ |
| G84.2 / G84.3 | Rigid tapping, right / left, in the format of series 10/11 | As G84 / G74 | ✅ |
| G76, G87 | Fine boring, back boring: the oriented spindle steps aside by Q (p. 46, 65) | Simulated, the step aside is not shown | ⚠️ |
| G75, G77, G78, G79, G160, G161 | Grinding (p. 94–109) | Not simulated | ❌ |
| G80, G81, G82, G85, G86, G89 | Drilling and boring cycles (p. 48–70); K repeats; P of G82 and G89 is a pause at the bottom. The tool offsets (G41 / G42) are ignored in a cycle (§5) | Simulated, the pause in the time; a note when a cycle stands in G41 / G42 | ✅ |
| G88 | Boring with a retract by hand (p. 67) | Shown as a feed down and a rapid out | ⚠️ |
| G80.4, G80.5, G81.1, G81.4, G81.5 | Electronic gear box, chopping | Not simulated | ❌ |
| G90 / G91 | Absolute / incremental (common p. 120) | Simulated | ✅ |
| G91.1 | Checks how far an incremental move may go | Accepted | ✅ |
| G92 | The position gets the coordinates given and every workpiece system shifts by the same amount (common §7.2). It ends the G52 of its axes (common §7.3) | Simulated | ✅ |
| G92.1 | The workpiece system back to what it is without G92 and G52 (common p. 110) | The shift of G92 is taken off | ✅ |
| G93 / G94 / G95 | Inverse time / per minute / per revolution (common p. 75). G93 needs F in every cutting block, alarm PS1202 (common p. 79) | Simulated; a cutting block in G93 without F is an error | ✅ |
| G93.2 | Rate feed (30i) | Not simulated | ❌ |
| G96, G97 | Constant surface speed on / off: S in m/min, by the X of the tool (common p. 127) | S of G96 is not worked out into a speed, with a message; the path is the same | ⚠️ |
| G96.1–G96.4 | Turning the spindle to an angle, as an axis | Not simulated | ❌ |
| G98 / G99 | Cycles return to the initial level / to R (p. 38) | Simulated | ✅ |

## M codes

Only these are Fanuc's own (common p. 192, 223, 593); every other M code is given by the builder of the machine. The usual ones
are in the second row. One that is not here gets a note once: CutSight does not know what it does.

| Code | On the control | CutSight | Status |
|---|---|---|---|
| M00, M01, M02, M30 | Stop, optional stop, end | Simulated | ✅ |
| M03, M04, M05, M06, M07, M08, M09, M19 | Spindle, tool change, coolant, spindle at an angle, as nearly all builders have them | Simulated; coolant accepted | 🔸 |
| M10, M11 | Brake of a rotary table on / off, on many machines | Nothing to show | 🔸 |
| M29 | Rigid tapping before G84 / G74 (p. 75) | Accepted | ✅ |
| M98 / M99 | Subprogram call P (ttttpppp or P with L) / return, M99 P to block N; in the main program M99 P goes on at N (common p. 223, §13.3). M98 <NAME> and G65 <NAME> call a program by its name (30i) | Simulated; M99 that would repeat the main program without an end ends the simulation | ✅ |
| M198 | Call of a program from outside the memory (common p. 593) | As M98, from a file next to the program | ✅ |

## Other rules

| Item | On the control | CutSight | Status |
|---|---|---|---|
| Numbers without a point | Standard notation (No. 3401 DPI = 0): least input increments, X1000 = 1 mm; calculator type (DPI = 1): X1000 = 1000 mm; with a point always as written; one program may mix both (common §8.3) | Control menu: "Fanuc" as written (calculator type), "Fanuc increments" the standard notation | ✅ |
| Spaces inside a number (`Y- 5`, `X1 0.5`) | Spaces outside comments are taken out when a program is put in, so these are Y-5 and X10.5 (common J.3, p. 1698) | Read so; a warning on each line with a space between the digits, for a letter may be missing there | ✅ |
| I, J and K as places (absolute arc centres) | Not on this control: they are distances from the start of the arc (G02 / G03) | A message when the arcs of a program fit only so; drawn so with `(CUTSIGHT CENTRES ABSOLUTE)`, with a warning that this control does not | ✅ |
| ,C / ,R at the end of a G01, G02 or G03 block | Chamfer / corner round between two lines, two arcs or a line and an arc (p. 89–91) | Simulated in G17 (,R also next to arcs); a chamfer next to an arc, or a corner in G18 / G19, stays sharp with a message | ⚠️ |
| GOTO n | Searched from the block on to the end of the program, then from its start (common p. 313) | Simulated | ✅ |
| A of a rotary table | Turns the part about X, indexed or while it is cut: as on [Haas](haas-mill.md#rotary-table-a), with `(CUTSIGHT ROTARY Y0 Z-25)` for the place of its axis | In F a degree counts as 1 mm, or 1 inch in an inch program; G93 gives the time | 🔸 |
| B, C, A with C | Rotary axes of a mill with five axes, or one that is not a table A; positive as the tool goes round the part with the right hand (ISO 841, and the figures of B-64484EN/05, 22.1) | Simulated for A or B with C, as tables or heads: `(CUTSIGHT AXES A TABLE Y0 Z-50 C TABLE X0 Y0)`. Without the comment two tables through the zero of G54 are assumed, C on the one that tilts, with a note; moves in the coordinates of the machine depend on it and get a warning. A and B together are not simulated | ⚠️ |
| Look-ahead of G41 / G42, interference checks (PS0033 / PS0041) | Direction check: a compensated path whose direction differs by 90° or more from the programmed one is an interference, also when nothing is overcut (a step smaller than the radius); circular angle check on arcs; up to No. 19625 blocks ahead; CAV (No. 19607) avoids instead of stopping (§6.7.6) | Each move's direction against its offset (an error); a reversal of a hair from CAM rounding is joined as tangent with a warning; with straight corners a step smaller than the radius has no alarm (p. 252). Blocks further apart: a warning where two sides leave less room than the tool needs | ⚠️ |
| Outside corners | Linear or circular connection of the vectors, bit 2 (CCC) of No. 19607 (p. 217); the linear type: intersection at an obtuse angle, extra vectors at an acute one (p. 221–) | Option in the machine setup: straight or arc | ✅ |
| Order of mirror, scaling, rotation | Mirror, then scaling, then rotation (common §15.1) | Simulated in that order | ✅ |
| Optional block skip: /, /1 to /9 | At the head of a block, also several of them (/1 /3 N123), the block is left out with the switch on; further on, what stands between the slash and the end of the block. In [ ] it is a division (common p. 221–223) | Run as with the switches off, with a note | ✅ |
| Names of programs: <NAME> | Up to 32 letters, digits, _ and . in place of O and a number (30i, B-64484EN/05, 12.2) | Read, in the file or as NAME.nc beside it; a name with - or + gets a note | ✅ |
| POPEN, PCLOS, BPRNT[ ], DPRNT[ ] | Write values to a file or a printer (common §16.11) | Accepted: nothing moves | ✅ |
| DO m without WHILE | Goes round without an end until a GOTO leaves it (common §16) | Simulated; a loop that nothing leaves ends the simulation with a warning | ✅ |
| WHILE / IF / GOTO, #1–#33, #100–#999 | Macro statements, local and common variables (common §16) | Simulated | ✅ |
| System variables #4001–#4120, #5001–#5043, #5221…, #7001… | Modal codes, positions, work offsets (common p. 252) | Partly simulated; others vacant with a message | ⚠️ |
| Two codes of one group in a block | The last one counts (G code list, note 4) | A warning; the last one counts | ✅ |
