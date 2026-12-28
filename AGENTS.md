# CutSight

G-code simulator for a CNC shop: a Notepad++ plugin with a 3D viewer, for 3-axis milling, turning and wire EDM.

| Where | What |
|---|---|
| `src/CutSight.Core` | Reads and runs programs, material removal, measuring, checks. No UI: all of it is unit-tested, on any system |
| `src/CutSight.Desktop` | The viewer, with Avalonia (`ViewerControl.*.cs` by feature), and the editor for its own window (`ProgramText`). For Windows and Linux |
| `src/CutSight.NppBridge` | The C++ plugin of Notepad++, joined to the viewer by a named pipe |
| `src/CutSight.Step` | The converter for STEP files, in Rust, with solidcore. Built only when it changes: [how](src/CutSight.Step/README.md) |
| `src/CutSight.Setup` | The installer, with Inno Setup: [how](src/CutSight.Setup/README.md) |
| `src/CutSight.Linux` | The packages for Linux, a `.deb` and an AppImage: [how](src/CutSight.Linux/README.md) |
| `docs/controls` | What each code does on each control, from which source, and how sure it is. Also the text of the tips in Notepad++ |
| `site` | The guide in English and Romanian, published on GitHub Pages: [how](site/README.md) |
| `tools` | `check.sh` (what the CI checks, on Linux), `texts.cs` (are all texts translated), `inspect.cs` (a program read without the viewer), `sign-files.cs` (signs the files of a version, [how](docs/signed-updates.md)), `viewer-process.cs` (Windows: `--mcp` and an update of a running viewer), `setup-check.cs` (Windows: the installer), `docked-check.cs` (Windows: the viewer in Notepad++, with mouse and keys), `linux-check.sh` (the packages for Linux, installed and started), `icons-font.py` (the icons), `control_status.py` |

More: [architecture](docs/architecture.md) (parts, data flow, units and axes), [roadmap](docs/roadmap.md) (what comes next).

## Rules

- **Private files stay out.** NC programs, manuals and any other files that someone hands over are for reading
  only. None of their content, names or origin goes into code, tests, samples, docs, the changelog or commit messages.
  Tests and samples have invented geometry. A manual may be named as the source of a rule, with its page.
- **Commits are the maintainer's.** Name and e-mail as in the older commits on `main` (`movidiu64
  <movidiu64@users.noreply.github.com>`; set both in a new clone), and no Claude lines at the end of messages.
- **`main` only after the maintainer has tried the branch and said yes.** The same for a release.
- **Never guess silently.** What a control does comes from a source. What is assumed or left out gets a message in the
  program and its own mark in `docs/controls`. A wrong path that looks right can break a machine.
- Code, comments, commits and docs are in English, in short plain sentences. Talk with the maintainer in Romanian.

## Conventions

- Inside Core: millimetres, mm/min, zero-based lines; one-based only when shown. Numbers are formatted with the invariant culture.
- What the user sees goes under `## [Unreleased]` in `CHANGELOG.md`, told from the user's side, and in `README.md` or
  `docs/roadmap.md` where they speak of it.
- A text that people see goes through the translations: `LocalText` in Core, `T($"…")` in the code of the viewer, `{l:T '…'}` in
  its XAML. The English text is the key; `dotnet run tools/texts.cs -- --update` puts new ones into
  `src/CutSight.Core/Languages/ro.po`, where they are translated, and names those that could not be seen.
  The few texts of the plugin itself have theirs in `src/CutSight.NppBridge/src/Texts.h` (`Text("…")` in its code).
  Text of a program, codes and names of controls stay as they are.
  In Romanian, the words of the shop: "mouse" stays "mouse" (mouse-ul, mouse-ului), not "maus".
- New geometry or logic goes into Core with tests; the viewer only shows it.
- New commands of the viewer go into its menus, not into new buttons on the bar, with an icon and one line of detail in the
  style of `MenuStyles.axaml`.
- A setting that a program can carry goes into the `CUTSIGHT` comments too ([settings](docs/settings-in-comments.md)), with its tip in `CodeTip.h`.

## Skills

In `.claude/skills`; each `SKILL.md` can be read by any AI tool, and by people.

| Skill | When |
|---|---|
| `check-cutsight` | Before every push: build and test everything on Linux |
| `inspect-program` | A program is read wrong, or to prove that a change leaves other programs as they were |
| `control-codes` | A code, a cycle or a whole control is added or changed |
| `ship-cutsight` | Branch, test build, `main`, release (for the maintainer's own sessions) |

`skills/` is another thing: skills for AI programs that *use* CutSight through its MCP tools.
A contribution from someone else goes through a pull request, under that person's own name: see [CONTRIBUTING.md](CONTRIBUTING.md).
