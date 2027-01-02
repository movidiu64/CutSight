# Fanuc wire EDM (ROBOCUT and older tape-cut controls)

Sources: US patent 4 703 146 (Fanuc Ltd, *Wire EDM taper cutting method using path data of two planes of a workpiece*):
G92 with I, U / V, K / L of an arc; programs that owners of Fanuc wire machines published on forums (practicalmachinist.com
thread 418233, cncarena.com threads 318990, 338862, 362153 and 365723), read in December 2026.
**No operator's manual of a Fanuc wire control has been read yet**: a row is ✅ only where the patent settles it or several
independent programs agree; the others stay ❔.

| Item | On the control | CutSight | Status |
|---|---|---|---|
| G00–G03, G90 / G91, G20 / G21 | Rapid, linear, arcs with I / J from the start point; absolute / incremental; inch / millimetre | Simulated | ✅ |
| G92 X Y I J | The start point, and the part's planes: I the distance from the program plane to the auxiliary plane, the other face of the part (positive: above it), J the height of the program plane | Stock and planes from the first G92 with I, in the units in force at its line, without what stands after the end of the program and is not called; other planes later in the program get a warning | ✅ |
| G40 / G41 / G42, D | Offset off / left / right, by the register D; 0 without a D | A register the program does not set: half the wire diameter plus the gap from Tools; the wire is Ø0.25 unless a comment of its own such as (D0.30) or Tools says otherwise. Each D is a pass in the operations list | ✅ |
| G10 P R | Offset register P gets the value R; G10 with other words gives the control other data, such as cutting conditions | P with R simulated; other data left out with a warning. No word of the block moves the wire or changes D and F | ❔ |
| S | Cutting condition of the pass | Accepted | ✅ |
| G50 / G51 / G52, T | Taper off / to the left / to the right seen in the direction of travel; T the angle in degrees, 0 brings the wire upright | Simulated; the size is held on the program plane. A side with T0 between leaning ones stays upright. A corner that closes up on the other face is an error. An angle in the same cut as U / V is left out, with a warning | ❔ |
| U / V | How far the wire is on the auxiliary plane from its point on the program plane, along X / Y | Simulated, also in a block without X / Y; a value left out is kept. In G91 too the whole distance, with a message | ✅ |
| K / L with G02 / G03 | How far the arc's centre on the auxiliary plane is from the one on the program plane | Simulated. Left out: the arc is about the same axis, or moved with the wire, whichever fits U / V | ✅ |
| M60 / M50 | Thread / cut the wire | With an M60 in the program, the moves before it do not cut; after M50 neither. A contour with G41 / G42 before the first M60 or M50 is taken as cut with a wire threaded by hand, with a warning | ✅ |
| M98 P L, M99 | O program P, L times; return | Simulated, also from a file next to the program | ✅ |
| M15 P | Taper mode: 0 straight, 1 an angle, 10 / 11 two contours | Accepted: T and U / V decide | ❔ |
| Other M codes, B, H, W | Tank, flushing, conditions, corner control | Accepted | ❔ |
| G70–G89 | Positioning by touch (edges, corners, centres) | Not simulated, with a warning: the positions are found on the machine | ❌ |
| Numbers without a point | X1000 may be 1 mm or 1000 mm, as set on the machine | Read as written, X1000 = 1000 mm | ❔ |
| Spaces inside a number (`Y- 5`, `X1 0.5`) | No manual; on other Fanuc controls the spaces are taken out (B-64604EN/01, J.3, p. 1698) | Read so; a warning on each line with a space between the digits, for a letter may be missing there | ❔ |
