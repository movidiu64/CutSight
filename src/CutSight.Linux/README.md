# The packages for Linux

`package.sh` makes two of them from the published viewer and the converter for STEP files, for 64-bit PCs:

- **`CutSight-…-linux-x64.deb`** for Debian, Ubuntu, Mint: the files in `/usr/lib/cutsight`, `cutsight` in `/usr/bin`, an entry in the menu (`cutsight.desktop`) and the type of CNC programs (`cutsight.xml`), so that a double click opens them.
- **`CutSight-…-linux-x64.AppImage`** for the others: the same files as a squashfs behind the runtime of [AppImage](https://github.com/AppImage/type2-runtime), at a fixed release.

```sh
dotnet publish src/CutSight.Desktop -c Release -r linux-x64 --self-contained true -p:SatelliteResourceLanguages=en -p:DebugType=none -o out/viewer-linux
src/CutSight.Step/build.sh linux out/step-linux
src/CutSight.Linux/package.sh 0.10.0 out/viewer-linux out/step-linux out
tools/linux-check.sh out/CutSight-0.10.0-linux-x64.deb out/CutSight-0.10.0-linux-x64.AppImage
```

`linux-check.sh` installs the `.deb`, starts both, and removes it again: for a cloud container or the CI. The workflow does all this for each build, also on an old Ubuntu.

## Choices

- **Each system has only its own parts.** Published for one system (`-r`), the viewer has the window library of that one alone: see `OnlyFor` in `CutSight.Desktop.csproj`.
- **.NET is inside, ICU is not.** Each distribution has ICU in another version, and .NET does not start where it finds none it knows. CutSight needs it only for the language of the system, which `Language` reads itself.
- **glibc 2.28 or newer** (Debian 10, Ubuntu 20.04, RHEL 8), which is what the converter is linked against. `linux-check.sh` fails when something asks for more.
- **OpenGL through GLX**, so on Wayland the window runs in XWayland, which the desktops have.
- **The AppImage replaces itself** at an update (`AppImage` in Core, `Updates`). The `.deb` does not: that needs the rights of the administrator, so the viewer opens the page of the versions.
- **`.h`, `.iso` and `.txt` are not taken** for CNC programs by a double click: they are something else to most people. They open from CutSight, or dropped on it.
