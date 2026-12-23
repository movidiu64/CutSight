---
title: Setări în program
description: Semifabricat, scule, origini, fir și comandă scrise în comentarii CUTSIGHT.
---

Ce îi trebuie simulării și nu este în program se poate scrie chiar în program, în comentarii care încep cu `CUTSIGHT`. Merg oriunde merge programul, sunt valabile doar pentru el și au întâietate față de ce este pus în CutSight. Mașina le sare, ca pe orice comentariu. Fiecare este confirmat în lista de mesaje, sau numit acolo cu motivul când nu se poate citi.

```
(CUTSIGHT STOCK X0 Y0 Z-20 X100 Y80 Z0)
(CUTSIGHT T1 D10 FL30 SO45 HOLDER D32 L50 D50 L30)
(CUTSIGHT T2 D8 DRILL)
```

În programele Heidenhain, unde un comentariu începe cu punct și virgulă:

```
; CUTSIGHT STOCK D60 L40
```

| Comentariu | Ce pune |
|---|---|
| `STOCK X0 Y0 Z-20 X100 Y80 Z0` | Un bloc, din două colțuri opuse |
| `STOCK D60 L40` | O bară rotundă pe Z, cu fața de sus la Z0; cu un singur Z, acela este fața de sus (`D60 L40 Z2`) |
| `STOCK D60 Z-40 Z0 X10 Y5` | La fel, de jos până sus, cu centrul ei |
| `VISE Y Z-12 W150 T40` | O menghină care ține semifabricatul între bacuri: axa pe care strânge (`X` sau `Y`), fața de sus a bacurilor, lățimea și grosimea unui bac; `C50` le mută mijlocul, care altfel este al semifabricatului |
| `CLAMP X-20 Y10 Z-20 X15 Y40 Z12` | O bridă, din două colțuri opuse; câte o linie pentru fiecare. Rotundă, ca un șurub: `CLAMP D20 X-10 Y25 Z0 Z30` |
| `T1 D10 R1 FL30 SO45` | O sculă: diametru, rază la colț, lungimea tăișului, ieșire; `BALL`, `DRILL`, `SPOT`, `CHAMFER` pentru formă |
| `T1 D10 FL30 SO45 HOLDER D32 L50 D50 L30` | La fel, cu suportul ei: un diametru și o lungime pentru fiecare treaptă, de la sculă în sus. Fără el, o mandrină cu bucșă elastică pe măsura sculei |
| `G55 X100 Y0 Z0`, `G54.1 P2 X50` | O origine; o axă lipsă este 0. Contează doar diferențele față de G54 |
| `WIRE D0.25 G0.02 H40` | La fir: diametrul firului, spațiul de scânteie pe fiecare parte, înălțimea piesei (doar unde programul nu o dă); oricare dintre ele |
| `GUIDES U120 L27 T35 A30` | La fir: de la masă până la ghidajul de sus și până la cel de jos, cursa U și V pe fiecare parte, unghiul cel mai mare al firului în grade; oricare dintre ele. O înclinare care cere mai mult primește o atenționare |
| `RATE C001 F2.5 C002 F6` | La fir: viteza fiecărei condiții de tăiere (mm/min sau inci), pentru timp, unde programul nu dă F; `S1 F2.5` la Fanuc. `RATE P3 F2`: un contur cu 3 treceri, cu lungimea socotită o dată, la 2 mm/min pentru toate împreună |
| `MACHINE Haas VF-2` | Mașina, cu numele din **Mașini** sau al unui [șablon](https://github.com/movidiu64/CutSight/blob/main/docs/machines.md): se verifică pe cursele, turația, avansul și ghidajele ei și se folosește comanda ei, dacă nu este dat `CONTROL` |
| `CONTROL haas` | Comanda: `fanuc`, `fanuc-increments`, `haas`, `heidenhain-iso`, `philips-432`, `linuxcnc`, `sodick-wire`, `charmilles-wire`, `fanuc-wire` |

- Pozițiile sunt în coordonatele programului și în unitățile lui (mm, sau inci cu G20 / G70 / INCH).
- Semifabricatul din comentariu are întâietate și față de cel din program (BLK FORM, G30 / G31, G99).
- Literele mari sau mici nu contează. Un comentariu care nu începe cu `CUTSIGHT` nu este citit niciodată ca setare.
- În Notepad++, mouse-ul ținut pe un astfel de comentariu arată ce primește.
- În fereastra semifabricatului, **Copiază comentariul** dă semifabricatul de acolo ca un astfel de comentariu, de pus în program.
