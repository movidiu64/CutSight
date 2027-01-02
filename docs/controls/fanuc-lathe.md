# Fanuc lathes (0i-F)

Source: FANUC Series 0i-MODEL F Operator's Manual, For Lathe System, B-64604EN-1/01: G code list p. 12–15, threading p. 24–,
canned cycles p. 35–100, drilling cycles p. 92–106, chamfering and corner R p. 129–, direct drawing dimensions p. 136–, tool offset
p. 142–147, nose radius compensation p. 153–. Codes that work as on a mill (macros, subprograms, G10, G65) are in
[fanuc-mill.md](fanuc-mill.md). Rows marked 🔸 are known only from how programs are written.

X and U are diameters; I, K, R and the depths of the cycles are radius values. The path shown is that of the imaginary tip, the
point that the program gives. The codes are those of G code system A; system B is found from its own codes, with a message, and read too.

## G codes

| Code | On the control | CutSight | Status |
|---|---|---|---|
| G00 | Rapid, each axis at its own speed or in a straight line (parameter 1401 LRP, p. 365) | Drawn as a straight line; the checks try the other way too | ⚠️ |
| G01 | Straight line at feed; I, K, C or R at its end cut a corner | Simulated | ✅ |
| G02 / G03 | Arc clockwise / counter-clockwise, seen with X up and Z to the right; I and K from its start, or R | Simulated | ✅ |
| I / K / C / R in a G01 block | Chamfer or round between a move along Z and one along X (p. 129) | Simulated | ✅ |
| ,C / ,R in a G01 block | Chamfer or round between any two lines (p. 129) | Simulated | ✅ |
| ,A in a G01 block | Angle of the line, instead of X or Z; two such lines meet where they cross (p. 136) | Simulated | ✅ |
| G04 | Dwell: X or U in seconds, P in ms | Simulated | ✅ |
| G04.1, G05.1, G05.4, G08, G09, G61, G62, G63, G64 | How exactly the machine keeps to the path: look-ahead, exact stop (common p. 83) | Nothing to show: the path is the same | ✅ |
| G10 | Set offsets: L2 / L20 work, P with X Z R Q a tool (P10001 and above the geometry) | Work offsets, the nose radius R and the tip direction Q; the lengths of the tools stay on the machine | ⚠️ |
| G10.6 | Tool retract and recover | Not simulated | ❌ |
| G11 | End of the data input of G10 L50 / L52 | Accepted | ✅ |
| C, H, Y | C turns the part to an angle, H by an angle; Y moves a driven tool beside the axis | Simulated: the part stands still in the view and the tool goes round it | ✅ |
| G07.1 | Cylindrical interpolation: `G07.1 C30.` from here on C runs round a cylinder of radius 30, flat as on a drawing; `G07.1 C0` ends it | Simulated as programs have it, with Z and C as the plane; also G107 | 🔸 |
| G12.1 / G13.1 | Polar interpolation on / off: X and C are the two axes of the face, as on a mill (p. 16); also G112 / G113 | Simulated. Whether X is a radius or a diameter there depends on the machine: from the arcs, from `(CUTSIGHT POLAR DIAMETER)`, otherwise a radius (p. 17) with a message | ⚠️ |
| G17 / G19 | The planes X/Y on the face and Y/Z on the side, for driven tools with Y | Simulated | ✅ |
| G18 | ZX plane, the plane of a lathe | Simulated | ✅ |
| G20 / G21 | Inch / mm | Simulated | ✅ |
| G22 / G23 | Limits of the travel: X Z and I K are the corners of a box, no move | Accepted; the box is not checked | ✅ |
| G25 / G26 | Watching the spindle speed off / on | Accepted | ✅ |
| G27 | Rapid to the point given, which must be the reference point (common p. 95–97) | The rapid is drawn; whether the reference point is there is not known (a note) | ✅ |
| G29 | From the reference position through the point of the last G28 to the point given (common p. 94) | Simulated | ✅ |
| G28.2, G30.2 | As G28 / G30, without the check at the end | Home as for G28 | ⚠️ |
| G28 / G30 | Return to the reference position through the point given; U0 W0 goes straight there | Home is drawn outside all that the program does | ⚠️ |
| G31 | Skip: feed until a signal comes | Drawn to the programmed end, without cutting, and the straight way back out of it is no contact, with a message. The tip may touch what it comes to; the shank and the holder are checked against the stock, the fixture and the chuck: an error before the tip can have touched the stock, a warning after it. #5061 and #5062 are that end, as if no signal came, with a warning; an alarm (#3000) or a jump that depends on them is told as such, and does not end the simulation; an alarm that comes either way does. An IF … GOTO whose way without a signal ends only in an alarm goes the other way, as if the signal had come, and a GOTO whose target comes from the signal goes to that of the programmed end, both with a warning. With G41 / G42 on: an error (alarm PS0035, common 4.6). | ⚠️ |
| G32 | Threading at the lead F, along Z, X or a cone (p. 24); Q is the angle at which it starts, for threads with several starts (p. 32) | Simulated; blocks one after the other are one thread | ✅ |
| G34 | Threading with a lead that changes by K each turn (p. 27) | Simulated, with the alarm for a lead that gets down to nothing (PS0313) | ✅ |
| G33 | System B: threading, as G32 of system A | Simulated | ✅ |
| G35, G36 | Threading on an arc (G36 with bit 3 of parameter 3405) | Not simulated | ❌ |
| G38, G39 | Compensation that keeps its vector; an arc round a corner (p. 153) | Not simulated | ❌ |
| G36 / G37 | Automatic tool offset by a probe | Left out: its result is only on the machine | ❌ |
| G37.1, G37.2 | Automatic tool offset in X / Z, the other numbers for it | Left out | ❌ |
| G40 / G41 / G42 | Nose radius compensation off, left, right, with the radius and the tip direction of the offset (p. 153) | Simulated, from G10, a CUTSIGHT comment or the comment of the tool; without a direction it is worked out from the side of the part along the cuts (not the way in), with a message; written between P and Q it is for G70 only, with a message (p. 61) | ✅ |
| G43.7, G44.7, G49, G49.1 | Tool offset as on a mill (bit 3 of parameter 5040) | Not simulated | ❌ |
| G50 | With S the highest spindle speed for G96; with X Z the coordinates of the place where the tool is | Simulated; at home it leaves the part where it is | ✅ |
| G50.1 / G51.1 | Mirror off / on (common §15.1) | Simulated for the second spindle only (Z0); any other is not simulated, with a message | ⚠️ |
| G50.2, G51.2, G250, G251, G50.4–G50.6, G51.4–G51.6 | Polygon turning, axes that move together | Not simulated | ❌ |
| G50.3 | Work coordinate system back to what it is without G50 and G52 (common p. 110) | Simulated | ✅ |
| G52 | Local coordinate system | Simulated | ✅ |
| G53 | Machine coordinates, this block | Drawn as a move home | ⚠️ |
| G54–G59 | Work offsets | Simulated | ✅ |
| G54.1 | Additional work offsets P1… | Simulated | ✅ |
| G65 | Macro call, with argument specification I or II as on the mill | Simulated | ✅ |
| G66 | Modal macro call: after every block that moves an axis, until G67 | Simulated | ✅ |
| G66.1 | Macro in place of every block that follows (common p. 331) | Not simulated: the blocks after it are drawn as they are written | ❌ |
| G67 | Modal macro call off | Simulated | ✅ |
| G68 / G69 | Mirror image for a double turret, or balanced cutting | Left out with a message | ❌ |
| G68.1 / G69.1 | Rotation on / off, or a system turned in space (common p. 242) | Not simulated | ❌ |
| G70 | Finishing along the blocks P to Q, with their own F and S (p. 74). No subprogram or macro call between P and Q, as in G71–G73 (§4.2.8, p. 88) | Simulated; with a call in the figure the cycle is left out, with an error | ✅ |
| G71 | Roughing along Z to the figure P–Q: U depth, R escape; U and W left for finishing; pockets when the first block has X and Z (p. 52) | Simulated, with the alarms for a figure that turns back (PS0064) or has a pocket in type I (PS0329) | ✅ |
| G72 | Roughing along X to the figure P–Q: W depth, R escape (p. 66) | Simulated | ✅ |
| G73 | Repeats the figure P–Q, nearer each time: U and W how far off, R how often (p. 70) | Simulated | ✅ |
| G74 | Pecking along Z, for deep holes and grooves in the face: Q peck, P step in X, R retract (p. 78) | Simulated | ✅ |
| G75 | Pecking along X, for grooves: P peck, Q step in Z, R retract (p. 80) | Simulated | ✅ |
| G76 | Threading in several cuts, on one flank: P finishing cuts, run-out and angle, Q least cut, R finishing cut; then P height, Q first cut, R cone, F lead (p. 82) | Simulated, also written in one block (K, D, A) | ✅ |
| G80 | Drilling cycle off | Simulated | ✅ |
| G83 / G87 | Drilling along Z / X, in pecks with Q; R is the distance from the start (p. 93); with C each block is a hole, K repeats it | Simulated, also with driven tools; an R that would go away from the hole is read as a position, with a message | ✅ |
| G84 / G88 | Tapping along Z / X (p. 97) | Simulated, also with driven tools | ✅ |
| G85 / G89 | Boring along Z / X, out at feed | Simulated | ✅ |
| G81, G82, G86 | Drilling as on a mill, in the other program format | Simulated | 🔸 |
| G81.1 | Oscillation of an axis | Not simulated | ❌ |
| G83.1, G83.5, G87.5 | Pecking with a short retract (p. 93) | Simulated as G83 / G87 | ⚠️ |
| G83.6, G87.6 | Pecking back to R (p. 93) | Simulated as G83 / G87 | ✅ |
| G84.2 | Rigid tapping in the format of series 10/11 | Simulated as G84 | ✅ |
| G77 / G78 / G79 | System B: the turning, threading and facing cycles (G90, G92, G94 of system A) | Simulated | ✅ |
| G90 | Turning cycle: in, along, out, back; R for a cone (p. 35). In system B: absolute positions | Simulated | ✅ |
| G91 | System B: incremental positions | Simulated | ✅ |
| G91.1 | Checks how far an incremental move may go | Accepted | ✅ |
| G92 | Threading cycle, with a 45° run-out (p. 37). In system B: as G50 | Simulated; the run-out is one lead, parameter 5130 of the machine can change it | ⚠️ |
| G92.1 | System B: as G50.3 of system A | Simulated | ✅ |
| G94 | Facing cycle; R for a cone (p. 43). In system B: feed per minute | Simulated | ✅ |
| G95 | System B: feed per revolution | Simulated | ✅ |
| G96 / G97 | Constant cutting speed S in m/min / fixed spindle speed S in rpm | Simulated, for the time; without G50 S the highest speed is assumed | ✅ |
| G96.1–G96.4 | Turning the spindle to an angle, as an axis | Not simulated | ❌ |
| G98 / G99 | Feed per minute / per revolution. In system B: drilling cycles back to the start level / to R | Simulated | ✅ |

## M codes and T

| Code | On the control | CutSight | Status |
|---|---|---|---|
| T0101 | Tool and offset in one number: tool 1 with offset 1; T0100 cancels the offset (p. 143) | Simulated; T1 is read as tool 1 with offset 1, with a message | ✅ |
| M98 / M99 | Subprogram call and return | Simulated | ✅ |
| M00, M01, M02, M30 | Stop, optional stop, end (common p. 192) | Simulated | ✅ |
| M03, M04, M05, M08, M09, M19 | Spindle, coolant, spindle at an angle, as nearly all builders have them | Simulated; coolant accepted | 🔸 |
| M13, M14 | A driven tool or the spindle turns, with coolant, on many machines | The spindle turns | 🔸 |
| M29 | Rigid tapping before G84 / G88 | Accepted | ✅ |
| M198 | Call of a program from outside the memory (common p. 593) | As M98, from a file next to the program | ✅ |
| M168 / M169, M68 / M69 | Not of Fanuc but of the builder: on DN Solutions / Doosan lathes the chuck of the right spindle closes / opens, and that of the left one (PUMA MX Programming Examples, p. 21–24). The right spindle moves with A, or B | Simulated, with a message | ⚠️ |
| M103 / M104 / M105, M203 / M204 / M205 / M206 | Not of Fanuc but of the builder: on DN Solutions / Doosan lathes the right spindle turns forward / backward / stops, and both spindles turn alike forward / backward / stop / are let go (PUMA MX Programming Examples, p. 21–24). M03 / M04 / M05 are always of the left one | Read in programs with M168 / M169: a cut with the right spindle stopped, or a cut-off in both chucks without M203, gets a warning. The codes of other builders are not known, which is said | ⚠️ |
| M210 / M211, M10 / M11 | Not of Fanuc but of the builder: the same on Mori Seiki NL lathes (contents of its programming manual, p. 192) | Simulated, with a message | 🔸 |
| Second spindle | Fanuc has no codes for it. In the examples of DN Solutions / Doosan the second side has a work offset of its own and Z+ into the part (p. 21–24) | Begins with another work offset once the second spindle has the part, or with `(CUTSIGHT SPINDLE 2)`. Whether Z+ or Z− goes into the part is seen from the cuts, or from `G51.1 Z0`. A message tells both | ⚠️ |
| Spaces inside a number (`Z- 5`, `X1 0.5`) | Spaces outside comments are taken out when a program is put in, so these are Z-5 and X10.5 (common J.3, p. 1698) | Read so; a warning on each line with a space between the digits, for a letter may be missing there | ✅ |
