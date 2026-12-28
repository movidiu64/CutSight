---
title: Updates
description: How CutSight finds a newer version and puts it in place, and how to turn that off.
---

**From version 0.4 on, CutSight updates itself**, with the plugin of Notepad++ too. A dot on the gear says that there is a newer version.

1. Open **Settings** (the gear on the bar) and its page **Updates**.
2. Press **Update and restart**. The new version is downloaded, checked and put in place of the old one. From version 0.10.1 on, a new one is installed only if the CutSight project has [signed it](https://github.com/movidiu64/CutSight/blob/main/docs/signed-updates.md).
3. Restart Notepad++ when it suits you: the new plugin is used from then on.

If you used the installer, Windows asks for permission before step 2 is finished. If the folder cannot be written, as in `C:\Program Files` after a copy made by hand, use the [installer](../install/) once.

On Linux the AppImage is replaced in the same way. For the `.deb`, **Download the package…** opens the page with the new one: install it over the old one.

An older version than 0.4 is replaced by hand, as at the [first installation](../install/).

## Finished versions or test builds

*Finished versions* is the normal choice. *Test builds* have the newest work before it is finished: useful to try something you asked for, not for work that counts.

## When something goes wrong

**Settings → Log and about → Open its folder** shows `cutsight.log`: errors, starts and updates, the graphics card, memory, and how long the pictures of the simulation take. It stays on your computer, takes 1 MB at most, and holds nothing of your programs, not even their names. Attach it when you [report a problem](https://github.com/movidiu64/CutSight/issues).

If CutSight says that a version **is not signed**, or that its signature is not right, nothing was installed and yours goes on as before. For a test build, wait for the next one. For a finished version, please [report it](https://github.com/movidiu64/CutSight/issues).

## What is sent

Once a day at most, CutSight asks GitHub for the list of versions. Nothing about you or your programs is sent. To stop it, untick **Look for a newer version at the start**; **Look now** still works.

[What changed in each version](https://github.com/movidiu64/CutSight/blob/main/CHANGELOG.md)
