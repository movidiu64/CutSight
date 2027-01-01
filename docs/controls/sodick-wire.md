# Sodick wire EDM (LN2W)

Sources: Sodick Wire EDM Training, Machine Operation, LN1W / LN2W control (AQ400L, AQ600L, AD360L),
part number 6300015, January 2012 — chapter 6 (codes, p. 56–59), chapter 7 (wire offset, p. 60–63, FLAG7D p. 63),
chapter 8 (taper, p. 64–76); *Wire EDM Machine Operation*, Sodick Inc., Mark 25 control, November 1998 — chapter 6
(lists of G, M and T codes, p. 6-1–6-7), chapter 10 (G82 / G83 p. 10-7, mirror and axis exchange p. 10-10–10-12, scaling
p. 10-13), written "Mk25 p." below; *LNW / LPW / LN2W / LP2W Operation Instructions*, appendix 19-2 "NC codes and
commands supported by the graphic function" (p. 19-7–19-9), written "LN2W 19-2" below; and
machine practice. None is the full LN2W programming manual: rows they do not cover stay ❔.

| Item | On the control | CutSight | Status |
|---|---|---|---|
| Header: `H000 = …` offsets, `C000 = …` conditions, TP / TN heights | H registers in the header, C the cutting condition, TP / TN table to program / table to next (p. 56–57, 61, 69–70) | Simulated. TP / TN that change for a later contour count from their line on for the angle of the wire and the travel of U / V; the part is drawn, cut and measured between the first ones, with a warning. Whether the control takes other heights within a program is not in the manual | ⚠️ |
| G00–G03, G90 / G91 | Rapid, cutting, arcs with I / J from the start point (p. 56, 58) | Simulated | ✅ |
| G92 X Y | Assigns values to the axis displays: the start point (p. 58) | Simulated | ✅ |
| G97 | As G92, in all work coordinates (p. 58) | Simulated as G92 | ✅ |
| FLAG7D value (also written FLAG7 D…) | Adds the value to every H register (all passes) until M02 or OFF; may be given more than once (p. 63) | Added to every H register from its line on, also to one that G83 has set before; after M02 it changes nothing. Several FLAG7D add up, with a note (the manual does not say how they combine) | ✅ |
| G41 / G42 H… | Wire left / right of the path seen in the direction of travel, by the H register; G40 cancels during a move (p. 60–61) | Simulated | ✅ |
| T84 / T85, T90 / T91 | High / low flushing, cut / thread the wire (p. 58) | Moves before T91 do not cut; a contour with G41 / G42 before the first T91 or T90 is taken as cut with a wire threaded by hand, with a warning | ✅ |
| G50 / G51 / G52 A… | Taper off / upper guide left / right seen in the direction of travel, angle A per side; it sets in during the move to the first surface, G50 brings the wire upright on the next X / Y move; size held at TP, the other end at TN (p. 65–70) | Simulated (upper and lower profile drawn and measured, walls lean). With A0 between leaning sides the side stays upright. A corner that closes up on the other face is an error. An angle in the same cut as U / V is left out, with a warning | ✅ |
| G01 with R | Corner round at the end of the move (p. 56); with taper the same radius on both faces, where G02 / G03 open into a cone. R needs G41 or G42 in the program, with H000 when there is no offset (p. 75, Mk25 p. 5-5) | Simulated; without G41 / G42 still drawn round, with a warning | ✅ |
| G26 RA / G27 | Rotation about the G92 point, counter-clockwise positive / cancel (p. 57) | Simulated; with a mirror on, the figure is mirrored first and then turned as written (an assumption, with a note) | ✅ |
| G05 / G06 / G08 / G09 | Mirror X / Y, axis exchange, cancel; with a mirror G41 / G42 swap by themselves. For the taper side the manual is of two minds: G05 / G06 are listed with "offset & taper direction changes", and then "it might seem as though the taper is also mirrored automatically, but it is not" (Mk25 p. 10-10–10-12); "confirm the taper angle is programmed the correct direction after turning on mirror codes" (training manual p. 79) | Simulated. The lean of a taper is drawn mirrored with the contour, with a warning to check it on a dry run | ⚠️ |
| M98 P L, M99, M199 | Subprogram at N P, L times; return; M199 the end of a Q routine (p. 56–59) | Simulated | ✅ |
| G30 | Return to the last G92 location (p. 58) | Simulated (a rapid move) | ✅ |
| G148 / G149 … G748 / G749 | Machine settings switched on and off around the cut (not in the training manual) | Accepted with a note | ❔ |
| U / V | Upper guide shift; U0 V0: the wire upright | U0 V0 accepted; other values get a warning (not simulated) | ⚠️ |
| Other FLAG… words | Machine settings (the FLAG page on the control) | Left out with a note | ❔ |
| G29, G131 / G132 | Reference point memory for the threader, interference check (p. 58) | Accepted | ✅ |
| G80, G192 | Sensor touch, half the display as the new value (p. 58) | Left out with a note: edge finding happens on the machine | ❌ |
| M00 / M01 / M02, M05, M36 / M46 | Stop, optional stop, end, sensor touch off, half tank door (p. 58) | Accepted | ✅ |
| M06 | No EDM power during the movement (Mk25 p. 6-5) | The moves of its block do not cut; with the wire threaded they have to stay clear of the stock and the clamps, as a rapid. No tool change | ✅ |
| M03, M33 / M43 | AWT jump (skip to the next M03 if threading fails), wire tip disposal arm forward / back (Mk25 p. 6-5) | Accepted (threading taken as done) | ✅ |
| G28 / G60, G29 | Return to / set the main reference point (Mk25 p. 6-3, LN2W 19-2) | A rapid move to the G29 point | ✅ |
| G128 / G129 … G928 / G929 | Return to / set the 1st … 9th sub-reference point (LN2W 19-2) | A rapid move to the point set | ✅ |
| G82 X / Y | To half the distance between the position and the origin, on the axes named (Mk25 p. 10-7, LN2W 19-2) | A rapid move | ✅ |
| G84, G07, G48 / G49, G132 / G133, G136 / G137 | Automatic vertical alignment, Z mirror, edge control, interference avoidance / error on and off (LN2W 19-2) | Accepted: no XY motion | ✅ |
| G959 | Machine coordinate system (LN2W 19-2) | Accepted with a note: the machine's zero is not known | ⚠️ |
| N, O | Sequence numbers (LN2W 19-2) | Both found by M98 P | ✅ |
| RX, RY, RI, RJ; G126 / G127 KA, KX, KY | Figure rotation about the X / Y axes and its centre; coordinate rotation on / off (LN2W 19-2) | Not simulated, with a warning: G26 turns about the G92 point | ❌ |
| G11 / G12, / | Block skip on / off: with G11 the blocks marked "/" are skipped (Mk25 p. 6-1) | Simulated; before a G11 the "/" blocks run | ✅ |
| G81 | Move to the axis limits (Mk25 p. 6-3) | Left out with a note: the limits are the machine's | ❌ |
| G83 X… | The current position into the H register given (G83 X005: X into H005) (Mk25 p. 10-7, LN2W 19-2) | No motion; the register gets the position and the offsets use it from there | ✅ |
| G104 X… / G105 | Dwell of X seconds at every sharp corner / cancel (Mk25 p. 6-4) | Accepted, left out of the time | ⚠️ |
| G13 / G14 / G15, G22 / G23 | Wire break recovery modes, soft limits on / off (Mk25 p. 6-3) | Accepted | ✅ |
| G140 / G141 / G142 | Independent top / bottom geometry programming off / left / right (Mk25 p. 6-4: 4-axis offset; LN2W 19-2) | Simulated: `XY : XY`, the part after ":" for the other face (TN), with its own G01–G03, I / J, and R. How the block is written, I / J from each arc's own start, and a block without ":" (both faces the same) are not checked against the manual | ❔ |
| G154–G958 (…54–…59) | Work coordinate systems 10–94 (Mk25 p. 6-4, LN2W 19-2) | Accepted with a note: the values are set on the machine, the program is drawn in its own coordinates | ⚠️ |
| FLAG3D… | Scale factor in thousandths (1000 = full size), above the G92; every movement scaled, the offset not (Mk25 p. 10-13) | Simulated about the program zero | ✅ |
| Numbers without a point | X5. or X50000 in 4-place inch (Mk25 p. 6-1); the metric places are not given | Read as written (X5000 = 5000 mm) | ❔ |
| G74 / G75, U V | 4-axis cutting on / off, with TP / TN as the two planes (p. 70); U / V are the distance from X / Y (Mk25 p. 6-7) | Simulated, with the offset H on both faces; U / V left out keep their value. U / V that change during an arc (G02 / G03) are drawn straight there, with a warning | ⚠️ |
