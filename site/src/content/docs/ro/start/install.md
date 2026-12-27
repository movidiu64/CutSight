---
title: Instalare
description: Programul de instalare, pas cu pas, și pachetele pentru cine nu vrea să instaleze.
---

CutSight merge pe Windows pe 64 de biți, cu o placă video care are OpenGL 3.3. Totul este pe [pagina cu versiuni](https://github.com/movidiu64/CutSight/releases/latest).

## Programul de instalare

1. Descarcă `CutSight-…-setup-win-x64.exe` și pornește-l. Windows cere drepturi de administrator.
2. Găsește Notepad++ (64 de biți) și pune pluginul în el. Pentru un Notepad++ portabil, apasă **Caută** și arată-i dosarul. Sau alege **În CutSight, cu editorul lui**: codul și vederea 3D sunt atunci într-o singură fereastră, fără Notepad++. Vezi [editorul](../../use/editor/). Vine cu versiunea 0.10; până atunci alegerea se cheamă **Doar vizualizatorul** și arată programul în 3D, fără cod. Pentru plugin mai târziu, pornești din nou instalarea.
3. Dacă vrei, bifează ca fișierele `.nc` și `.tap`, sau și `.h`, să se deschidă în CutSight la dublu clic.
4. Dacă Notepad++ este deschis, îți cere să salvezi și să îl închizi.

Are înăuntru tot ce trebuie, și .NET. Un folder `CutSight` copiat de mână în `plugins` este înlocuit pe loc; setările, mașinile și sculele tale rămân.

:::note
Programul de instalare nu este semnat cu un certificat plătit, așa că Windows poate spune că ți-a protejat calculatorul de un editor necunoscut. Alege **Mai multe informații → Se execută oricum**, dacă l-ai descărcat de pe pagina de mai sus.
:::

Ca să scoți CutSight: în Windows, **Setări → Aplicații → Aplicații instalate**. Te întreabă dacă păstrezi setările.

## Fără instalare

Pachetele acestea sunt fișiere ZIP.

| Ai | Ia | Mărime |
|---|---|---|
| Nimic încă, sau vrei doar să încerci | `CutSight-…-portable-win-x64.zip`: Notepad++, pluginul și tot ce le trebuie | 92 MB |
| Notepad++ (64 de biți) | `CutSight-…-plugin-portable-win-x64.zip`: pluginul și tot ce îi trebuie | 83 MB |
| Notepad++ (64 de biți) și [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) | `CutSight-…-win-x64.zip`: doar pluginul | până la 47 MB |

## Pachetul portabil

1. Dezarhivează-l oriunde poți scrie: în Documente, pe alt disc, pe un stick USB.
2. Pornește `Notepad++\notepad++.exe` din folderul dezarhivat.

Nu se instalează nimic și nu trebuie drepturi de administrator. Un Notepad++ pe care îl ai deja rămâne neatins.

## De mână, în Notepad++ pe care îl ai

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

## Fără Notepad++

Pornește **CutSight** din meniul Start și deschide un fișier cu <kbd>Ctrl</kbd> + <kbd>O</kbd>, sau trage unul peste fereastră. De la versiunea 0.10, programul este lângă vederea 3D, în [editorul lui CutSight](../../use/editor/).

Mai departe: [primul program](../first-program/).
