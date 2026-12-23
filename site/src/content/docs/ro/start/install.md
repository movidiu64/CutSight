---
title: Instalare
description: Ce pachet alegi și unde îl pui. Cel portabil nu cere instalare și nici drepturi de administrator.
---

CutSight merge pe Windows pe 64 de biți, cu o placă video care are OpenGL 3.3. Toate pachetele sunt fișiere ZIP, pe [pagina cu versiuni](https://github.com/movidiu64/CutSight/releases/latest).

## Ce pachet alegi

| Ai | Ia | Mărime |
|---|---|---|
| Nimic încă, sau vrei doar să încerci | `CutSight-…-portable-win-x64.zip`: Notepad++, pluginul și tot ce le trebuie | 74 MB |
| Notepad++ (64 de biți) | `CutSight-…-plugin-portable-win-x64.zip`: pluginul și tot ce îi trebuie | 65 MB |
| Notepad++ (64 de biți) și [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) | `CutSight-…-win-x64.zip`: doar pluginul | 4 MB |

## Pachetul portabil

1. Dezarhivează-l oriunde poți scrie: în Documente, pe alt disc, pe un stick USB.
2. Pornește `Notepad++\notepad++.exe` din folderul dezarhivat.

Nu se instalează nimic și nu trebuie drepturi de administrator. Un Notepad++ pe care îl ai deja rămâne neatins.

## În Notepad++ pe care îl ai

1. Închide Notepad++.
2. Copiază tot folderul `CutSight` din ZIP în folderul `plugins` al Notepad++, de obicei `C:\Program Files\Notepad++\plugins`. Aici Windows cere drepturi de administrator.
3. Verifică dacă aceste două fișiere sunt la locul lor:

   ```
   plugins\CutSight\CutSight.dll
   plugins\CutSight\viewer\CutSight.exe
   ```

4. Pornește Notepad++.

:::tip
Când treci de la un pachet la altul, mută întâi folderul `CutSight` vechi din `plugins`, ca să nu se amestece fișierele.
:::

## Deschide fereastra CutSight

Deschide un program în Notepad++ și apasă butonul **CutSight** din bara lui, sau **CutSight → Fereastra CutSight** din meniu. Fereastra se deschide lângă text. Același buton o ascunde.

Pentru al doilea monitor, debifează **CutSight → Fereastra lângă text**: CutSight are atunci fereastra lui, iar **Deasupra** (tasta <kbd>T</kbd>) o ține în fața celorlalte.

CutSight merge și fără Notepad++: pornește `CutSight.exe` și deschide un fișier cu <kbd>Ctrl</kbd> + <kbd>O</kbd>, sau trage unul peste fereastră.

Mai departe: [primul program](../first-program/).
