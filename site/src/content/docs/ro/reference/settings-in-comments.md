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
| `STOCK D50 X-120 X0` | O bară rotundă culcată pe X, cum o ține o masă rotativă, de la un capăt la altul; stă în jurul axei mesei (`ROTARY`, sau Y0 Z0 fără el), dacă nu spun `Y` și `Z` unde îi este mijlocul; `B20` este o gaură de-a lungul ei. Când mijlocul ei este dat, iar `ROTARY` nu, se ia că masa se rotește în jurul lui |
| `STOCK FROM OP1 UP BACK ZERO LEFT FRONT`, `STOCK FROM OP1` | Ce lasă alt program, pentru o piesă prelucrată în mai multe prinderi. `OP1` este fișierul programului dinainte, din același folder, cu sau fără extensie. `UP` este fața care e acum sus, după cum stătea piesa în programul acela: `TOP` (sus), `BOTTOM` (jos), `FRONT` (față), `BACK` (spate), `LEFT` (stânga) sau `RIGHT` (dreapta). Piesa se ia ca răsturnată pe drumul cel mai scurt, iar la `BOTTOM` ca întoarsă de la stânga la dreapta; `TURN 90`, `180` sau `270` o rotește apoi pe masă, invers acelor de ceasornic, văzută de sus. `ZERO` este punctul de pe piesă unde e acum originea, pe cutia din jurul a ce a rămas din ea: `LEFT` sau `RIGHT`, `FRONT` sau `BACK`, mijlocul unde nu spui niciunul, și sus dacă nu spui `BOTTOM` (jos) sau `MIDDLE` (la mijloc). `X5 Y0 Z-2` după el arată cât de departe e originea de punctul acela. `STOCK FROM OP1` singur este pentru o piesă care rămâne prinsă, cu aceeași origine. Programul dinainte poate porni și el la fel din altul. Dacă nu este găsit sau are o eroare, nu există semifabricat și o eroare o spune |
| `STOCK D50 B20 Z-80 Z1` | La strung: o bară cu gaură pe axă. `B` este diametrul găurii; fără el, bara este plină |
| `VISE Y Z-12 W150 T40` | O menghină care ține semifabricatul între bacuri: axa pe care strânge (`X` sau `Y`), fața de sus a bacurilor, lățimea și grosimea unui bac; `C50` pune mijlocul bacurilor la X50 (la Y50 când strâng pe X), o poziție din program, nu o distanță; fără el, bacurile stau la mijlocul semifabricatului |
| `CLAMP X-20 Y10 Z-20 X15 Y40 Z12` | O bridă, din două colțuri opuse; câte o linie pentru fiecare. Rotundă, ca un șurub: `CLAMP D20 X-10 Y25 Z0 Z30` |
| `CHUCK D160 X-110 L30 J110` | Universalul unei mese rotative, care prinde capătul barei: diametrul lui și X unde se termină bacurile. `L` este cât ies bacurile din corp, iar `J` diametrul peste ele; `W55` este grosimea corpului, 60 mm fără el. Prinde capătul din stânga, iar piesa merge spre X+; cu `RIGHT` la sfârșit este invers. Stă pe axa mesei (`ROTARY`) și se rotește odată cu piesa |
| `CHUCK D160 Z-70 L30 J110` | La strung: universalul, cu diametrul lui și Z unde se termină bacurile. `L` este cât ies bacurile din corp, iar `J` diametrul peste ele; fără amândouă, se ia ca o singură piesă rotundă. `W55` este grosimea corpului, 60 mm fără el |
| `CHUCK2 D160 Z-25 L30 J90` | La strung: universalul celui de-al doilea arbore, cu diametrul lui și Z până unde ajung bacurile peste piesă, în coordonatele primei părți. `L`, `J` și `W` sunt ca la `CHUCK`. Este acolo cât timp programul îl ține închis |
| `TAILSTOCK D60 Z0 L35` | La strung: un vârf în fața de la `Z0`, cu un con de 60° și, la `L` în spatele feței, un corp cu diametrul `D`. Este acolo tot timpul; într-un program Haas de la `M21`, iar după `M22` nu mai este |
| `FIXTURE NONE` | Nu ține nimic piesa: pentru un program al cărui folder CAM are dispozitive pe care nu le vrei, sau ca să nu conteze cele ținute în CutSight. Ce ține piesa se dă cu cuvintele de mai sus |
| `ROTARY Y0 Z-25` | O masă rotativă care rotește piesa în jurul lui X, cu `A`: unde este axa ei, în coordonatele lui G54; fără el, la Y0 Z0. A90 aduce fața din față a piesei (−Y) sus, la sculă; `ROTARY Y0 Z-25 REVERSED` este pentru o masă care se rotește invers |
| `AXES A TABLE Y0 Z-50 C TABLE X0 Y0` | O freză în 5 axe: `A` sau `B`, care înclină, și `C`, fiecare masă sub piesă (`TABLE`) sau cap care ține scula (`HEAD`). După o masă stă un punct al axei ei, în coordonatele lui G54, cu toate axele la 0. Ca mese, C stă pe cea care înclină; ca și cap, C o poartă. `FROM -30 TO 120` este cursa în grade, `REVERSED` întoarce sensul. `Z-60 D400` după C este discul mesei, fața de sus și diametrul: este desenat și verificat la coliziune, de exemplu `AXES B TABLE X0 Z-50 FROM -35 TO 110 C TABLE X0 Y0 Z-60 D400`. Fără acest comentariu se presupun două mese prin zeroul lui G54. Merge și o singură axă: `AXES B TABLE X0 Z-50` |
| `CENTRES ABSOLUTE` | `I`, `J` și `K` ale arcelor sunt poziții în program, pentru o freză care le are așa fără `G90.1`. Cu `CENTRES INCREMENTAL`, sau fără acest comentariu, sunt distanțe de la începutul arcului, ca la Fanuc, Haas și LinuxCNC. CutSight spune când arcele unui program se potrivesc numai ca poziții și nu le ia niciodată așa de la sine |
| `SPINDLE 2`, `SPINDLE 1` | La strung: de la linia aceasta programul lucrează pe piesa din al doilea arbore, sau din nou la arborele principal. Este nevoie de el numai unde codurile mașinii nu o spun. Comentariul stă la locul lui în program, nu la început |
| `POLAR RADIUS` | La strung: între `G12.1` și `G13.1`, X este o rază; cu `POLAR DIAMETER`, un diametru. Mașinile cu Fanuc sunt reglate într-un fel sau în altul; fără acest comentariu hotărăsc arcele din program sau manualul (rază), cu un mesaj |
| `T1 D10 R1 FL30 SO45` | O sculă: diametru, rază la colț, lungimea tăișului, ieșire; `BALL`, `DRILL`, `SPOT`, `CHAMFER` pentru formă |
| `T1 D10 FL22 SO35 HOLDER BT40-ER32-70` | O sculă cu portscula ei, după nume: conul (`BT40`, `SK40`, `CAT40`, `HSK-A63` …), cu ce prinde scula și mărimea (`ER32`, `WELDON16`, `HYDRO12`, `SHRINK12` sau `ARBOR22` la o freză frontală) și lungimea de la fața axului mașinii. [Mărimile](https://github.com/movidiu64/CutSight/blob/main/docs/holders.md) sunt cele din standarde |
| `T1 D6 FL13 SH8 SO30` | `SH` este coada, când nu este cât diametrul la care taie scula |
| `T1 D10 FL30 SO45 HOLDER D32 L50 D50 L30` | La fel, cu suportul ei: un diametru și o lungime pentru fiecare treaptă, de la sculă în sus; un con are două diametre, `D32/50 L30`. Fără el, o mandrină cu bucșă elastică pe măsura sculei |
| `T5 FORM D25 L8 D12 L20 D12/16 L2 D16 L50 FL8 SO60` | O sculă de orice formă: conturul ei de la vârf în sus, un diametru și o lungime pentru fiecare treaptă. `D12/16` este un con; `R5` după lungime este o latură rotundă care iese în afară, ca la o sferă (`D0/10 L5 R5`), iar `R-5` una care intră. Până la `FL` taie, și sub material, ca o freză pentru canale T sau coadă de rândunică. Mai sus este coada, care doar nu are voie să atingă, iar ce este peste `SO` este portscula, dacă nu se dă una cu `HOLDER`. Fără `FL` taie până la capătul părții celei mai late. **Scule** face un asemenea rând dintr-un model STEP |
| `T1 CNMG120408`, `T4 ID CCMT09T304` | La strung: o sculă după codul plăcuței (ISO, sau ANSI ca `CNMG-432`); `ID` la una care lucrează la interior. `R0.8` este raza vârfului când nu o dă codul, `INSERT 35DEG` unghiul colțului, `TIP3` direcția vârfului, ca la comandă (3 la exterior și 2 la interior, amândouă spre universal) |
| `T2 GROOVE W3 R0.2` | La strung: un cuțit de canelat cu lățimea lui; cu `FACE`, unul pentru canale frontale |
| `T3 THREAD 60DEG`, `T3 THREAD 16ER 60DEG` | La strung: un cuțit de filetat cu unghiul lui. `16ER`, sau `16IR` la interior, este mărimea plăcuței (11, 16, 22 sau 27), care spune cât ajunge ea pe lângă filet; fără ea se presupune mărimea obișnuită pentru pas |
| `T5 D8.5 DRILL` | La strung: un burghiu, ca la freză |
| `T1 CNMG120408 PCLNR2525M12`, `T4 CCMT09T304 A16R-SCLCR09 SO50` | La strung: plăcuța cu codul suportului ei, a doua cu o bară de alezat. El dă mărimea cozii și unghiul muchiei, din care iese cât de abrupt poate coborî conturul în spatele vârfului |
| `T1 CNMG120408 KR95 SH25 WF32 LH28` | La strung: un suport după mărimi, fără cod. `KR95` este unghiul muchiei, iar `SH25` mărimea cozii sau diametrul barei de alezat. `WF32` și `LH28` sunt, din catalog, distanța de la vârf la latura din spate a cozii (la mijlocul barei) și lungimea capului. `SO50` este cât iese bara din suport sau lama de canelat din coadă. Coada și ieșirea sunt verificate față de piesă și universal, când sunt date |
| `T7 D8 RADIAL`, `T3 D12 AXIAL` | La strung: o sculă antrenată, freză sau burghiu, cu mărimile pe care le are la freză. `RADIAL` stă de-a curmezișul axului, pe X; `AXIAL` în lungul lui. Fără acest cuvânt hotărăsc planul, ciclul sau prima intrare în piesă |
| `G55 X100 Y0 Z0`, `G54.1 P2 X50` | O origine, unde este acel zero față de cel din G54; o axă lipsă este 0. Contează doar diferențele față de G54 |
| `G55 X0 Z-100` | La strung: o origine, unde este acel zero față de cel din G54, cu X ca diametru. La al doilea arbore spune unde pe piesă este zeroul părții a doua, în coordonatele primei părți |
| `WIRE D0.25 G0.02 H40 F2` | La fir: diametrul firului, spațiul de scânteie pe fiecare parte, înălțimea piesei (doar unde programul nu o dă), viteza medie a unui contur cu toate trecerile (lungimea socotită o dată), pentru timp, unde programul nu dă F; oricare dintre ele |
| `GUIDES U120 L27 T35 A30` | La fir: de la masă până la ghidajul de sus și până la cel de jos, cursa U și V pe fiecare parte, unghiul cel mai mare al firului în grade; oricare dintre ele. O înclinare care cere mai mult primește o atenționare |
| `RATE C001 F2.5 C002 F6` | La fir: viteza fiecărei condiții de tăiere (mm/min sau inci), pentru timp, unde programul nu dă F; `S1 F2.5` la Fanuc. `RATE P3 F2`: un contur cu 3 treceri, cu lungimea socotită o dată, la 2 mm/min pentru toate împreună |
| `MACHINE Haas VF-2` | Mașina, cu numele din **Mașini** sau al unui [șablon](https://github.com/movidiu64/CutSight/blob/main/docs/machines.md): se verifică pe cursele, turația, avansul și ghidajele ei, mișcările rapide merg cum este ales acolo și se folosește comanda ei, dacă nu este dat `CONTROL` |
| `CONTROL haas` | Comanda pentru care este scris programul: `fanuc`, `fanuc-increments`, `haas`, `heidenhain-iso`, `philips-432`, `linuxcnc`, `fanuc-lathe`, `haas-lathe`, `sodick-wire`, `charmilles-wire`, `fanuc-wire` |
| `TEMPLATE Vise 150` | Un template salvat în CutSight, după nume: ce nu spune programul se ia din el, fiecare valoare în parte, iar prinderea ca întreg. Astfel, dacă programul CAM scrie acest singur comentariu, împreună cu semifabricatul și sculele lui, programele se deschid cu mașina și prinderea gata puse. O sculă din template contează doar unde programul nu descrie scula respectivă, iar la strung deloc. Semnele, diacriticele și literele mari din nume nu contează. Schimbi template-ul și se schimbă toate programele care îl numesc |

- Pozițiile sunt în coordonatele programului și în unitățile lui (mm, sau inci cu G20 / G70 / INCH).
- Semifabricatul din comentariu are întâietate și față de cel din program (BLK FORM, G30 / G31, G99).
- Literele mari sau mici nu contează. Un comentariu care nu începe cu `CUTSIGHT` nu este citit niciodată ca setare.
- În Notepad++, mouse-ul ținut pe un astfel de comentariu arată ce primește.

## Scrise de CutSight

Nu trebuie să le scrii tu. **Aplică** din ferestrele CutSight (semifabricat, menghină și bride, sculă, setări mașină, mașini) scrie comentariul sus în program, sub numărul lui, sau îl schimbă pe cel care există. De acolo ajunge să modifici un număr în text, iar imaginea se schimbă după el.

- Cu Notepad++, un singur Undo anulează totul, iar fișierul nu este salvat până nu îl salvezi tu. Fără Notepad++ se schimbă chiar fișierul deschis.
- Se scrie doar ce ai schimbat. *Automat* la semifabricat sau un câmp golit în **Setări mașină** scoate comentariul.
- Ce nu are comentariu rămâne în CutSight: un model (STEP, STL), viteza fiecărei treceri la fir, felul în care se ocolesc colțurile, precizia semifabricatului.
- Debifează **Scrie în program** într-o fereastră ca valorile ei să rămână în CutSight, pentru toate programele fără un astfel de comentariu.
- **Editare → Scrie-le pe toate** pune tot ce folosește simularea la programul acesta: mașina, semifabricatul, menghina și bridele, originile folosite, sculele, firul. O mărime doar presupusă nu se scrie, în afară de semifabricat.
- În **Pregătire → Template** sunt template-urile. **Salvează un template nou** păstrează sub un nume pregătirea de pe ecran, chiar dacă nu e scrisă în program, iar tu alegi ce intră din ea. **Importă un template** o pune în alt program cu toate valorile, ca niște comentarii, sau doar prin numele ei (`TEMPLATE`). **Editează un template** îi schimbă valorile sau numele, ori îl șterge. Comentariile de același fel de acolo sunt înlocuite, celelalte rămân. Milimetrii și incii se transformă. Template-urile sunt fișiere text în `%APPDATA%\CutSight\Templates`.
- Uneltele de editare duc semifabricatul și bridele după program când îl deplasezi, oglindești, rotești sau scalezi; menghina doar când îl deplasezi. La piesa dintr-un program dinainte (`STOCK FROM`) deplasarea schimbă locul originii pe ea; celelalte o lasă cum stă și o spun. Ce vine dintr-un `TEMPLATE` rămâne pe loc.
