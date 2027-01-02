# Haas lathes (NGC control)

Source: Haas Lathe Operator's Manual, Next Generation Control, 96-8910 rev. V, December 2025 (haascnc.com): G codes p. 315–428, M codes p. 431–458. The lists of the codes are whole here, so a code that is in no row
does not exist on the control: it is an error in the program, and its block is left out.
Haas follows Fanuc in most of what is not listed here; see [fanuc-lathe.md](fanuc-lathe.md). Only what is particular to Haas,
or was checked in its manual, is listed.

## G codes

| Code | On the control | CutSight | Status |
|---|---|---|---|
| G01 | Straight line at feed; I or K a chamfer at its end, R a round, A the angle of the line | Simulated | ✅ |
| G04 | Dwell: P with a point in seconds, without a point in ms (p. 331) | Simulated | ✅ |
| G00 | Rapid (p. 321) | Drawn as a straight line; the checks try the way with corners too | ⚠️ |
| G02 / G03 | Arc clockwise / counter-clockwise: I and K from its start, or R (p. 329) | Simulated | ✅ |
| G09, G61, G64, G103, G187 | Exact stop, look-ahead, smoothness (p. 332, 350, 390, 407) | Nothing to show: the path is the same | ✅ |
| G10 | Set offsets: L2 / L20 work, L10 tool geometry and L1 or L11 wear, with Q and R (p. 332) | Work offsets, the nose radius R and the tip direction Q; the lengths of the tools stay on the machine | ⚠️ |
| G12, G13 | Circular pocket with a driven tool, in G17 (p. 333) | Not simulated | ❌ |
| G18 | ZX plane, the plane of a lathe (p. 337) | Simulated | ✅ |
| G20 / G21 | Inch / mm (p. 337) | Simulated | ✅ |
| G28 | Return to the machine zero, through the point given (p. 337) | Home is drawn outside all that the program does | ⚠️ |
| G29 | Return from the reference point: through the point of the last G28 to the point given (p. 338) | Simulated | ✅ |
| G31 | Skip: feed until a signal comes (p. 338) | Drawn to the programmed end, without cutting, and the straight way back out of it is no contact, with a message. The tip may touch what it comes to; the shank and the holder are checked against the stock, the fixture and the chuck: an error before the tip can have touched the stock, a warning after it. #5061 and #5062 are that end, as if no signal came, with a warning; an alarm (#3000) or a jump that depends on them is told as such, and does not end the simulation; an alarm that comes either way does. An IF … GOTO whose way without a signal ends only in an alarm goes the other way, as if the signal had come, and a GOTO whose target comes from the signal goes to that of the programmed end, both with a warning. Without F in its block, or with G41 / G42 on, which Haas does not want: a warning. | ⚠️ |
| G32 | Threading at the lead F; Q is the angle at which it starts, for threads with several starts (p. 339) | Simulated | ✅ |
| G40 / G41 / G42 | Tool nose compensation (p. 341) | Simulated as on Fanuc | ✅ |
| G43 | Tool length + (p. 342) | Accepted: the path shows the tip | ⚠️ |
| G47 | Text engraving with a driven tool (p. 343) | Not simulated | ❌ |
| G50 | With S the highest spindle speed for G96 (p. 349) | Simulated | ✅ |
| G52 | Local coordinate system (p. 350) | Simulated | ✅ |
| G53 | Machine coordinates, this block (p. 350) | Drawn as a move home | ⚠️ |
| G54–G59 | Work offsets (p. 350) | Simulated | ✅ |
| G110, G111, G114–G129 | Work offsets #7–#24: G110 = G154 P1, G111 = G154 P2 (p. 394, 396) | Simulated; G114 = G154 P5 … by their numbers | ✅ |
| G154 | Work offsets P1–P99 (p. 396) | Simulated | ✅ |
| G65 | Macro call (p. 351); I, J and K more than once, and L, as on the mill | Simulated | ✅ |
| G66 / G67 | Macro after every block that moves / off (p. 352) | Simulated | ✅ |
| G68 / G69 | Rotation on / off (p. 354) | Not simulated: drawn as programmed | ❌ |
| G70 | Finishing along the blocks P to Q; they may call a subprogram, also in G71–G73 (p. 355) | Simulated, with the subprograms as a part of the figure. With a call in the block Q itself the cycle is left out, with an error | ✅ |
| G71 | Roughing along Z to the figure P–Q, all in one block: D depth, U and W left for finishing (p. 357) | Simulated; also with two blocks, as on Fanuc | ✅ |
| G72 | Roughing along X to the figure P–Q: D depth (p. 359) | Simulated | ✅ |
| G73 | Repeats the figure P–Q, nearer each time: I and K how far off, D how often (p. 363) | Simulated | ✅ |
| G74 | Pecking along Z: K peck, I step in X, D relief in X before the way back, a radius (p. 365) | Simulated | ✅ |
| G75 | Pecking along X: I peck, K step in Z, D relief in Z before the way back (p. 368) | Simulated | ✅ |
| G76 | Threading in several cuts: K height, D first cut, A angle (0 without it), I cone, F lead, Q start angle, P1–P4 how the cuts go: on one flank or on both in turn, with equal chips or equal depths (p. 371) | Simulated; without the finish allowance of Setting 289 (86 on older controls), which is not in the program, and P1 when P is missing (Setting 232) | ✅ |
| G80 | Drilling cycle off (p. 374) | Simulated | ✅ |
| G81 | Drilling; R is a position in Z (p. 375) | Simulated | ✅ |
| G82 | Drilling with dwell P (p. 375) | Simulated | ✅ |
| G83 | Pecking: Q peck, or a first peck I that gets smaller by J down to K (p. 377) | Simulated | ✅ |
| G84 | Tapping (p. 379) | Simulated | ✅ |
| G85 / G89 | Boring, out at feed (p. 382, 384) | Simulated | ✅ |
| G86 | Boring, spindle stop, out at rapid (p. 383) | Simulated | ✅ |
| G90 | Turning cycle; I for a cone (p. 384) | Simulated | ✅ |
| G92 | Threading cycle; I for a cone (p. 386) | Simulated, with the run-out of settings 95 and 96 as they are at first: one lead at 45° | ✅ |
| G94 | Facing cycle; K for a cone (p. 387) | Simulated | ✅ |
| G96 / G97 | Constant cutting speed / fixed spindle speed (p. 389) | Simulated, for the time | ✅ |
| G98 / G99 | Feed per minute / per revolution (p. 390) | Simulated | ✅ |
| G100 / G101 | Mirror of X or Z off / on (p. 390) | Not simulated: drawn as programmed | ❌ |
| G390 / G391 | Absolute / incremental positions (p. 428) | Simulated | ✅ |
| G170 / G171 / G172 | X as set in the control / as a radius / as a diameter (p. 405) | Simulated, for X and U from the block on, until another of them or the end of the program. G170: Setting 285 is not known, a diameter is taken, with a note. U of G71–G73 is assumed to be a radius too after G171, with a note. #5001, #5041 and #5061 read while G171 is on are assumed to be diameters, with a warning: the manual does not say | ⚠️ |
| G156 | Broaching cycle (p. 398) | Not simulated | ❌ |
| G167 | Changes a setting of the control: P which, Q its value (p. 404) | Not simulated: the settings are not known here | ❌ |
| G184 | Left-hand tapping (p. 405) | Simulated | ✅ |
| G211, G212 | Tools measured with a probe (p. 413) | Not simulated | ❌ |
| G234 | Tool centre point control (p. 414) | Not simulated: the moves are drawn as programmed | ❌ |
| G250 / G251 | Scaling off / on (p. 424) | Not simulated: drawn as programmed | ❌ |
| G254 / G255 | Dynamic work offset on / off (p. 425) | Not simulated: the moves are drawn as programmed | ❌ |
| G266 | Rapid of one axis to a machine position at a part of the speed: P which axis, I where, E per cent (p. 426) | Not simulated | ❌ |
| G268 / G269 | Tilted plane on / off, for a head that swivels (p. 427) | Not simulated | ❌ |
| G280 / G281 | Safe run off / on (p. 428) | Nothing to show | ✅ |
| G17 / G19 | The planes X/Y on the face and Y/Z on the side, for driven tools with Y | Simulated | ✅ |
| G95 | Rigid tapping of the face with a driven tool (p. 388) | Simulated | ✅ |
| G107 | Cylindrical mapping: Y runs round a cylinder of radius R or diameter Q; G107 alone ends it (p. 393) | Simulated | ✅ |
| G112 / G113 | X and Y on the face of the part, as on a mill, on / off; X is a radius (p. 252, 394) | Simulated | ✅ |
| G186 | Rigid tapping of the side with a driven tool, for G and M threads (p. 406) | Simulated | ✅ |
| G195 / G196 | Tapping along X with a driven tool, right / left (p. 408) | Simulated | ✅ |
| G241 | Drilling of the side along X; R is a diameter (p. 416) | Simulated | ✅ |
| G242 / G243 | Drilling of the side with dwell / in pecks with Q, or I, J, K (p. 417) | Simulated | ✅ |
| G245 / G246 / G249 | Boring of the side: out at feed / with a stop / with a dwell (p. 420) | Simulated | ✅ |
| G14 / G15 | The second spindle takes the place of the main one, with Z in a mirror (Z− into the part), and M03, M04, M05 and M19 for it; back with G15, M30 or a reset (p. 336) | Simulated: the part stands still in the view and the tools work from its other end. Where its zero is on the part is assumed at the cut-off, with a message; a `CUTSIGHT G55` comment says it | ✅ |
| G198 / G199 | The two spindles no longer turn together / turn together, before the part is cut off (p. 409) | Read; a cut-off in both chucks without it gets a warning | ✅ |
| G200 | Index on the fly: the turret turns while the slides move, X Z and U W (p. 411) | Shown as a tool change where the tool stands, then the rapid to X and Z, with a message | ⚠️ |
| G105 | Bar feeder (p. 391) | Left out with a message | ❌ |
| B | The axis of the second spindle; B+ goes to the right (p. 257) | Simulated: its chuck comes to the part and goes away with it, or pulls the bar out of the open main chuck. B0 is taken for its home, with a message | ⚠️ |

## M codes and T

| Code | On the control | CutSight | Status |
|---|---|---|---|
| T101 | Tool 1 with offset 1; the offset is taken with the tool | Simulated | ✅ |
| M97 | Call of a local subprogram by its block number | Simulated | ✅ |
| M00, M01, M02, M30 | Stop, optional stop, end (p. 434–438) | Simulated | ✅ |
| M03, M04, M05, M08, M09 | Spindle, coolant (p. 435) | Simulated; coolant accepted | ✅ |
| M299 | End of the program, or the next part from the loader (p. 455) | Simulated as the end, as M30 | ✅ |
| M96 | Jump to block P if an input is off (p. 443) | Not simulated: the program goes on with the next block | ❌ |
| M109 | Question to the operator, the answer goes into a variable (p. 446) | Not simulated: the variable stays empty | ❌ |
| M300 | Sequence of a robot or loader (p. 456) | Not simulated | ❌ |
| M12, M13, M31, M33–M39, M88, M89, M112, M113, M158, M159, M183, M184, M334, M335, M373, M374, M388, M389 | Air, chips, parts catcher, coolant, mist (p. 436–458) | Nothing to show | ✅ |
| M17, M18, M38, M39, M41–M44, M114, M115, M138, M139, M170, M171, M174, M175, M214, M215, M219 | Way round of the turret, gear, brakes, chuck pressure, speed that varies (p. 436–455) | Nothing to show | ✅ |
| M51–M56, M59, M61–M66, M69, M121–M126, M129 | Outputs of the machine: what is connected to them is the shop's own (p. 439–449) | A note: what they switch is not known | ✅ |
| M78, M79, M85, M86, M90, M91, M95, M104, M105, M130, M131 | Probe, doors, clamps, sleep, pictures (p. 441–450) | Nothing to show | ✅ |
| M146, M147 | Steady rest closed / open (p. 452) | Nothing to show: the rest is not drawn | ⚠️ |
| M21 / M22 | Tailstock forward / back | Simulated, for the check against a TAILSTOCK in a comment | ✅ |
| M321 / M322 | Tailstock and quill forward / back, to P (p. 456) | Simulated as M21 / M22 | ✅ |
| M133 / M134 / M135 | Driven tool forward / reverse with P rpm / stop (p. 451) | Simulated | ✅ |
| M154 / M155 | C axis on / off, in the examples of the manual | Read; C can also be used without them | ✅ |
| M14 / M15 | Brake of the spindle on / off (p. 436) | Nothing to show | ✅ |
| M19 | Orients the spindle: to 0, or with P or R to an angle (p. 437) | Simulated | ✅ |
| M23 / M24 | Run-out at the end of a thread on / off | Simulated | ✅ |
| M98 / M99 | Subprogram call and return | Simulated | ✅ |
| M110 / M111 | The second spindle's chuck closes / opens (p. 436) | Simulated: it is there for the check of the tools while it holds the part | ✅ |
| M10 / M11 | The main chuck closes / opens (p. 436) | Simulated with a second spindle | ✅ |
| M143 / M144 / M145 | Second spindle forward / reverse with P rpm / stop (p. 452) | Read; while G14 is on they are an alarm on the control (p. 336), and an error here | ✅ |
| M119 | Orients the second spindle (p. 449) | Nothing to show; an alarm while G14 is on (p. 336), and an error here | ✅ |
| Spaces inside a number (`Z- 5`, `X1 0.5`) | The manual does not say it | Read as on Fanuc, with a message; a warning on each line with a space between the digits, for a letter may be missing there | ❔ |
