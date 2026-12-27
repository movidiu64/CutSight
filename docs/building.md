# Building CutSight

| Part | Stack |
|---|---|
| `src/CutSight.Core` | C# / .NET 10: interpreter, geometry, bridge protocol (no UI) |
| `src/CutSight.Desktop` | The viewer and its editor: Avalonia, AvaloniaEdit and OpenTK, OpenGL 3.3, for Windows and Linux |
| `src/CutSight.NppBridge` | C++17 Notepad++ plugin, CMake, no dependencies |
| `src/CutSight.Step` | Rust: the converter for STEP files, with solidcore. [How it is built](../src/CutSight.Step/README.md); the rest works without it, but for STEP files |
| `src/CutSight.Setup` | The installer, with Inno Setup. [How it works](../src/CutSight.Setup/README.md) |
| `src/CutSight.Linux` | The `.deb` and the AppImage. [How they are made](../src/CutSight.Linux/README.md) |
| `tests/CutSight.Core.Tests` | xUnit |
| `tests/CutSight.Desktop.Tests` | xUnit with Avalonia.Headless |

Requirements: .NET 10 SDK; for the plugin Visual Studio 2022 (17.12+) or newer with the C++ workload, CMake 3.20+.

```sh
dotnet test tests/CutSight.Core.Tests
dotnet run --project src/CutSight.Desktop -- samples/mill-3axis-pocket-profile.nc

cmake -S src/CutSight.NppBridge -B build-npp -A x64
cmake --build build-npp --config Release
ctest --test-dir build-npp -C Release
```

To try the plugin, copy `build-npp/Release/CutSight.dll` to `plugins\CutSight\CutSight.dll` in a Notepad++ (a portable copy is handy) and the published viewer to `plugins\CutSight\viewer\`.

## Checks

The [Windows workflow](../.github/workflows/windows.yml) builds and tests everything and makes the installer and the ZIPs for Windows, and the packages for Linux, which are tried on Ubuntu. On Linux, `tools/check.sh` does all of it that Linux can: the core tests, the samples, the viewer with its tests (without a screen), the plugin with its tests and its DLL (mingw), and the translations.

| Tool | What for |
|---|---|
| `dotnet run tools/inspect.cs -- program.nc` | What CutSight makes of a program, without the viewer: control, tools, messages, moves, a picture of the path |
| `dotnet run tools/texts.cs` | Which texts of the interface are not translated yet |
| `python tools/control_status.py` | The table of the controls in the README |

## Translations

The English text is the key. The translations of the viewer and of its messages are in `src/CutSight.Core/Languages/ro.po`, an ordinary gettext file; those of the plugin's few texts are in `src/CutSight.NppBridge/src/Texts.h`. `dotnet run tools/texts.cs -- --update` puts new texts into the file. For another language, please open an issue first.
