# HEIDENHAIN TNC 640 – ISO and Klartext programs

Source: HEIDENHAIN TNC 640 ISO Programming User's Manual, NC software 34059x-09, 10/2018 (ID 892909-27),
content.heidenhain.de; also the 9/2016 edition (NC software 34059x-07, ID 892909-25) for G80 and M89.
Milling cycles and patterns from the iTNC 530 ISO Programming manual (NC software 340 49x-01, chapter 8) and the TNC 410
manual, and the TNC 640's own Cycle Programming manual (NC software 34059x-04, 3/2014) where it is named.
Rows marked 🔸 are known only from how programs are written: many have the older cycles G83 / G85, or the
G2xx cycles over several lines with "~".

Klartext: HEIDENHAIN TNC 640 User's Manual, HEIDENHAIN Conversational Programming, NC software 34059x-04, 3/2014.

## File format

| Item | On the control | CutSight | Status |
|---|---|---|---|
| Start / end | `%name G71 *` … `N99999999 %name G71 *` (p. 134) | Both recognised, names with "-" too | ✅ |
| Block end | `*` at the end of every block (p. 134) | Taken off | ✅ |
| Klartext | `BEGIN PGM name MM` … `END PGM name MM` | Recognised, whatever control is chosen; each line is read as the ISO block it stands for (table below) | ✅ |
| Continuation | A cycle's Q parameters on the lines after `G200 ~`, each ending in `~` | Read as one cycle definition | 🔸 |
| Q parameters in coordinates | `X+Q1`, `X-Q1` (p. 260–261) | Read as the value of Q | ✅ |
| Undefined Q | A separate state; a move with an undefined Q is not made (p. 258). D00 Q… SET UNDEFINED (FN 0 in Klartext) takes the value away (p. 263) | After SET UNDEFINED the move is left out, with a warning. A Q that the program never gave a value is read as 0, with a warning: another program may have left one in it | ⚠️ |

## G codes

| Code | On the control (p. 545–549) | CutSight | Status |
|---|---|---|---|
| G00 / G01 | Straight line, rapid / feed (p. 257) | Simulated | ✅ |
| G02 / G03 | Arc CW / CCW about the centre I, J; or with R (R > 0 the shorter arc) (p. 154) | Simulated | ✅ |
| G04 | Dwell, F in seconds | Dwell, F is not a feed | ✅ |
| G05 | Arc in the direction of the last one (p. 153) | Simulated | ✅ |
| G06 | Arc tangent to the element before (p. 156) | Simulated, modal; an end point straight ahead gives a line | ✅ |
| G07 | Paraxial straight line, single block | Read as G01 | ⚠️ |
| G10 / G11 | Polar line, rapid / feed: R distance from the pole, H angle (p. 160–161) | Simulated, H incremental with G91 | ✅ |
| G12 / G13 | Polar arc about the pole, CW / CCW, H end angle; the pole says the plane: I J, K I or J K (p. 127 of the 9/2016 manual) | Simulated, H incremental with G91 | ✅ |
| G15 | Polar arc in the direction of the last one | Simulated | ✅ |
| G16 | Polar arc tangent to the element before, R / H end point | Simulated | ✅ |
| G17 / G18 / G19 | Working plane XY / ZX / YZ | Simulated, with compensation in all three | ✅ |
| G24 | Chamfer R between two lines, F for the chamfer only (p. 150) | Simulated | ✅ |
| G25 | Rounding arc R between two elements, F for the arc only (p. 151) | Simulated between lines and arcs | ✅ |
| G26 / G27 | Tangential approach / departure with R, after the first / last compensated block (p. 139) | Simulated: the tool centre on an arc of radius R that touches the contour at its first / last point, a straight line tangent to it from the start / to the end point (R taken as the tool centre's radius) | ⚠️ |
| G28 | Mirror image | Simulated about the datum; mirror, shift, rotation and scaling in the order they are programmed: each one stands in the coordinates of those before it (9/2016, p. 122–123); one that is changed under a later one keeps its place (an assumption, with a note) | ✅ |
| G29 | Pole = last programmed position (p. 152, 161) | Simulated | ✅ |
| G30 / G31 | Blank form min / max point (p. 87), BLK FORM 0.1 / 0.2 in Klartext | The automatic stock when the program cuts into it; one far larger than the cuts (4 times both ways) is cut down to them; plain numbers only (no Q), no cylinder | ✅ |
| G36 | Spindle orientation | Accepted | ✅ |
| G37 | Contour (cycle 14): the labels of up to 12 subcontours, P01 … (Cycle Programming 3/2014, 7.2–7.3) | Simulated: pockets and islands from the direction and RL / RR; pockets are put together, islands taken out; where the first pocket starts inside the second only what they have in common is machined | ✅ |
| G38 | Program stop | Accepted | ✅ |
| G39 | Program as a cycle (PGM CALL, cycle 12), run at each cycle call | Simulated with G79 and M99 for ISO files next to the program; M89 runs it once, with a message; at the points of a pattern left out with a message | ✅ |
| G40 / G41 / G42 | Radius compensation off / left / right (p. 128–130) | Simulated (G17); outside corners as arcs | ✅ |
| G43 / G44 | Paraxial compensation, longer / shorter path for G07 | Left out | ❌ |
| G51 | Prepare the next tool (T) | Left out (no scaling, as on Fanuc) | ✅ |
| G53 | Datum shift from the datum table | Left out (table not known) | ❌ |
| G54 | Datum shift in the program (X Y Z) | Simulated, G91 adds; after a rotation it goes along the turned axes | ✅ |
| G55 | Touch probe: reference plane | Left out with a message | ❌ |
| G62 | Tolerance | Accepted | ✅ |
| G70 / G71 | Inch / mm, at the start | Simulated | ✅ |
| G72 | Scaling, factor F | Simulated about the datum | ✅ |
| G73 | Rotation, angle H, in the working plane (p. 287 of the iTNC 530 Cycle Programming manual, NC software 340 49x-07) | Simulated about the datum | ✅ |
| G79 | Cycle call; with G00 / G01 and X Y Z at that position, as CYCL CALL POS below | Simulated | ✅ |
| G80 | Tilted working plane (cycle 19): G80 A B C tilts, G80 alone resets (9/2016 manual, p. 753, 757) | Simulated like CYCL DEF 19 below; with a mirror on there is a warning, because the control does not turn the plane round then (p. 459) | ⚠️ |
| G83 P01–P05 | Older cycle 1, pecking: P01 set-up clearance, P02 depth, P03 peck, P04 dwell, P05 feed | Simulated from where the tool is at the call; out at rapid after each peck, back to 0.6 mm above the last depth, over 30 mm deep a 50th of the depth, 7 mm at most (TNC 410 manual p. 125; not confirmed for the TNC 640) | 🔸 |
| G84 / G86 | Older cycles: tapping with a floating holder, thread cutting | Not simulated | ❌ |
| G56, G57, G58, G59, G74, G75, G76, G77, G78 | Cycles of older controls: grooves, pockets, SL cycles I | Not simulated | ❌ |
| G85 P01–P03 | Older cycle 17, rigid tapping: P03 the pitch | Simulated, feed = S × pitch, out at feed | 🔸 |
| F | Feed: mm/min in programs in mm, 1/10 inch/min in programs in inches (9/2016 manual) | Read so, the feeds of the cycles (Q206, Q207 …) too; that these count in the same unit is assumed. After M136 inches per revolution | ⚠️ |
| G90 / G91 | Absolute / incremental | Simulated, also for I / J | ✅ |
| G98 | Label: `G98 L n`; `G98 L0` ends a subprogram (p. 236–239) | Simulated | ✅ |
| G99 | Tool definition T L R | Simulated (radius) | ✅ |
| G120 | Contour data (cycle 20): Q1 depth, Q2 overlap, Q3 / Q4 allowances, Q5 surface, Q6 / Q7 clearances, Q8 inside corner radius of the tool centre, Q9 climb (+1) or up-cut (7.4) | In force for G121–G124 | ✅ |
| G121 | Pilot drilling (cycle 21) where the rough-out tool Q13 goes down (7.5) | Simulated; the points are those of the G122 drawn here, which may not be the control's | ⚠️ |
| G122 | Rough-out (cycle 22) at each depth Q10 from the inside out (7.6) | Simulated; the order of the paths is an assumption, the shape is the same. Q19: down along the first path at 3° (ANGLE is in the control's tool table). Q2 over 1 gets a note: material may be left in acute corners (p. 190). Q18 (coarse tool) is named: the whole contour is cleared again | ✅ |
| G123 | Floor finishing (cycle 23) (7.7) | Simulated, straight down instead of on a vertical arc | ✅ |
| G124 | Side finishing (cycle 24): each wall on its own, on and off on an arc, Q14 stays on (7.8) | Simulated; Q9 is read as climb / up-cut for pockets and islands alike | ✅ |
| G125 | Contour train (cycle 25): an open contour, the first label only, Q15 climb (+1), up-cut (−1) or to and fro (0) (7.9) | Simulated, straight down at the start of the contour and up at its end | ✅ |
| G127, G128, G129, G139 | Contours on a cylinder | Not simulated | ❌ |
| G200 | Drilling; Q395 = 1 the depth is that of the full diameter | Simulated (pecks from the surface, Q200 above the last depth); Q395 in G203 and G205 too | ✅ |
| G201 / G202 | Reaming / boring | Simulated (out at feed) | ⚠️ |
| G203 | Universal drilling: pecks Q202, each less by Q212 down to Q205; Q213 chip breaks of Q256 before the tool goes out; Q208 out, Q210 / Q211 dwell (Cycle Programming 10/2017, 3.6) | Simulated; without chip breaks the rapid back down stops Q200 above the last depth | ✅ |
| G205 | Universal pecking: Q379 deepened start, Q212 / Q205 decrement, Q257 / Q256 chip breaks, Q258 / Q259 where the rapid back down stops, Q208 out (10/2017, 3.8) | Simulated | ✅ |
| G204 | Back boring from the underside: Q250 thickness, Q249 depth upwards, Q251 off-centre, Q252 edge above the underside of the bar, Q214 direction (10/2017, 3.7) | The way of the bar, with a message: the tool is drawn round, so what it cuts on its way through the hole is not true | ⚠️ |
| G206 / G207 / G209 | Tapping; G207 / G209 feed = S × Q239 | Simulated | ✅ |
| G208 | Bore milling: a helix down the wall (Q334 per turn), a full circle at the bottom (iTNC 530 ISO manual, ch. 8) | Simulated; Q342 (rough hole) is not used | ✅ |
| G220 / G221 | Point patterns: the cycle before runs at once on a circle (Q216–Q247) or on lines, forth and back (Q225–Q243, Q224 turns it); the pattern's Q200, Q203, Q204 count (TNC 410 manual, ch. 8) | Simulated; between points always at the 2nd set-up clearance | ✅ |
| G230, G231 | Multipass, ruled surface, of older controls | Not simulated | ❌ |
| G232 | Face milling from Q225 / Q226: Q389 0 to and fro outside the part, 1 on its edge, 2 line by line; even depths up to Q202, the last one Q369; each depth goes on from where the one before ended (10/2017, 11.9) | Simulated; where the passes lie across the surface is assumed (evenly), with a message | ⚠️ |
| G233 | Face milling from where the tool is: Q389 as G232, 3 line by line on the edge, 4 from the outside in; Q350 = 2 along Y; Q347 – Q349 side walls with Q220 and Q368; Q215 (10/2017, 5.9) | Simulated; where the passes lie across the surface is assumed (evenly), with a message | ⚠️ |
| G240 | Centering; Q343 = 1 depth from the diameter Q344 | Simulated; with the point of the tool, or 90° when that is not known | ⚠️ |
| G241 | Single-lip deep-hole drilling: Q379 deepened start, Q202 with Q212 / Q205, Q435 / Q401 slower to the end, Q253 / Q208 feeds in and out (10/2017, 3.10) | Simulated; the speeds in and out (Q426 – Q428) are not | ✅ |
| G247 | Datum preset from the table of the control | The table is not known: drawn from the program's own datum, with a note | ⚠️ |
| G225, G239, G291, G292 | Engraving, load of the machine, turning with a milling machine | Not simulated | ❌ |
| G251 / G252 / G253 | Rectangular / circular pocket, slot: from the inside out at each depth Q202, Q370 tool radii apart, allowances Q368 / Q369, then walls and floor; Q367 position, Q224 (slot: Q374) rotation, Q351 climb / up-cut (iTNC 530 ISO manual, p. 297–308; Cycle Programming 3/2014, 5.2–5.4) | Simulated; the way between the rings is an assumption | ✅ |
| Q366 | Plunge of the pocket and slot cycles 251–254: 0 straight down, 1 on a helix, 2 to and fro (slots: 1 and 2), at ANGLE from the tool table (Cycle Programming 3/2014, p. 142, 146, 150, 155) | Simulated at 3°: the tool table is on the control | ✅ |
| G254 | Slot on a circle: Q375 diameter, Q376 start angle, Q248 length in degrees, Q367 what the tool's position means, Q377 slots Q378 apart (Cycle Programming 3/2014, 5.5) | Simulated; with Q367 = 1 / 3 the slot is taken counter-clockwise from its first arc (1) to its last (3) | ⚠️ |
| G256 / G257 | Rectangular / circular stud: rounds from the blank (Q424 / Q425, Q222) inwards, Q370 tool radii apart, start point 2 mm beside the blank (Q437, Q376); Q368 stays on (Cycle Programming 3/2014, 5.6–5.7) | Simulated; with Q215 (newer software) the stud is finished too; round steps in place of the spiral | ✅ |
| G258 | Polygon stud: Q571 reference circle, inside or outside (Q573), Q572 corners, the first at Q224, Q220 rounding (+) or chamfer (−); on newer software only | Simulated; not yet checked against its manual | ⚠️ |
| G262 | Thread milling: nominal diameter Q335, pitch Q239 (− left-hand), Q355 one turn / one long helix / turns apart, Q351 climb or up-cut (Cycle Programming 3/2014, 4.6) | Simulated, the direction and the start height from the hand and Q351; the wall is drawn at the nominal diameter | ✅ |
| G263 / G264 / G265 | Thread milling with countersinking (Q356, front Q358 / Q359), with drilling (Q356, pecks Q202), helical from the full (always downwards) (4.7–4.9) | Simulated; the shoulder's countersink of G263 is a plunge to Q356, the side clearance Q357 and the chip breaking Q257 are not used | ✅ |
| G267 | Thread milling outside, from beside the stud (4.10) | Simulated as G262, from outside | ✅ |
| G270 | Data for G125: Q390 comes to the contour and leaves it on an arc (Q392, Q393), straight on or at right angles (Q394); Q391 its side (10/2017, 7.11) | Simulated | ✅ |
| G271–G274, G276 | Optimised contour milling, 3-D contour train | Not simulated | ❌ |
| G275 | Trochoidal slot along the contour of cycle 14, its centre line: circles Q436 apart in a slot Q219 wide, at each depth Q202, then the floor (Q369) and the walls (Q368, Q338, Q385); a contour that begins with APPR is an open slot (Cycle Programming 3/2014, 7.10) | Simulated; each circle is drawn whole, the way to the next one along the wall. Q366 = 2: down to and fro at 3° (ANGLE is in the control's tool table) | ✅ |
| G400–G405, G408–G431, G434, G480–G483 | Touch probe cycles, for the part and for tools (9/2016, p. 754) | Not simulated | ❌ |

## Klartext (conversational) blocks

| Block | On the control | CutSight | Status |
|---|---|---|---|
| L, FMAX, F, F AUTO, R0 / RL / RR | Straight line (p. 213); RL / RR as G41 / G42 | Simulated; single axes may be incremental (`IX+5 Y+10`); FU, FZ, FT are named and left out | ✅ |
| CC, C, CR, CT | Circle centre, arcs about it, with a radius, tangent (p. 216–220); without DR the direction of the last arc | Simulated | ✅ |
| CC with Z (`CC X… Z…`) and C / CP | Arc at right angles to XY; angles from +Z in Z/X, from +Y in Y/Z (p. 92) | Simulated | ✅ |
| LP, CP, CTP | Polar line and arcs, PR / PA / IPA, helix with IZ (p. 224–228) | Simulated, all the turns | ✅ |
| RND, CHF | Rounding, chamfer, own feed (p. 214–215) | Simulated, as G25 / G24 | ✅ |
| APPR LCT / DEP LCT | Straight line and a tangent arc R to the first / from the last contour point (p. 209) | Simulated, as G26 / G27; R is the radius of the tool centre's path, as the manual's figures show | ✅ |
| APPR LT / LN, DEP LT / LN | Straight line LEN along the contour, or at right angles to it (LEN plus the tool radius) (p. 207, 210) | Simulated | ✅ |
| APPR CT / DEP CT | Arc R over the angle CCA, tangent to the contour; R < 0 on the workpiece side (p. 208, 211) | Simulated; R is the radius of the tool centre's path, as the manual's figures show | ✅ |
| APPR PLT, PLN, PCT, PLCT / DEP PLCT | The same with the point by PR and PA from the pole CC (p. 206) | Simulated; LEN, R and CCA may be Q parameters, in all the forms | ✅ |
| FL, FC, FLT, FCT, FPOL | Free contour programming (FK): end points, LEN, AN / IAN, R, CCX / CCY, CCPR / CCPA, CCA, CLSD, points P1–P3 on and PD + D beside the contour, relative data (RX, RY, RPR, RPA, RAN, PAR + DP, RCC…) (Klartext manual 3/2014, 6.6) | Simulated: the contour is worked out from all the blocks together when the program comes to it, with the Q parameters and the start point it has then | ✅ |
| FSELECT | Picks one of several contours that fit the data, by a number the control gives them | The number is not used: the simplest contour is drawn, with a warning where there was a choice | ⚠️ |
| LBL, CALL LBL, REP | Labels by number or name; REP repeats the section, without it a subprogram | Simulated | ✅ |
| TOOL CALL / TOOL DEF | Tool by number or name, S, F | Simulated; the name is read as the tool's comment (`"D8 BALL MILL"`), the number may be a Q parameter. T12.1 (a step of the tool table) is read as T12, a name in QS leaves the call out, both with a message | ✅ |
| DL, DR, DR2 | In a tool call: an allowance added to the length, the radius and the corner radius of the tool (9/2016, p. 203) | Not simulated: a message where one is not 0 | ❌ |
| CYCL DEF 2xx, CYCL CALL, M99 | Cycles as in the G table, called where the tool is | Simulated for the same cycles | ✅ |
| CYCL CALL POS | The cycle at a position: from above the surface (Q203) first in the plane, then in the tool axis; from below it first up to the clearance height. Z is one more datum shift for that call (Cycle Programming 10/2017, p. 61–62) | Simulated. Assumed: F holds for the way there only, and the start point of cycles 232 and 254 counts from the position, with a note. An SL contour is shifted in Z only, with a message when X or Y is not 0 | ✅ |
| CYCL DEF 14, 20–25, 275 | SL cycles: contour, contour data, pilot drilling, rough-out, finishing, contour train, trochoidal slot | Simulated, see G37, G120–G125 and G275 | ✅ |
| SEL CONTOUR, DECLARE CONTOUR, QC formula | A program with the subcontours, each one a program of its own, and the formula that puts them together: `&`, `\|`, `^`, `\` and brackets (Cycle Programming 3/2014, 9.1) | Simulated with the files next to the program, for cycles 21–24. A subcontour is read with the Q parameters it is declared with; different operators without brackets are read from left to right, with a warning. Opened on its own, the program shows the outline its formula gives, and a subcontour its path | ✅ |
| CONTOUR DEF | Up to 9 pockets (P) and islands (I), from the deepest pocket on (9.2) | Simulated with files or labels (LBL, of newer software; not yet checked against its manual) | ✅ |
| DEPTH of a subcontour | A pocket's own depth, or how far below the surface an island's top is; 0: the depth of cycle 20, or an island up to the surface (p. 234) | Simulated in layers, each to its floor; in a formula, a contour that is taken away is read as an island | ✅ |
| CALL PGM | Runs another program, with the same Q parameters | Simulated for Klartext files next to the program; its moves are shown on the line of the call | ✅ |
| CYCL DEF 7, 8, 9, 10, 11 | Datum shift, mirror, dwell, rotation, scaling | Simulated; a shift from the datum table is left out | ✅ |
| CYCL DEF 19, PLANE | Tilted working plane (9/2016 manual, 12.2, p. 459–482): SPATIAL, EULER, VECTOR, POINTS, RELATIV, AXIAL, RESET, with MB | Simulated: moves, arcs, compensation, cycles, datum shifts and patterns in the tilted plane are drawn on the part, with the tool tilted. The stock is cut from the tilted side and collisions are checked. PROJECTED and incremental AXIAL angles are left out with a message. AXIAL with several axes supposes the C axis nearest to the workpiece (not checked against the manual) | ⚠️ |
| MOVE, TURN, STAY, DIST, SEQ of PLANE | MOVE turns the axes and keeps the tip, or a point DIST above it, on its place of the part; TURN only turns them; STAY sets Q120–Q122. SEQ+ / SEQ- choose the sign of the tilting axis, else the shorter way counts (p. 476–481) | Simulated in programs with A, B or C, or M128, or with the `AXES` comment; in others the tool is taken to stand no lower after the turn than before it. TABLE ROT and COORD ROT give the same part | ✅ |
| A, B, C | Rotary axes; without M128 and without a tilted plane X, Y, Z are those of the machine | Simulated for A or B with C: `(CUTSIGHT AXES A TABLE Y0 Z-50 C TABLE X0 Y0)` says where they are. Without it two tables through the datum are assumed, C on the one that tilts, with a note | ⚠️ |
| LN | Straight line with the normal of the surface NX NY NZ and the direction of the tool TX TY TZ (p. 125, 498–505) | Simulated with TX TY TZ; compensation in space by the normal is not, with a message where RL or RR asks for it | ⚠️ |
| PATTERN DEF, CYCL CALL PAT | Points for the cycle before (3/2014 cycles manual, 2.3, p. 60–66): POS, ROW, PAT, FRAME, CIRC, PITCHCIRC | Simulated, also for the SL cycles 21–24. Not checked against the manual: the order of the points of PAT (to and fro) and FRAME (round the edge), and PITCHCIRC with an end angle | ✅ |
| SEL PATTERN | Point table .PNT next to the program (3/2014 cycles manual, 2.4, p. 67–69), points hidden with FADE | Simulated | ✅ |
| SEL PGM, CALL SELECTED PGM | A program selected before, called later (p. 318 of the 9/2016 ISO manual: %:PGM: and %<>%) | Simulated as CALL PGM; a call with nothing selected is an error | ✅ |
| CYCL DEF 12 | PGM CALL: another program run at each cycle call | Simulated with CYCL CALL and M99; M89 runs it once, with a message | ✅ |
| FN 0–13, Q = formula | As D00–D13 below; jumps also to label names | Simulated | ✅ |

## M functions

| Code | On the control | CutSight | Status |
|---|---|---|---|
| M00 / M01 / M02 / M30 | Stop, optional stop, end | Simulated | ✅ |
| M03 / M04 / M05, M08 / M09, M13 / M14 | Spindle, coolant | Accepted; a cut with the spindle stopped gets a warning | ✅ |
| M06 | Tool change | Simulated | ✅ |
| M89 | Free M function or modal cycle call, by machine parameter (9/2016 manual, p. 718, 751); ends with M99 or with a new machining cycle (Cycle Programming 10/2017, p. 61–62) | Simulated as the modal cycle call, until M99 or the next cycle | ⚠️ |
| M91 / M92 | Coordinates from the machine datum / a machine point, this block only; incremental from the last M91 position (p. 217–218) | Z as a move home, X / Y left out | ⚠️ |
| M97 | Small contour steps (this block): goes over the crossing of the offsets, outside the corner too (9/2016, p. 396) | Simulated | ✅ |
| M98 | Open contour corners (this block): both sides of an inside corner are cut to their end (9/2016, p. 397) | Simulated: on to beside the end of the block, then straight to the end of the next one, with a message; the manual shows that only in a picture | ⚠️ |
| M99 | Cycle call, this block | Simulated | ✅ |
| M94 | A rotary axis shown as less than 360° (9/2016, p. 486, 751) | Simulated: the angle in force is brought under 360° | ✅ |
| M90, M112, M113, M124, M134, M135 | Corners passed at a speed, a filter for contours; of older controls (9/2016, p. 733) | Nothing to show: the path is drawn exactly | ✅ |
| M101, M102, M107, M108 | A sister tool when the life is over; oversize of a sister tool (p. 220) | Nothing to show | ✅ |
| M103 | The feed down into the part is F per cent of the feed (9/2016, p. 398) | Its F is not taken for the feed; the slower way down is left out of the time | ⚠️ |
| M104, M142, M143 | The last datum again; clears data; clears the basic rotation | Not simulated: the datum and the rotation are on the machine | ❌ |
| M105, M106 | Factor for the speed control of the axes, of older controls | Nothing to show | ✅ |
| M109, M110, M111 | The feed holds at the edge of the tool on arcs / off (9/2016, p. 400) | The path is the same; left out of the time | ⚠️ |
| M128 / M129, FUNCTION TCPM / FUNCTION RESET TCPM | The tip keeps its place on the part while the rotary axes turn; X, Y, Z are those of the part. From the start of its block, off at the end of the block with M129; F of M128 is the feed of the compensation (9/2016, p. 487–488). AXIS SPAT: A, B, C are angles of the plane the tool stands square on (p. 492–496) | Simulated; the F of M128 is left out of the time | ✅ |
| M114, M115, M144, M145 | Correction for the axes of the machine while axes tilt, of older controls; the machine's own geometry in the display (9/2016, p. 491) | Not simulated: X, Y, Z are drawn as programmed | ❌ |
| M116, M117 | Rotary axes: feed in mm/min (9/2016, p. 484) | The path is the same; a degree counts as 1 mm in the time | ✅ |
| M126 / M127 | Rotary axes go the shorter way round / as written (9/2016, p. 485) | Simulated | ✅ |
| M118 | Handwheel during the program, up to X Y Z (9/2016, p. 403) | Its X Y Z are limits, not a move | ✅ |
| M120 | Looks ahead for steps smaller than the radius, LA blocks, until G40 (9/2016, p. 401) | Simulated: what the tool does not fit into within LA blocks is left out, with a message; where nothing can be left out so, the error of the compensation stays | ⚠️ |
| M130 | Straight lines of this block count in the plane that is not tilted (9/2016, p. 395) | Not simulated | ❌ |
| M136 / M137 | F in mm per revolution / per minute again (9/2016, p. 399) | Simulated | ✅ |
| M138 | Which axes tilt (9/2016, p. 490) | Left out: the axes of the program, or of the `AXES` comment, tilt | ⚠️ |
| M141, M148, M149, M150 | Probe not watched; retract at a stop; limit switches | Nothing to show | ✅ |
| M197 | Smaller arc round an outside corner with the length DL (9/2016, p. 410) | Not simulated: the corner is drawn as an arc | ❌ |
| M200–M204 | Laser | Not simulated | ❌ |
| M140 | Retract along the tool axis by MB, or MB MAX to the end of its travel, at the F of the block or at rapid (9/2016, p. 405) | Simulated; MB MAX as a move home | ✅ |

## Q parameters and FN functions (D)

| Function | On the control (p. 261–289) | CutSight | Status |
|---|---|---|---|
| D00 | Assign | Simulated | ✅ |
| D01–D04 | + − × ÷ | Simulated | ✅ |
| D05 | Square root | Simulated | ✅ |
| D06 / D07 | Sine / cosine (degrees) | Simulated | ✅ |
| D08 | √(P01² + P02²) | Simulated | ✅ |
| D09–D12 | If =, ≠, >, < jump to label P03 | Simulated (label numbers and names) | ✅ |
| D09 … IS DEFINED / IS UNDEFINED | Jump to label P03 if the Q parameter has a value, or has none (p. 267); FN 9: IF … IS DEFINED GOTO LBL in Klartext | Simulated. A parameter that the program never set is assumed to be undefined, with a warning: another program may have left a value in it | ⚠️ |
| D13 | Angle from P01 (opposite) and P02 (adjacent), 0–360° | Simulated | ✅ |
| D14 | Error message, stops the run | Left out | ❌ |
| D16, D18–D38 | Output, system data, PLC, tables | Left out | ❌ |
| Q = formula | +, −, *, /, ( ), SQ, SQRT, SIN, COS, TAN, ASIN, ACOS, ATAN, ^, PI, LN, LOG, EXP, NEG, INT (truncates), ABS, FRAC, SGN, % | All of them, in the control's order of operations | ✅ |
| Q100–Q199 | Set by the control: Q108 tool radius, Q109 tool axis, Q110 spindle, Q113 inch, Q114 tool length, Q115–Q119 probe … (p. 378–380 of the 9/2016 manual) | Q108 from the tool, without its oversize; Q109, Q110, Q113 too. The others are read as 0, with a warning | ⚠️ |

## Program structure

| Item | On the control | CutSight | Status |
|---|---|---|---|
| Subprogram | After M2 / M30, `G98 L n` … `G98 L0`, called with `L n,0` (p. 237); nested up to 19 levels (9/2016, p. 319) | Simulated; an error for a deeper call, which is left out | ✅ |
| Section repeat | `G98 L n` … `L n,m`: runs m + 1 times (p. 239) | Simulated | ✅ |
| Program call | `%name` (.I), or `%:PGM:` name and `%<>%`: runs from where the tool is and returns; Q parameters and coordinate changes stay in force; up to 19 levels (p. 317–319 of the 9/2016 manual) | Simulated for ISO files next to the program; its moves are shown on the line of the call. A Klartext file (.H) is left out with a message | ✅ |
