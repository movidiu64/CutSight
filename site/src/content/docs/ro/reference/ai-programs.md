---
title: Claude și alte programe AI
description: Cum poate folosi un program AI de pe același calculator fereastra CutSight deschisă (MCP).
---

Un program AI de pe același calculator, cum sunt Claude Desktop sau Claude Code, poate folosi fereastra CutSight deschisă: deschide un program, îi citește mesajele, duce simularea la o linie, măsoară programul și semifabricatul, întoarce piesa și face o imagine. O face prin [Model Context Protocol](https://modelcontextprotocol.io), pe care îl știu multe dintre aceste programe.

## Pornește-l

1. În CutSight: **Setări → Programe AI → Programele AI de pe acest calculator pot folosi CutSight**. Până atunci este oprit.
2. Apasă **Copiază conexiunea** și pune-o în setările MCP ale programului AI. În Claude Desktop: Settings → Developer → Edit Config. Arată așa, cu folderul tău CutSight:

   ```json
   {
     "mcpServers": {
       "cutsight": {
         "command": "C:\\Program Files\\Notepad++\\plugins\\CutSight\\viewer\\CutSight.exe",
         "args": ["--mcp"]
       }
     }
   }
   ```

   Dacă fișierul are deja partea `mcpServers`, adaugă în ea doar `"cutsight"`.
3. Repornește programul AI.
4. Doar dacă vrei ca AI-ul să și schimbe programe: **Pot și schimba programul în Notepad++**, sub prima setare. Este oprită până o bifezi și are efect imediat.

## Ce poate

| Unealta | Ce face |
|---|---|
| `status` | Programul deschis, cum a fost citit, mărimi, timp, numărul de mesaje, semifabricatul, unde este simularea; dacă textul este cel din Notepad++ și dacă fișierul de pe disc este la fel |
| `open_program` | Deschide un program NC de pe acest calculator și pornește CutSight dacă nu este deschis. Cu două ferestre CutSight deschise, răspunde cea deschisă prima. Cu Notepad++, răspunde pentru textul din fila lui, și când fișierul a fost schimbat între timp |
| `messages` | Erori, atenționări, presupuneri și coduri nesimulate, cu liniile lor |
| `program_lines` | Textul programului, și ce nu este încă salvat în Notepad++ |
| `settings_help` | Comentariile `CUTSIGHT` pentru semifabricat, menghină, scule și celelalte, cu literele, unitățile și exemplele lor; toate, sau unul singur, ca `VISE` |
| `edit_lines` | Înlocuiește, adaugă sau scoate linii din programul deschis, în Notepad++. Oprită până o permiți (pasul 4) |
| `operations` | Operațiile cu sculă, linii, timp și lungimi |
| `simulate` | Duce scula la o linie, la un timp, la început sau la sfârșit, ori o mișcare înainte sau înapoi |
| `show` | Vederea (de sus, din față, …), direcția, mărirea, cu sau fără semifabricat, o secțiune pe X, Y sau Z, traseul unei singure operații |
| `measure_program` | Ce descrie o linie: început, sfârșit, lungime, unghi, rază, diametru, centru; sau distanța dintre două linii |
| `holes` | Unde coboară drept o sculă: X, Y, adâncimea și fiecare sculă care ajunge acolo |
| `measure_stock` | Semifabricatul la X, Y: înălțimea și adâncimea acolo, lățimea buzunarului, a canalului sau a peretelui, diametrul unei găuri rotunde sau al unui bosaj rotund |
| `compare` | Semifabricatul față de o piesă (STEP sau STL) sau față de ce lasă alt program: cât este la fel, prea adânc sau rămas, și locurile cele mai rele, la strung cu diametrul și Z |
| `screenshot` | O imagine a ferestrei CutSight sau a imaginii 3D, și nimic altceva de pe ecran |

## Ce nu poate

- Nu poate scrie și nici salva un fișier. Asta rămâne la tine, în Notepad++.
- Nu poate schimba un program dacă nu îi dai voie. Cu voia ta, `edit_lines` schimbă linii în fila din față din Notepad++, iar un singur Undo anulează toată schimbarea. Trebuie să dea și textul vechi al liniilor. Dacă acela nu se potrivește, dacă ai scris ceva între timp, dacă fișierul este doar pentru citire sau dacă Notepad++ nu este pornit, nu se schimbă nimic și AI-ul află de ce.
- `open_program` ia doar fișiere care după nume sunt programe NC, de pe un disc al acestui calculator. `compare` ia și fișiere `.step`, `.stp` și `.stl`.
- Nimic nu ascultă în rețea. Programul AI pornește singur `CutSight.exe --mcp` și vorbește direct cu el.

:::caution[Ce citește pleacă de pe calculator dacă AI-ul trimite]
CutSight nu trimite nimic, dar un program AI dă mesajele, liniile și imaginile mai departe serviciului lui. Lasă opțiunea oprită pentru programe care nu au voie să ajungă acolo.
:::

**Citește fiecare schimbare înainte să rulezi programul.** Un AI poate scrie un număr greșit la fel de ușor ca unul bun, iar un Undo te aduce înapoi.

O simulare nu este o dovadă. Ce spune un AI despre un program cere aceeași verificare la mașină ca înainte.
