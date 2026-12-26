# The installer

Made with [Inno Setup](https://jrsoftware.org/isinfo.php) 6.7. `CutSight.iss` says what goes where, `Setup.pas` is its code, `Romanian.isl` has the
Romanian messages of Inno Setup (CutSight's own are in `CutSight.iss`). The Windows workflow builds it and tries it with `tools/setup-check.cs`.

```bat
dotnet publish src/CutSight.App/CutSight.App.csproj -c Release -r win-x64 --self-contained true -o out/viewer-sc
ISCC src\CutSight.Setup\CutSight.iss /DVersion=0.8.0 /DViewer=%CD%\out\viewer-sc /DPlugin=%CD%\build-npp\Release\CutSight.dll /O%CD%\out
```

`/DFast` makes a larger one in seconds, to try a change. `/DNewWindow` makes `CutSight-new-window-trial-setup.exe` from the published `CutSight.Desktop` (its
`CutSight.Desktop.exe` renamed to `CutSight.exe`): in place of "only the viewer" one chooses CutSight with its own editor. `compiler.ps1` fetches the compiler. Both the compiler and the installer run under Wine too (with its 32-bit part).

## How it works

- **The files lie as in the ZIPs**: `CutSight.dll` and the folder `viewer`, in `plugins\CutSight` of Notepad++, or without the plugin in
  `Program Files\CutSight`. So a copy made by hand is replaced where it is, and the path in the settings of an AI program stays right.
- **Older files step aside** (`*.cutsight-old`) before the new ones are written, as in the update of the viewer (`UpdateInstaller`): Windows lets a file in
  use be renamed, not deleted. Notepad++ and the `--mcp` helper of an AI program go on with them. They are deleted at the end, or at the next start of
  Windows if still in use. If the installation fails, they come back.
- **Nothing of an older version stays**: programs and libraries in `viewer` that are not in the new version are deleted. Other files are left alone.
- **An update from the viewer**: a viewer with `unins000.exe` one folder up was installed, and takes the installer of the new version instead of the ZIP. It
  starts it with `/VERYSILENT /UPDATE=1` (Windows asks for permission). Exit code 100 means that the plugin changed too.
- **Another place**, because Notepad++ was moved or added: the older installation is removed first, without its settings.
- **Double click**: what opened a file before is kept in `CutSight.before` beside it in the registry, and comes back when CutSight is removed.

| Parameter | What it does |
|---|---|
| `/NOTEPAD=folder` or `/NOTEPAD=none` | The Notepad++ to use, or only the viewer. Without it, what is found; a silent one stays with only the viewer if that was installed |
| `/TASKS=programs,heidenhain` | A double click opens `.nc` and `.tap`, and `.h` |
| `/UPDATE=1` | From the viewer: exit code 100 when the plugin changed |
| `/SETTINGS=delete` | For `unins000.exe`: deletes the settings without asking. A silent one keeps them |

The others are those of [Inno Setup](https://jrsoftware.org/ishelp/index.php?topic=setupcmdline), such as `/VERYSILENT` and `/LOG`.
