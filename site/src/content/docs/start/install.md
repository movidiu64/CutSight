---
title: Install
description: Which package to take and where to put it. No installer and no admin rights are needed for the portable one.
---

CutSight runs on 64-bit Windows, with a graphics card that has OpenGL 3.3. All packages are ZIP files on the [releases page](https://github.com/movidiu64/CutSight/releases/latest).

## Which package

| You have | Take | Size |
|---|---|---|
| Nothing yet, or you only want to try it | `CutSight-…-portable-win-x64.zip`: Notepad++, the plugin and all it needs | 74 MB |
| Notepad++ (64-bit) | `CutSight-…-plugin-portable-win-x64.zip`: the plugin and all it needs | 65 MB |
| Notepad++ (64-bit) and the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) | `CutSight-…-win-x64.zip`: the plugin alone | 4 MB |

## The portable package

1. Unzip it anywhere you can write: Documents, another drive, a USB stick.
2. Start `Notepad++\notepad++.exe` from the unzipped folder.

Nothing is installed and no admin rights are needed. It does not touch a Notepad++ that you already have.

## Into your own Notepad++

1. Close Notepad++.
2. Copy the whole `CutSight` folder from the ZIP into the `plugins` folder of Notepad++, usually `C:\Program Files\Notepad++\plugins`. Windows asks for admin rights there.
3. Check that these two files are where they should be:

   ```
   plugins\CutSight\CutSight.dll
   plugins\CutSight\viewer\CutSight.exe
   ```

4. Start Notepad++.

:::tip
When you change from one package to another, move the old `CutSight` folder out of `plugins` first, so that files of the two do not mix.
:::

## Open the viewer

Open a program in Notepad++ and press the **CutSight** button on its toolbar, or **CutSight → CutSight viewer** in the menu. The viewer opens next to the text. The same button hides it.

For a second monitor, untick **CutSight → Dock viewer next to the text**: the viewer then has a window of its own, and **On top** (key <kbd>T</kbd>) keeps it in front of the others.

CutSight also works without Notepad++: start `CutSight.exe` and open a file with <kbd>Ctrl</kbd> + <kbd>O</kbd>, or drop one on the window.

Next: [your first program](../first-program/).
