# Tool holders for milling

A holder can be given by a short name in the program, `(CUTSIGHT T1 D10 FL22 SO35 HOLDER BT40-ER32-70)`, or picked in **Tools**.
The name has three parts, as in the catalogues:

1. the taper that goes into the spindle;
2. what holds the tool, with its size;
3. the length from the nose of the spindle (the gauge line) to the end of the holder, A in the catalogues.

The shape is drawn from the tables below and checked against the stock and the fixture. It is the simple outline of a usual
holder: where the standards leave something open it is taken from a maker's catalogue, on the wide side, so that a contact is told
rather than missed. What it does not have: balancing screws, coolant pipes and slim versions. A
holder of another shape is written by its own steps: `HOLDER D32 L50 D50/63 L30`, from the tool up, a diameter and a length
for each, two diameters for a cone. Lengths here are in millimetres; in a program in inches the lengths of the name are inches too.

Above the holder the nose of the spindle is checked too, as wide as is usual for the taper: Ø69.8 for a 30, Ø88.9 for a 40, Ø128.6 for a 50, and
that of a 40 for a holder written by its steps. Yours can be wider, and the housing above it is not known: so a contact is a warning.

## Tapers

The flange, from the gauge line down.

| Name | Standard | Flange Ø | Flange down to | Source |
|---|---|---|---|---|
| BT30, BT40, BT50 | JIS B 6339 (MAS 403) | 46, 63, 100 | 22, 27, 38 | 1 |
| SK30, SK40, SK50 | ISO 7388-1 (DIN 69871) | 50, 63.55, 97.5 | 19.1 | 2 |
| CAT40, CAT50 | ASME B5.50 | 63.5, 98.425 | 19.05 | 3 |
| HSK-A40, A50, A63, A80, A100 | DIN 69893-1 (ISO 12164) | 40, 50, 63, 80, 100 | 20, 26, 26, 26, 29 | 4 |
| HSK-E32, E40, E50 | DIN 69893-5 | 32, 40, 50 | 20, 20, 26 | 4 |
| HSK-F63 | DIN 69893-6 | 63 | 26 | 4 |

`HSK63A` is read as `HSK-A63`.

## What holds the tool

| Word | Kind | Sizes and diameter beside the tool | Source |
|---|---|---|---|
| `ER` | Collet chuck | the nut: ER11 19, ER16 28, ER20 35, ER25 42, ER32 50, ER40 63 | 5, 6 |
| `WELDON` | Screw on the flat of the shank (DIN 6359) | 6 → 25, 8 → 28, 10 → 35, 12 → 42, 14 → 44, 16 → 48, 18 → 50, 20 → 52, 25 → 65, 32 → 72, 40 → 80 | 7 |
| `HYDRO` | Hydraulic chuck | 6 → 26, 8 → 28, 10 → 30, 12 → 32, 14 → 34, 16 → 38, 18 → 40, 20 → 42, 25 → 57, 32 → 63; above the depth of the shank 50, 63 (25) or 70 (32) | 8 |
| `SHRINK` | Shrink fit chuck, 4.5° | 6 and 8 → 21 to 27, 10 and 12 → 24 to 32, 14 and 16 → 27 to 34, 18 and 20 → 33 to 42, 25 and 32 → 44 to 53 | 9 |
| `ARBOR` | Arbor for face mills (DIN 6357) | the spigot: 16 → 38, 22 → 48, 27 → 58, 32 → 78, 40 → 88, 60 → 129 | 10 |

- The body of a collet chuck behind the nut is drawn as wide as the nut. A size between two of the table has the shape of the larger one.
- For `WELDON`, `HYDRO` and `SHRINK` the size is the shank that goes in, and the shank of the tool follows it. `SH8` gives another one:
  a cutter of 6 mm on a shank of 8 is `D6 FL13 SH8`. A shank that does not go into its holder gets a warning.
- The thickest shank for a collet: ER11 7, ER16 10, ER20 13, ER25 16, ER32 20, ER40 30 (source 6).
- A face mill on an arbor without a stick-out is as high as usual (ISO 6462): 40 up to Ø70, 50 up to Ø114, 63 above.

## Sources

1. haimer.com, technical specifications JIS B 6339-2
2. haimer.com, technical specifications DIN ISO 7388-1
3. haimer.com, technical specifications ASME B5.50 (in inches)
4. haimer.com, hollow taper shank DIN 69893 HSK-A, HSK-E, HSK-F
5. Haimer, catalogues of tool holders (ER16 to ER40) and collet chuck A50.025.11 (ER11)
6. Cutwel, ER collet chucks: the wider nut of ER20, and the ranges of the collets
7. Kemmler, end mill holders SK 40, DIN 6359
8. Haimer, hydraulic chucks (D3, D4 and L of the standard version)
9. Haimer Basic Line, shrink fit chucks (D2 and D3; the angle by DIN 69882-8)
10. Kemmler, shell mill arbors DIN 6357

Holders of a lathe go by ISO 5608 and boring bars by ISO 6261: see [settings in comments](settings-in-comments.md).
