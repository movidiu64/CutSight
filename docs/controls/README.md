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
| [sodick-wire.md](sodick-wire.md) | Sodick wire EDM, LN2W | Sodick Wire EDM Training, LN1W / LN2W (2012) |
| [charmilles-wire.md](charmilles-wire.md) | Charmilles Robofil wire EDM, ISO | Robofil ISO programming, 4 939 420/F (1996); Robofil 2020 / 4020 / 6020 pocket guide |
| [fanuc-wire.md](fanuc-wire.md) | Fanuc wire EDM (ROBOCUT) | US patent 4 703 146 (Fanuc); programs published by owners of the machines. No operator's manual yet |

## Choosing the control

CutSight finds the control from the program: Heidenhain from `BEGIN PGM` (Klartext), `%name G71`, `N99999999 %…` or G2xx cycles
with `Q…=`; Philips from `%PM` or G79 with a G81–G89 cycle written with Y and Z; LinuxCNC from O-codes (`o100 sub`, `o<hole> call`), `#<names>`, G33.1, G59.1–G59.3
or G64 P; Haas from a code only
Haas has (G154, G187, G47, G150, G110–G129, M97); a Sodick wire program from its header (`H000 =`,
`C000 =`), TP / TN, or G92 with T84–T91; a Fanuc wire program from G92 with I, or T with G51 / G52, without Z or a tool change; a Charmilles Robofil wire program from G38 / G39 with G92 and no
S or T word. Anything else is read as Fanuc / Haas, where the few words the
two read differently (G73 K, G04 P with a point, M97) are decided by their context, with a message.
The **Control** button in the viewer chooses one for the file instead; the choice is kept.

## Status

| Mark | Meaning |
|---|---|
| ✅ | Matches the source; covered by a test |
| ⚠️ | Simulated in part or simplified; the program gets a message |
| ❌ | Not simulated: left out with a *Not simulated* message |
| 🔸 | Known from how programs for the control are written: the format is right; how the control runs it is not confirmed by the manual yet |
| ❔ | Simulated, but the behaviour is not confirmed by a source yet |

## Sources

- Page numbers refer to the manual named at the top of each file.
- A program that ran on the machine, with what it did, is a source too: note it as "machine, <date>".
- Programs written for a control show what is sent to it: codes, word order, signs, units. They say nothing
  about alarms or settings, so they count half (🔸). Tests in `ProgramFormatTests` have such programs, with invented geometry.
- Tests: `tests/CutSight.Core.Tests`, mostly `ControlSpecTests`, `DialectTests`, `ControlReviewTests`,
  `FanucReviewTests`, `GeneralReviewTests`, `CompensationTests`, `WireEdmTests`, `ProgramFormatTests`. Test programs use invented geometry.
