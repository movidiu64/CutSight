# Fanuc 0i-F / 31i-B – milling

Sources: FANUC Series 0i-F Operator's Manual for Machining Center System, B-64604EN-2/01 (2014), with
the 30i/31i/32i/35i-B volume B-64484EN-2/08 (2021) for comparison; page numbers are those of B-64604EN-2.
The common volume, FANUC Series 0i-F Operator's Manual Common to Lathe System / Machining Center System,
B-64604EN/01, is cited by section ("common §8.3"); sections of the machining center volume read in December 2026
are cited the same way ("§6.11"). The rest is general knowledge and the review of December 2026. Rows marked 🔸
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


| Area | CutSight | Status |
|---|---|---|
| G00 | Rapid; a straight line or each axis at its own speed, by parameter No. 1401 bit 1 (LRP) | Simulated: with corners when Machines says so; otherwise a straight line, and the way with corners is checked too. Without acceleration | 🔸 |
| G01–G03, G17–G19, helices, R arcs (R < 0 for > 180°) | Simulated (I J K from the start point, as programs have them) | 🔸 |
| Numbers without a point | Standard notation (No. 3401 DPI = 0): least input increments, X1000 = 1 mm; calculator type (DPI = 1): X1000 = 1000 mm; with a point always as written; one program may mix both (common §8.3) | Control menu: "Fanuc" as written (calculator type), "Fanuc increments" the standard notation | ✅ |
| G04 X (s) / P (ms) | Simulated; programs have P in ms, without a point | 🔸 |
| ,C / ,R at the end of a G01 block | Chamfer / corner round to the next move, also next to arcs (general knowledge, not read in the manual yet) | Simulated in G17 (,R also next to arcs); a chamfer next to an arc, or a corner in G18 / G19, stays sharp with a message | ❔ |
| GOTO n | Searched from the block on to the end of the program, then from its start (general knowledge, not read in the manual yet) | Simulated | ❔ |
| G05.1 Q1 R… / Q0 | AI contour control (smoothing) | Accepted | 🔸 |
| G10 L12 / L13 | Geometry / wear of a D offset, tool compensation memory C; G91 adds (p. 271) | Simulated | ✅ |
| G10 L2 / L20 | L2 P0: the external offset (added to all), P1–P6: G54–G59; L20 Pn: G54.1 Pn; in G91 added to the offset (common §7.2) | Simulated; an offset changed between two cuts draws the second one where the new offset puts it | ✅ |
| G15 / G16 polar coordinates | Radius and angle modal, 0 after G16 and after a plane change; a radius with G90 from the program zero, with G91 from the current position; an angle with G91 added to the last one (parameter PCC = 0, p. 33–36) | Simulated | ✅ |
| G20 / G21 | In a block of their own (G17–G19, G90, G91 may join), at the start; must not be switched during a program (common §8.2) | Simulated; a switch after moves or a G20 / G21 block with moves or other codes gets a warning | ✅ |
| G28 / G30 / G53 | To the reference position (parameters No. 1240–1243) through the intermediate point given (common §6.1) | Z as a move home, A of a rotary table to its zero, X / Y left out (the reference position is the machine's) | ⚠️ |
| A of a rotary table | Turns the part about X, indexed or while it is cut: as on [Haas](haas-mill.md#rotary-table-a), with `(CUTSIGHT ROTARY Y0 Z-25)` for the place of its axis. In F a degree counts as 1 mm, or 1 inch in an inch program; G93 gives the time | 🔸 |
| G40–G42 start-up and cancel | Type A by default (No. 5003 SUP = SUV = 0): the vector at right angles to the next / previous block; on G00 / G01 only (p. 218–221) | Simulated (type A) | ✅ |
| G40–G42 look-ahead, interference checks (PS0033 / PS0041) | Direction check: a compensated path whose direction differs by 90° or more from the programmed one is an interference, also when nothing is overcut (a step smaller than the radius); circular angle check on arcs; up to No. 19625 blocks ahead; CAV (No. 19607) avoids instead of stopping (§6.7.6) | Each move's direction against its offset (an error); a reversal of a hair from CAM rounding is joined as tangent with a warning; blocks further apart are not compared | ⚠️ |
| Outside corners | Linear or circular connection of the vectors, bit 2 (CCC) of No. 19607 (p. 217); the linear type: intersection at an obtuse angle, extra vectors at an acute one (p. 221–) | Option in the machine setup: straight or arc | ✅ |
| G43 / G44 / G49 | Path at the programmed tip; a warning for a tool that comes down without a length or with the H of another tool; the lengths of the control are not known | ⚠️ |
| G50 / G51, G50.1 / G51.1, G68 / G69 | Scaling: P (or I / J / K) without a point in 0.001 or 0.00001 steps (No. 5400 SCR), the centre the position when left out (§6.11); mirror: G02 / G03, G41 / G42 and rotation swap, before scaling and rotation and cancelled after them (common §15.1); under G51 the centre of G68 is scaled too (§6.12); rotation: R in G91 added (RIN), the centre the position when left out, no plane change under G68 (§6.12) | Simulated in that order; P from 10 to 99999 in 0.001, from 100000 in 0.00001, with a note; a point, a mirror inside scaling / rotation and a plane change under G68 get a warning | ✅ |
| G54–G59, G54.1 P / G54 P | Simulated | 🔸 |
| G52, G92 | G52: a local system in all of G54–G59, G52 IP0 cancels (common §7.3); G92: the position gets the coordinates given and every workpiece system shifts by the same amount (common §7.2) | Simulated | ✅ |
| G54.4 P | Workpiece setting error compensation | P0 accepted; P1… not simulated, with a message | ❌ |
| G68.2 X Y Z I J K / G53.1 | Tilted working plane (3+2) | Simulated: origin X Y Z, Euler angles I J K, G69 ends it; the moves, arcs, compensation and cycles are drawn on the part with the tool tilted. The stock is cut from the tilted side; how the axes turn is not simulated. G68.3, G68.4 and the other ways to give the plane (P words) are not read | ⚠️ |
| M29 S… | Rigid tapping before G84 / G74 | Accepted | 🔸 |
| G65 / G66 / G67, #1–#33 arguments, #100–#999 commons, WHILE / IF / GOTO | Argument specification I (A #1 … Z #26, without G, L, N, O, P) or II (I, J, K up to ten times, #4–#33); without a point an argument is in the least input increment of its address (common §16) | Specification I, with the increments in standard notation; specification II (repeated I / J / K) not read | ⚠️ |
| System variables #4001–#4120, #5001–#5043, #5221…, #7001… | Partly simulated; others vacant with a message | ⚠️ |
| G73, G74, G76, G80–G89 with G98 / G99, K repeats | K repeats (up to 9999); G73 retract d by No. 5114 (p. 38–) | Simulated; G76 / G87 shift not shown | ⚠️ |
| G60 | Single direction positioning: past the point and back (p. 16) | Ends at the point; going past and back is not drawn (a note) | ⚠️ |
| M98 P (ttttpppp), M99 (P); O… subprograms after M30 in the same file | Simulated | 🔸 |
| Two codes of one group in a block: the last one counts (G code list, note 4) | Warning; the last one counts | ✅ |
