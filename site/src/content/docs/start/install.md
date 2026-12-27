---
title: Install
description: The installer for Windows, step by step, the packages for those who want no installation, and Linux.
---

CutSight runs on 64-bit Windows and, from version 0.10 on, on [Linux](#linux), with a graphics card that has OpenGL 3.3. Everything is on the [releases page](https://github.com/movidiu64/CutSight/releases/latest).

## The installer

1. Download `CutSight-…-setup-win-x64.exe` and start it. Windows asks for admin rights.
2. It finds your Notepad++ (64-bit) and puts the plugin in it. For a portable Notepad++, press **Browse** and show its folder. Or choose **In CutSight, with its own editor**: the code and the 3D view are then in one window, without Notepad++. See [the editor](../../use/editor/). It comes with version 0.10; until then this choice is **Only the viewer**, which shows a program in 3D without its code. For the plugin later, start the installer again.
3. If you want, tick that `.nc` and `.tap` files, or `.h` files too, open in CutSight by a double click.
4. If Notepad++ is open, it asks you to save your work and close it.

Everything needed is inside, .NET too. A `CutSight` folder that you copied into `plugins` by hand is replaced where it is; your settings, machines and tools stay.

:::note
The installer is not signed with a paid certificate, so Windows may say that it protected your PC from an unknown publisher. Choose **More info → Run anyway**, if you downloaded it from the page above.
:::

To remove CutSight: Windows **Settings → Apps → Installed apps**. It asks whether to keep your settings.

## Without an installation

These packages are ZIP files.

| You have | Take | Size |
|---|---|---|
| Nothing yet, or you only want to try it | `CutSight-…-portable-win-x64.zip`: Notepad++, the plugin and all it needs | 92 MB |
| Notepad++ (64-bit) | `CutSight-…-plugin-portable-win-x64.zip`: the plugin and all it needs | 83 MB |
| Notepad++ (64-bit) and the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) | `CutSight-…-win-x64.zip`: the plugin alone | up to 47 MB |

## The portable package

1. Unzip it anywhere you can write: Documents, another drive, a USB stick.
2. Start `Notepad++\notepad++.exe` from the unzipped folder.

Nothing is installed and no admin rights are needed. It does not touch a Notepad++ that you already have.

## By hand, into your own Notepad++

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

## Without Notepad++

Start **CutSight** from the Start menu and open a file with <kbd>Ctrl</kbd> + <kbd>O</kbd>, or drop one on the window. From version 0.10 on the program is beside the 3D view, in [an editor of its own](../../use/editor/).

## Linux

:::note
The packages for Linux come with version 0.10, which is not released yet.
:::

It is CutSight with [its own editor](../../use/editor/), for 64-bit PCs and systems from 2020 or newer. Everything needed is inside, .NET too.

**Debian, Ubuntu, Mint** and others made from them: download `CutSight-…-linux-x64.deb` and open it with the software centre, or in a terminal:

```sh
sudo apt install ./CutSight-…-linux-x64.deb
```

CutSight is then in the menu, and a double click on a `.nc`, `.ngc`, `.tap`, `.cnc` or `.mpf` file opens it. To remove it: `sudo apt remove cutsight`. Your settings stay in `~/.config/CutSight`.

**Every other distribution**: download `CutSight-…-linux-x64.AppImage`. It is one file, and nothing is installed.

1. Put it in a folder of yours, such as `~/Applications`.
2. Allow it to run: in the properties of the file, or with `chmod +x CutSight-…-linux-x64.AppImage`.
3. Start it with a double click.

Next: [your first program](../first-program/).
