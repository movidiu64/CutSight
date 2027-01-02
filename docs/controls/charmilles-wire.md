# Charmilles Robofil wire EDM (2020 / 4020 / 6020), ISO

Sources: Charmilles Technologies, ISO programming for the Robofil wire machines, 4 939 420/F of 14.02.1996
(definitions of the words, list of the G and M functions, format and ISO codes); the pocket guide
*Robofil 2020 • 4020 • 6020, Guide de poche* (p. 12–14: G, M and other words); machine practice.
Rows the manual does not settle stay ❔.

| Item | On the control | CutSight | Status |
|---|---|---|---|
| G00–G03, G90 / G91 | Rapid, linear, arcs clockwise / counter-clockwise; absolute / incremental values; G01 and G90 are in force at the start (guide p. 12) | Simulated | ✅ |
| I / J | Centre of the arc: in G90 its absolute coordinates, kept from the last arc when left out (0 at the start); in G91 added to the start point (definitions of I and J) | Simulated | ✅ |
| Numbers without a point | With the implicit decimal point, 3 digits after the point are understood: X2000 = X2.000 mm (format X+053; in inches +044). The first line sets the format: G92X0Y0 the implicit point, G92X0.000Y0.000 numbers as written (machine practice) | From the G92 line (or the first coordinates): without points, numbers without a point in 0.001 mm (0.0001 in), A and F the same way; with points, as written. A number with a point is always read as written | ✅ |
| G70 / G71 | Inch / millimetre input, G71 at the start (guide p. 12) | Simulated | ❔ |
| G92 X Y | Origin: the position of the wire in the program's coordinates; H, W and R may be in the block (definitions of X, Y) | Simulated | ✅ |
| G40 / G41 / G42, D | Offset off / left / right; D (1 to 3 digits) is the register of the machine's offset table (definition of D); the values come from the machining technology, not the program | Every D: half the wire diameter plus the gap from Tools. The wire is Ø0.25 unless a comment of its own such as (D0.30) or Tools gives another | ⚠️ |
| G38 / G39 | Change of offset and / or taper at the start / end of a segment (guide p. 12) | The new D or A applies from the block on | ⚠️ |
| G43 | Signed offset from the D register (guide p. 12) | Not simulated: the programmed path, with a message | ❌ |
| G27 / G28 / G29 / G30, A | Normal mode (cancels G28–G32); taper with constant angles / sharp corners / constant radii. A is the angle in degrees, positive with the upper guide to the right seen in the direction of travel, absolute in G90 and G91, only after G28 / G29 / G30 and in G00–G03, G38, G39 (definition of A) | Taper drawn: the other face at H beside the reference plane, the walls lean; corners as with G29. A side with A0 between leaning ones stays upright. A corner that closes up on the other face is an error. An angle in the same cut as U / V or G32 is left out, with a warning | ⚠️ |
| W, H | W: reference plane above the part's lower face, where the wire pivots and the size is held, only in the first G92; H: the part height, in G92 or a move block (definitions of W, H) | Stock from the lower face (Z0) to H, in the units in force at their line; the taper pivots at W | ✅ |
| R | Distance from the reference plane up to the secondary plane, in a G92, G27 or G32 block (definition of R) | The other face of the part (H) is on the line through both planes. Without R the other face is taken for the secondary plane, with a message | ✅ |
| U / V | How far the wire is from upright on the secondary plane, in G90; added to the last value in G91; kept when left out. Only in G27 and with G00 / G01 (definitions of U, V) | Simulated, also in a block without X / Y. With an arc or in another mode: an error, left out | ✅ |
| G32, C, K, X, Y | Twist mode, until G27–G30: the shape on the secondary plane is the programmed one turned by C (degrees, positive counter-clockwise, same in G90 and G91), scaled by K (1 unless written) and shifted by X / Y (definitions of C, K, X, Y) | Simulated: turned and scaled about the program zero; arcs stay arcs. C is kept from an earlier G32 | ✅ |
| G32 with G41 / G42 | The pages at hand do not say how the offset works in twist mode | The same offset on both shapes | ❔ |
| G04 F | Pause of F seconds (definition of F) | Simulated (time) | ✅ |
| Z | Height of the upper wire guide above the lower one, only alone in a G00 block; the wire upright (definition of Z) | The wire does not move: left out with a note | ✅ |
| G45 / G46 | Normal intersection / automatic rounding of the outside corners on the offset path (guide p. 12) | G45 accepted; G46: the corners drawn as programmed, with a note | ⚠️ |
| G48 / G49 | Wire inclination on entry / exit for the slug catch (guide p. 12) | Not simulated, with a note | ❌ |
| G60 / G61, G62 / G63, Q | Corner strategy (small radii) on / off; start / end of external interpolation, Q its approximate curvature radius (guide p. 12, definition of Q) | Accepted: the path as programmed | ❔ |
| E | Machining regime from the table of regimes (definition of E) | Accepted | ✅ |
| M00 / M01 / M02 | Stop, conditional stop, end of program (guide p. 13) | Simulated. What stands after the end and is not called (G92 with W and H, units, M06) does not count, with a note | ✅ |
| M03–M94, M101–M148 | Machine functions: wire drive, flushing, machining on / off, tank, pallet, outputs (guide p. 13) | Accepted | ✅ |
| M06 / M12 | Automatic threading / automatic wire cut (guide p. 13) | With an M06 in the program, the moves before it do not cut; after M12 neither. A contour with G41 / G42 before the first M06 or M12 is taken as cut with a wire threaded by hand, with a warning | ❔ |
| N, :n | Block number (word list) | Accepted | ✅ |
