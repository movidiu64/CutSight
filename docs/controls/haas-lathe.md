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
| G95, G107, G112 / G113, G195 / G196, G241–G249 | Driven tools, C and Y (p. 388–423) | Left out with a message | ❌ |
| G14 / G15, G198–G200, G105 | Second spindle, index on the fly, bar feeder | Left out with a message | ❌ |

## M codes and T

| Code | On the control | CutSight | Status |
|---|---|---|---|
| T101 | Tool 1 with offset 1; the offset is taken with the tool | Simulated | ✅ |
| M97 | Call of a local subprogram by its block number | Simulated | ✅ |
| M21 / M22 | Tailstock forward / back | Simulated, for the check against a TAILSTOCK in a comment | ✅ |
| M23 / M24 | Run-out at the end of a thread on / off | Simulated | ✅ |
| M98 / M99 | Subprogram call and return | Simulated | ✅ |
