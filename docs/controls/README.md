# Control specifications

One table per control: what each code means on the control, what CutSight does with it, and how sure we are.
The goal is that every behaviour of the simulator can be traced to a source, and that what is only assumed
is visible as such (also in the program, as *Assumption* and *Not simulated* messages).

| File | Control | Main source so far |
|---|---|---|
| [heidenhain-iso.md](heidenhain-iso.md) | HEIDENHAIN TNC 640, ISO (.i) and Klartext (.h) programs | TNC 640 ISO Programming User's Manual, 10/2018 (892909-27); Conversational Programming, 3/2014 |
| [haas-mill.md](haas-mill.md) | Haas mills (NGC) | Haas Mill Operator's Manual NGC, 96-8210 rev. U, December 2024 |
| [fanuc-mill.md](fanuc-mill.md) | Fanuc 0i-F / 31i-B milling | 0i-F Operator's Manual: machining centre volume (B-64604EN-2) and common volume (B-64604EN) |
| [philips-432.md](philips-432.md) | MAHO / Philips 432 | Programming Manual CNC 3460/700 (432 M700), 891025 |
| [linuxcnc.md](linuxcnc.md) | LinuxCNC | G-code, M-code and O-code pages of the LinuxCNC documentation (linuxcnc.org), December 2026 |
| [fanuc-lathe.md](fanuc-lathe.md) | Fanuc 0i-F lathes, G code systems A and B | 0i-F Operator's Manual, lathe volume (B-64604EN-1) |
| [haas-lathe.md](haas-lathe.md) | Haas lathes (NGC) | Haas Lathe Operator's Manual NGC, 96-8910 rev. V, December 2025 |
| [sodick-wire.md](sodick-wire.md) | Sodick wire EDM, LN2W | Sodick Wire EDM Training, LN1W / LN2W (2012) |
| [charmilles-wire.md](charmilles-wire.md) | Charmilles Robofil wire EDM, ISO | Robofil ISO programming, 4 939 420/F (1996); Robofil 2020 / 4020 / 6020 pocket guide |
| [fanuc-wire.md](fanuc-wire.md) | Fanuc wire EDM (ROBOCUT) | US patent 4 703 146 (Fanuc); programs published by owners of the machines. No operator's manual yet |

## Choosing the control

CutSight finds the control from the program: Heidenhain from `BEGIN PGM` (Klartext), `%name G71`, `N99999999 %…` or G2xx cycles
with `Q…=`; Philips from `%PM` or G79 with a G81–G89 cycle written with Y and Z; LinuxCNC from O-codes (`o100 sub`, `o<hole> call`), `#<names>`, G33.1, G59.1–G59.3
or G64 P; Haas from a code only
Haas has (G154, G187, G47, G150, G110–G129, M97); a Sodick wire program from its header (`H000 =`,
`C000 =`), TP / TN, or G92 with T84–T91; a Fanuc wire program from G92 with I, or T with G51 / G52, without Z or a tool change; a Charmilles Robofil wire program from G38 / G39 with G92 and no
S or T word. A lathe program is found by G96, G50 S, G28 U W, G70–G76 with P and Q, or tools
written as T0101 with moves in X and Z only; it is read for Haas when the tool has three digits (T101) or a cycle stands in one block (G71 with D), or with G170–G172.
Anything else is read as Fanuc / Haas, where the few words the
two read differently (G73 K, G04 P with a point, M97) are decided by their context, with a message.
The **Control** button in the viewer chooses one for the file instead; the choice is kept.

## Codes that are not simulated

The tables of the mills and lathes have every G and M code of the makers' lists, and the program reads them from there:

- A code that the control does not have is an error, and its block is left out. It never gets the meaning that it has on another control.
- A code with ❌ gets a warning that says what it does. Its block is left out, or, where the code only changes how the block's own
  X, Y and Z are reached, drawn without it.
- An M code that is in no list belongs to the builder of the machine. It gets a note once.
- When no control is known, the codes of Haas and Fanuc count, and one that neither has is a warning.

A test runs every code of every table and compares what it says with its mark.

## Status

| Mark | Meaning |
|---|---|
| ✅ | Matches the source; covered by a test |
| ⚠️ | Simulated in part or simplified; the program gets a message |
| ❌ | Not simulated: left out with a *Not simulated* message |
| 🔸 | Known from how programs for the control are written: the format is right; how the control runs it is not confirmed by the manual yet |
| ❔ | Simulated, but the behaviour is not confirmed by a source yet |

## Still to check

- **HEIDENHAIN**: the older cycles G83 / G85, which are in the Cycle Programming manual (read as programs have them).
- **Haas**: the way between the strokes in G150 pockets, the distances of G73 and G83 between pecks (Setting 22, fixed at 0.5 mm here), and U of the roughing cycles after G171.
- **Lathes**: the 45° run-out of G76 / G92 and the escape R of G71 / G72 when the program does not give them (parameters 5130 and 5133 of the machine), G71 with two axes in the first block on Haas, and G83 with an R written as a position.
- **Philips 432**: the angle from which an outside corner gets an arc (a machine constant; 90° here), what older versions of the control do at an inside arc smaller than the tool (the manual of version M700 says that it stops), the machine constants behind G73 A4= (factor or percentage, tool axis scaled or not) and I of G87 / G89.
- **LinuxCNC**: the lead-in of G41 / G42 (drawn at right angles to the first move); the machine's own values (INI file, HAL, stored offsets) are not known.
- **Fanuc**: the rules of `,C` / `,R` corners and the order in which GOTO looks for a block number, the interference check between blocks further apart (No. 19625) and the circular angle check, G28 / G30 to the machine's reference position.
- **Charmilles wire**: the D offsets are in the machine's table, so every D is drawn as half the wire (Ø0.25, or a (D0.30) comment) plus the gap; taper (A with G28–G30) against a program that ran, G38 / G39 at the start / end of the segment, and how the offset works with twist (G32) are not confirmed.
- **Fanuc wire**: no operator's manual has been read yet; the page rests on a Fanuc patent and on programs that owners published. The side G51 / G52 lean to, G10 P R, numbers without a point and M15 are to be checked.
- **Sodick wire**: numbers without a point in metric (the Mark 25 manual gives only 4-place inch), the G148–G749 machine settings and the other FLAG words are not in the manuals; the way G141 / G142 blocks are written (`XY : XY`) is not checked against the manual; neither are several FLAG7D in one program, TP / TN that change within it, and R without G41 / G42; the full LN2W programming manual is still to be found.

Do you run one of these machines, or have its manual? An [issue](https://github.com/movidiu64/CutSight/issues) with what the control does, and the page of the manual if there is one, settles a point better than anything else.

## Sources

- Page numbers refer to the manual named at the top of each file.
- A program that ran on the machine, with what it did, is a source too: note it as "machine, <date>".
- Programs written for a control show what is sent to it: codes, word order, signs, units. They say nothing
  about alarms or settings, so they count half (🔸). Tests in `ProgramFormatTests` have such programs, with invented geometry.
- Tests: `tests/CutSight.Core.Tests`, mostly `ControlSpecTests`, `DialectTests`, `ControlReviewTests`,
  `FanucReviewTests`, `TurningTests`, `GeneralReviewTests`, `CompensationTests`, `WireEdmTests`, `ProgramFormatTests`. Test programs use invented geometry.
