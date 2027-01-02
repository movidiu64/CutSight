---
title: Mesaje și verificări
description: Ce înseamnă erorile, atenționările, presupunerile și codurile nesimulate, și ce caută Analizează.
---

Butonul cu numărătorile de pe bară deschide mesajele. Apasă pe unul ca să ajungi la linia lui.

| | |
|---|---|
| **Eroare** | Programul este greșit sau comanda s-ar opri: un arc care nu se termină pe cercul lui, o sculă care nu încape în contur, un salt la un bloc care nu există. |
| **Atenție** | Poate merge, dar uită-te: coduri care se bat cap în cap, o mișcare rapidă prin semifabricat, o tăiere cu axul oprit, o sculă fără lungimea ei (G43) sau cu H-ul alteia, o operație care rămâne deasupra materialului, ceva de care CutSight nu poate fi sigur. |
| **◇ Presupunere** | CutSight a ales o valoare pe care programul nu o dă: scula, semifabricatul, avansul la fir. Verific-o sau pune-o pe cea adevărată. |
| **⊘ Nesimulat** | Codul a fost citit, dar lăsat deoparte sau arătat simplificat. Ce vezi nu este tot ce face mașina. |

**Citește-le pe ultimele două și când nu sunt erori.** Ele spun unde imaginea poate fi alta decât pe mașină.

## Două care îți lasă ție alegerea

- **Centrele arcelor par absolute.** În unele programe `I` și `J` sunt poziția centrului, fără `G90.1`. Fanuc, Haas și LinuxCNC le au ca distanțe de la începutul arcului, așa că arcele ies greșite, cum ar ieși și pe mașină. Dacă mașina ta are acolo poziții, scrie `(CUTSIGHT CENTRES ABSOLUTE)` la începutul programului; în editorul CutSight o face un buton. Dacă nu, programul trebuie făcut din nou.
- **Un spațiu în interiorul numărului.** `X1 0.5` este citit `X10.5`, cum îl citește Fanuc, care scoate spațiile. Fiecare linie de felul acesta primește o atenționare, pentru că poate lipsi și o literă. Că Haas face la fel este presupus.

## Ce s-a verificat

Dacă nu apare niciun mesaj, nu înseamnă că totul este bine: poate nu s-a verificat. Pagina **Program** are o listă cu fiecare verificare, iar fișa de reglaj o are și ea:

| | |
|---|---|
| **✓** | În ordine, cu datele scrise dedesubt. |
| **◇** | Nu s-a găsit nimic, dar o valoare a fost presupusă sau ceva a rămas pe dinafară: semifabricatul este estimat, ieșirea sculei T3 nu este dată. |
| **⚠ ⛔** | S-au găsit probleme. Un clic duce la prima linie, următorul clic la următoarea. |
| **○** | Neverificat, și de ce: niciun dispozitiv ales, nicio mașină, semifabricatul este oprit. |

Ca să se verifice mai mult, dă sculele și semifabricatul adevărate, un dispozitiv și mașina ta. Când o linie din program nu a putut fi citită, nimic de sub ea nu apare simplu în ordine.

## Analizează

**Mesaje → Analizează** mai trece o dată prin program și caută ce este permis, dar rar dorit:

- mișcări foarte scurte sau dublate și mișcări drept înapoi peste cea dinainte;
- contururi care aproape se închid sau care se taie singure;
- scule care taie fără să fie definite;
- unități sau G90 / G91 schimbate după început;
- cod după sfârșit, pe care nu îl cheamă nimic;
- la programele de fir, o trecere pe partea greșită a conturului sau o gaură de start pe contur ori în piesă.
