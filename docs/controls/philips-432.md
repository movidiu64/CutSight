# MAHO / Philips 432

Source: Philips Programming Manual CNC 3460/700 (432 M700), English, 891025, with the update of 900704
(sections and pages as printed, e.g. 6-7 = chapter 6, page 7); G-function list: table 2.-1, p. 2-1 – 2-3.
Rows marked 🔸 are known only from how programs are written.

A code that is not in the table of G-functions does not exist on the control: it is an error in the program, and its block is left
out, so that it never gets the meaning it has on another control. Other M codes, and H, are given by the builder of the machine.

On this control only one G-function is allowed in a block (p. 2-1); CutSight reads several, as
programs sometimes have them.

| Code | On the control | CutSight | Status |
|---|---|---|---|
| G0–G3, G90 / G91 | As usual; I / J / K absolute with G90, from the start point with G91 (p. 3-4, 5-16) | Simulated | ✅ |
| G2 / G3 with B5= | An arc by its angle, up to 999999° with a pitch (K in G17): a helix (p. 5-16, 5-27); a positive pitch goes into the part in the example (p. 5-28) | Simulated, up to 1000 turns; with an end point and a pitch as many turns as the depth takes | ✅ |
| G0 positioning logic | Towards the part the plane first, then the tool axis; away from it the tool axis first; in the plane a straight line (p. 5-1 – 5-2) | Simulated in G17 (and the vertical head); not with G43 / G44 in the block | ✅ |
| G2 / G3 direction | Clockwise seen looking in the negative direction of the axis at right angles to the plane (p. 5-15) | Simulated | ✅ |
| G4 | Dwell X in seconds, 0.1 to 900 s (p. 5-30) | Simulated | ✅ |
| G11 | One point with a chamfer (K, its own length) or a rounding (R) to the next move; two points (X1= Y1= or B1= L1=); two lines by their angles (B, B1=); K1= / R1= after the second (p. 9-24 – 9-32) | Simulated in the main plane; corners in G17 | ✅ |
| G14 | Repeats blocks N1= to N2= J times (or E), up to 4 deep (p. 9-11) | Simulated | ✅ |
| G17 / G18 / G19 | Plane XY tool Z / XZ tool Y / YZ tool X (p. 2-1, 6-2) | Simulated; a program in G18 only is drawn with the tool along Z (vertical head, below) | ✅ |
| G22 / G23 | Call of a macro / a part program by N= (p. 9-7, 9-2) | Simulated: from the same file (%MM, %PM) or a file next to it named after the number; the M30 of a program called with G23 goes back to the calling one | ✅ |
| G25 / G26 | Feed override on / fixed at 100 % (p. 5-30) | Accepted | ✅ |
| G27 / G28 | INPOSITION and positioning logic (I3= I4= I5=) back to default / set (p. 5-31 – 5-32) | Accepted; the I5= switch for the positioning logic is not read (a note) | ⚠️ |
| G29 | Jump to N= when the E parameter is above 0, which then goes down by K, or by 1 (p. 9-11) | Simulated | ✅ |
| G40 | Cancels compensation; also by a cycle definition and by G79 (p. 6-14, 8-6). Alone in its block: the tool ends at right angles to the contour; with a move: it leaves from where the offsets of the last move and of this one meet (p. 6-15) | Simulated | ✅ |
| G41 / G42 | Contouring compensation; starts at the intersection of the offset first move and the next one, also on an arc, whose centre is worked out again (p. 6-9 – 6-12) | Simulated; outside a corner the tool goes on to where the offsets meet, and round it on an arc when the path turns by more than 90° (p. 6-10 – 6-11; the control has a machine constant for the angle) | ✅ |
| G41 / G42, tool too large | An inside arc smaller than the tool: an error, the program stops. Between two sides with less room than the tool it does not stop: a straight bottom is run backwards, and an arc in its programmed direction, so nearly the whole circle, through the part (p. 6-21) | Simulated: the path as the control runs it, with an error that says so; after an arc smaller than the tool the path is drawn as if it went on | ✅ |
| G43 / G44 | TO / PAST, modal with G40–G42: each programmed axis ends the radius before / past its coordinate, the other axis stays; both axes: along the move; G40 takes the tool tip back onto the programmed point (p. 6-7 – 6-8) | Simulated (G0 / G1; an arc with it is drawn on the programmed path, with a warning) | ✅ |
| G41 / G42 after G43 / G44 | Enter the contour from the approach point (p. 6-13) | Simulated | ✅ |
| G45, G46, G47, G49, G50, G145, G148, G149, G150 | Measuring with a probe (p. 11-1 –) | Left out | ❌ |
| G51 / G52 | Ignore / activate the PRESET AXIS datum point of the mounting; cancel G92 / G93 (p. 4-5) | The datum point is set on the machine: the program stays where it is drawn, with a note; the G92 / G93 shift is cancelled | ⚠️ |
| G53 | Cancel the stored zero offsets (machine zero) (p. 4-4) | The machine zero is not known: the program stays where it is drawn, with a note; G92 / G93 cancelled | ⚠️ |
| G54–G59 | Stored zero offsets; cancel G92 / G93 (p. 4-4) | Simulated | ✅ |
| G64 / G63 | Geometric calculations on / off: elements given by an angle (B1=), a point on the line (I1=0, X1= Y1=), a parallel (I1=), a centre and a radius; tangents (R1=0, 1, 2), intersections (J1=1, 2), roundings and matching circles (G2 / G3 R, K1=), chamfers (G1 I) (chapter 10) | Simulated; blocks are worked out up to the next programmed point. Of two circles that fit the one with the shorter arc is taken without K1= (p. 10-40). A line that fits only against its B1= is drawn with a warning, as angles in the manual's own examples | ✅ |
| G66 / G67 | Tool length in the − / + direction of the tool axis (p. 6-5) | Not simulated (− assumed) | ❌ |
| G70 / G71 | Inch / metric (p. 9-1) | Simulated | ✅ |
| G72 / G73 | Mirror image (X-1 Y-1 Z-1) and scaling (A4=) about the program datum, off / on; later datum shifts are mirrored and scaled too (p. 9-13 – 9-18). Machine constants choose factor or percentage, and whether the tool axis is scaled | Simulated; A4= from 10 on is read as a percentage, the tool axis is not scaled | ⚠️ |
| G74 | Rapid to a position related to the reference point R, the datums left out for this block (p. 5-3) | Z as a move home, X / Y left out, with a message | ⚠️ |
| G77 | Cycle on a circle: centre, R, I first angle, J how many, K last angle; counter-clockwise (p. 8-13); pockets turned from the radius by B1= (p. 8-28) | Simulated | ✅ |
| G78 | Names a point P1–P255; G0, G1 and G79 take up to 10 of them in a block, G2, G3, G77, G92, G93 one (p. 3-17) | Simulated | ✅ |
| G79 | Runs the last cycle at X Y; the tool axis word (Z) is the surface; G40 automatic; afterwards a move in the plane alone goes to that Z too (p. 8-6 – 8-7) | Simulated, including the move onto the surface after it | ✅ |
| G81, G83–G86 | Drilling, deep hole, tapping, reaming, boring: Y clearance from the surface, Z depth from the surface, B extra retract from the clearance, X dwell (p. 8-1 – 8-6) | Simulated | ✅ |
| G83 | K first step, smaller by I each time, constant I steps below I (I0: all K); J0 back to the clearance and down again to the clearance above the last depth; J other than 0: back by J (p. 8-3 – 8-5) | Simulated | ✅ |
| G84 | Tapping with J the pitch, I revolutions of slowing down (p. 8-5) | Simulated (feed = J × S) | ✅ |
| G87 | Rectangular pocket X Y, corners R, depth Z, clearance B, layers K, step I % of the tool diameter, J-1 clockwise (p. 8-17) | Simulated: rectangles from the inside out, the contour last, no finishing cut; I left out (a machine constant) is drawn as 75 % | ✅ |
| G88 | Groove: the longer of X and Y is its direction and the sign its side of the entering point; to and fro through the middle, then round the sides (p. 8-21) | Simulated; one wider than three tool diameters gets a warning: a ridge is left | ✅ |
| G89 | Circular pocket R, circles from the middle out (p. 8-25) | Simulated | ✅ |
| B1= with G79 | Turns the pocket or groove (p. 8-28) | Simulated | ✅ |
| G92 / G93 | Zero shift from the last datum / from the mounting datum C; with B4= the axes are turned about the new datum, by more / to an angle (p. 4-6, 9-19) | Simulated; a shift while the axes are turned, which the control does not allow, gets a warning | ✅ |
| G94 / G95 | Feed per minute / per revolution (p. 5-29) | Simulated: G95 times the spindle speed S | ✅ |
| G98 / G99 | Graphics window / material dimensions (p. 11-14 – 11-16) | G99: the blank is the automatic stock when the program cuts into it; G98 left out | ✅ |
| M0, M1, M30 | Stop, optional stop, end (p. 7-5) | Simulated | ✅ |
| M3, M4, M5, M7, M8, M9, M19 | Spindle, coolant (p. 7-5) | Simulated; coolant accepted | ✅ |
| M13, M14 | Spindle clockwise / counter-clockwise with coolant 1 (p. 7-5) | Simulated as M3 / M4 | ✅ |
| M6 | Tool change: first at rapid to the change position; from there an axis moves only when it is programmed (p. 7-8) | Simulated | ✅ |
| M66 | Tool change by hand, where the tool stands: no way to the change position (p. 7-8) | Simulated: the new tool goes on from the same place | ✅ |
| M67 | Another edge of the same tool: length and radius of T from here on, no change (p. 7-9) | Simulated: the same as a new tool from the same place | ✅ |
| M25–M28 | Probe and tool measuring (p. 7-5) | Not simulated | ❌ |
| M41–M44 | Speed ranges (p. 7-5) | Nothing to show | ✅ |
| G141 | 3D tool correction (p. 6-21) | Not simulated | ❌ |
| G196–G199 | Drawings for the screen of the control: G197 / G198 begin a contour, G199 the window, G196 the end (table 2.-1, p. 2-3) | Left out: nothing is cut from the first of them to G196 | ⚠️ |
| G180 | Machine coordinates again, as at the start of a program (p. 3-20) | Nothing to show | ✅ |
| G182 | The plane of a cylinder's surface (p. 3-20, 13-3) | Not simulated | ❌ |
| G18 with the tool along Y (vertical head) | G18 = XZ plane with the tool along Y (table 2.-1); G2 / G3 seen from +Y (p. 5-15). Programs have it so: Y the tool axis, Z = −Y of the part, arcs X / Z with I / K | Simulated in a turned frame (a rotation, so arcs keep their direction): drawn with the tool along Z, the program's Y as Z and Z as −Y (a program with G18 only) | ✅ |
| E parameters | E1=… also beside moves, any word as X=E1 or X=-E1; + − * : ^, sin cos tan asin acos atan sqrt abs int, pi, relations (p. 9-3 – 9-6, 12-1 – 12-9) | Simulated; a parameter that has no value in the program (it may be set on the control) is an error | ✅ |
| Polar coordinates | B2= L2= from the datum, B1= L1= from the start point, one coordinate with B1=, arc centre B3= L3= (p. 3-8 – 3-17, 5-17) | Simulated | ✅ |
