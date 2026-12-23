# Machine templates

Machines to start from in **Machines** (in the menu of the control). The values are those that the makers publish; what
they do not give, or what depends on an option, is empty and is not checked. Lengths are in millimetres. Check them
against your own machine: models change over the years, and options change the travel, the spindle and the angle.

How far the head can go down depends on the tool's length, and where the program's zero is depends on the setup, so a
program that fits by its size can still reach a limit. See [settings in comments](settings-in-comments.md) for naming a
machine in a program. A new template needs a page of the maker, noted here and in `MachineTemplates.cs`.

A rapid (G0) with more than one axis is not a straight line on every machine. The Haas templates run each axis at its own
speed, as the operator's manual says (G00, p. 322), so their rapids are drawn with corners; with Setting 335 on a straight
line, choose that in the card. For the others nothing is given: the rapids are drawn straight and checked both ways. The
corners depend on the rapid of X / Y and of Z; without them the same speed is assumed, with a message. Acceleration is
left out.

## Milling

| Machine | X | Y | Z | Spindle, rpm | Feed, mm/min | Rapid, m/min | Control | Source |
|---|---|---|---|---|---|---|---|---|
| Haas VF-1 | 508 | 406 | 508 | 8100 |  |  | haas | 1 |
| Haas VF-2 | 762 | 406 | 508 | 8100 |  |  | haas | 1 |
| Haas VF-3 | 1016 | 508 | 635 | 8100 |  |  | haas | 1 |
| Haas VF-4 | 1270 | 508 | 635 | 8100 |  |  | haas | 1 |
| Haas VF-5/40 | 1270 | 660 | 635 | 8100 |  |  | haas | 1 |
| Haas Mini Mill | 406 | 356 | 381 | 8000 |  |  | haas | 1 |
| Haas TM-1 | 762 | 406 | 406 | 4000 |  |  | haas | 1 |
| Haas TM-2 | 1016 | 406 | 406 | 4000 |  |  | haas | 1 |
| Haas DM-1 | 508 | 406 | 394 | 10000 |  | 61 | haas | 1 |
| Haas DM-2 | 711 | 406 | 394 | 10000 |  | 61 | haas | 1 |
| DN Solutions DNM 4500 | 800 | 450 | 510 | 8000 |  |  |  | 2 |
| DN Solutions DNM 5700 | 1050 | 570 | 510 | 8000 |  |  |  | 2 |
| DN Solutions DNM 6700 | 1300 | 670 | 625 | 8000 |  |  |  | 2 |
| DMG MORI CMX 600 V | 600 | 560 | 510 |  |  |  |  | 3 |
| DMG MORI CMX 800 V | 800 | 560 | 510 |  |  |  |  | 4 |
| DMG MORI CMX 1100 V | 1100 | 560 | 510 |  |  |  |  | 5 |
| Fanuc Robodrill α-D21MiB5 Plus | 500 | 400 | 330 |  | 30000 | 54 | fanuc | 6 |
| Fanuc Robodrill α-D21LiB5 Plus | 700 | 400 | 330 |  | 30000 | 54 | fanuc | 7 |

## Wire EDM

| Machine | X | Y | Z | U / V, each side | Largest angle | Control | Source |
|---|---|---|---|---|---|---|---|
| Sodick AQ327L | 370 | 270 | 250 | 60 | 25° | sodick-wire | 8 |
| Sodick AQ537L | 570 | 370 | 350 | 60 | 25° | sodick-wire | 8 |
| Sodick VN400Q | 400 | 300 | 230 | 45 | 15° | sodick-wire | 9 |
| Sodick VN600Q | 600 | 400 | 310 | 45 | 15° | sodick-wire | 10 |
| Sodick VL400Q | 400 | 300 | 220 | 40 |  | sodick-wire | 11 |
| Sodick ALC400G iGE+ | 400 | 300 | 250 | 75 |  | sodick-wire | 12 |
| Sodick ALN400G iGE+ | 400 | 300 | 250 | 75 |  | sodick-wire | 13 |
| Sodick ALN600G iGE+ | 600 | 400 | 350 | 75 |  | sodick-wire | 14 |
| Fanuc Robocut α-C400iC | 400 | 300 | 255 | 60 | 30° | fanuc-wire | 15 |
| Fanuc Robocut α-C600iC | 600 | 400 | 310 | 100 | 30° | fanuc-wire | 16 |
| AgieCharmilles CUT E 350 | 350 | 250 | 250 | 45 | 30° |  | 17 |
| AgieCharmilles CUT E 600 | 600 | 400 | 350 | 50 | 30° |  | 17 |
| Mitsubishi MV1200R | 400 | 300 | 220 | 60 | 15° |  | 18 |
| Mitsubishi MV2400R | 600 | 400 | 310 | 75 | 15° |  | 18 |

## Sources

Read on 2026-12-23.

1. <https://haas.co.uk/wp-content/uploads/2025/01/Haas-CNC-Guide-Issue-16-1.pdf>
2. <https://images.machineryhouse.com.au/products/M8415/PDF/DNM%20Series%20_4th%20Gen._%20_7__1731027798.pdf>
3. <https://be.dmgmori.com/products/machines/milling/vertical-milling/cmx-v/cmx-600-v>
4. <https://be.dmgmori.com/products/machines/milling/vertical-milling/cmx-v/cmx-800-v>
5. <https://be.dmgmori.com/products/machines/milling/vertical-milling/cmx-v/cmx-1100-v>
6. <https://www.fanuc.eu/eu-en/product/robodrill/robodrill-a-d21mib5-plus>
7. <https://www.fanuc.eu/eu-en/product/robodrill/robodrill-a-d21lib5-plus>
8. Sodick AQ327L / AQ537L brochure, 2008
9. <https://www.sodick.co.jp/en/product/tool/wedm/item.php?id=vn400q>
10. <https://www.sodick.co.jp/en/product/tool/wedm/item.php?id=vn600q>
11. <https://sales.sodick.com/products/wire-edm/vl400q>
12. <https://sodick.com/product/alc400g-ige/>
13. <https://sodick.com/?p=575>
14. <https://sodick.com/?p=576>
15. <https://www.fanuc.eu/eu-en/product/robocut/robocut-a-c400ic>
16. <https://www.fanuc.eu/eu-en/product/robocut/robocut-a-c600ic>
17. <https://www.agiecharmilles.com/wire-cutting-edm/cut-e-350-600-800>
18. <https://sg.mitsubishielectric.com/fa/en/download_files/mecha/edm/MV-Series.pdf>
