---
title: Ce nu face
description: Ce lasă CutSight deoparte sau simplifică, ca să știi ce mai ai de verificat la mașină.
---

:::caution
O simulare fără erori nu dovedește că un program este sigur. Verifică-l la mașină cum ai face-o fără CutSight.
:::

- **Mașina însăși nu se simulează**: nici axe, nici limite de cursă, nici schimbător de scule, nici masă. Imaginea este în coordonatele programului.
- **Neverificate la ciocnire**: carcasa arborelui de deasupra nasului, masa însăși (în afară de una C căreia îi dai mărimea în `AXES`), celelalte scule ale capului revolver și cele două capete ale mașinii cu fir. Mărimile lor nu se cunosc. Nasul arborelui se ia cât este obișnuit la conul lui.
- **Lungimile sculelor (H) nu se folosesc.** Traseul se arată la vârful programat al sculei, deci un H greșit nu se vede.
- **Corecțiile ținute în mașină nu se cunosc.** Originile se pot da în **Pregătire → Zero piesă** sau în program; contează doar diferențele dintre ele.
- **Timpii nu au accelerări** și nici durata schimbării sculei pe mașina ta.
- **[Cinci axe](../../use/simulation/#cinci-axe)** înseamnă A sau B împreună cu C, la frezele Fanuc, Haas și Heidenhain. Compensarea în spațiu este lăsată deoparte, la fel U, V și W. La strung, al doilea cap revolver este lăsat deoparte.
- **Compararea și semifabricatul dintr-un model** văd o piesă frezată doar de sus, și când a rotit-o o masă rotativă. O piesă strunjită se compară peste tot, în afară de filete.
- **Nu orice fișier STEP se citește întreg.** Fețele stricate în fișier sau corpurile făcute doar din suprafețe pot lipsi; CutSight o spune lângă rezultat.
- **Unele coduri sunt lăsate deoparte sau simplificate.** Fiecare primește un mesaj în program, iar [tabelul comenzii](../../controls/) spune ce se face cu el.

## Încă neverificate cu un manual

Tabelele comenzilor marchează ce se știe doar din felul în care sunt scrise programele, sau nu este confirmat deloc. Cele mai nesigure acum sunt [Fanuc cu fir](../../controls/fanuc-wire/), pentru care nu s-a citit niciun manual de operare, și părți din [Charmilles](../../controls/charmilles-wire/) și [Sodick](../../controls/sodick-wire/).

Dacă CutSight citește un program altfel decât mașina ta, te rog [spune](https://github.com/movidiu64/CutSight/issues). Ajung câteva linii cu mărimi inventate care arată diferența; nu trimite programul unui client.

[Ce urmează (în engleză)](https://github.com/movidiu64/CutSight/blob/main/docs/roadmap.md)
