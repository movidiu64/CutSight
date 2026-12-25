# Haas lathes (NGC control)

Source: Haas Lathe Operator's Manual, Next Generation Control, 96-8910 rev. V, December 2025 (haascnc.com): G codes p. 327–426.
Haas follows Fanuc in most of what is not listed here; see [fanuc-lathe.md](fanuc-lathe.md). Only what is particular to Haas,
or was checked in its manual, is listed.

## G codes

| Code | On the control | CutSight | Status |
|---|---|---|---|
| G01 | Straight line at feed; I or K a chamfer at its end, R a round, A the angle of the line | Simulated | ✅ |
| G04 | Dwell: P with a point in seconds, without a point in ms (p. 331) | Simulated | ✅ |
| G32 | Threading at the lead F; Q is the angle at which it starts, for threads with several starts (p. 339) | Simulated | ✅ |
| G40 / G41 / G42 | Tool nose compensation (p. 341) | Simulated as on Fanuc | ✅ |
| G50 | With S the highest spindle speed for G96 (p. 349) | Simulated | ✅ |
| G53 | Machine coordinates, this block (p. 350) | Drawn as a move home | ⚠️ |
| G65 | Macro call (p. 351) | Simulated | ✅ |
| G70 | Finishing along the blocks P to Q (p. 355) | Simulated | ✅ |
| G71 | Roughing along Z to the figure P–Q, all in one block: D depth, U and W left for finishing (p. 357) | Simulated; also with two blocks, as on Fanuc | ✅ |
| G72 | Roughing along X to the figure P–Q: D depth (p. 359) | Simulated | ✅ |
| G73 | Repeats the figure P–Q, nearer each time: I and K how far off, D how often (p. 363) | Simulated | ✅ |
| G74 | Pecking along Z: K peck, I step in X, D relief (p. 365) | Simulated | ✅ |
| G75 | Pecking along X: I peck, K step in Z, D relief (p. 368) | Simulated | ✅ |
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
| M21 / M22 | Tailstock forward / back | Simulated, for the check against a TAILSTOCK in a comment | ✅ |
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
