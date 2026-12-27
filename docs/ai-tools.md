# CutSight for AI programs (MCP)

An AI program on the same computer, such as Claude Desktop or Claude Code, can use the CutSight window that is open: open a program, read its messages, move the simulation to a line, measure the program and the stock, turn the part and take a picture. It does so through the [Model Context Protocol](https://modelcontextprotocol.io), which many of these programs know.

## Turn it on

1. In CutSight: **Settings → AI programs → Let AI programs of this computer use CutSight**. It is off until then.
2. **Copy the connection**, and paste it in the MCP settings of the AI program. In Claude Desktop: Settings → Developer → Edit Config. It looks like this, with the folder of your CutSight:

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

   On Linux the command is `/usr/lib/cutsight/CutSight`, or the AppImage file.

   If the file has an `mcpServers` part already, add only the `"cutsight"` entry to it.
3. Start the AI program again.
4. Only if you want the AI to change programs too: **Let them also change the program in Notepad++**, under the first setting. It is off until you tick it, and works at once.

## What it can do

| Tool | What it does |
|---|---|
| `status` | The open program, how it was read, sizes, time, number of messages, what was checked and what was not, the stock, where the simulation is; whether the text is the one of Notepad++, and whether the file on the disk is the same |
| `open_program` | Opens an NC program of this computer, and starts CutSight if it is not open (linked to Notepad++ when that runs). With two windows of CutSight open, the one opened first answers. With Notepad++, it answers for the text in its tab, also when the file was changed since |
| `messages` | Errors, warnings, assumptions and codes not simulated, with their lines |
| `program_lines` | The text of the program, also what is not saved yet in Notepad++ |
| `settings_help` | The [`CUTSIGHT` comments](settings-in-comments.md) for stock, vise, tools and so on, with their letters, units and examples; all, or one such as `VISE` |
| `edit_lines` | Replaces, adds or takes away lines of the open program, in Notepad++. Off until you allow it (step 4) |
| `operations` | The operations with tool, lines, time and lengths |
| `simulate` | Puts the tool at a line, a time, the start or the end, or one move further or back |
| `show` | The view (top, front, …), direction, zoom, stock on or off, a section across X, Y or Z, the path of one operation only |
| `measure_program` | What a line describes: start, end, length, angle, radius, diameter, centre; or the distance between two lines; on a lathe with X as a diameter |
| `holes` | Where a tool goes straight down: X, Y, depth, and each tool that goes there |
| `measure_stock` | The stock at X, Y: its height and depth there, the width of the pocket, slot or wall, the diameter of a round hole or boss; on a lathe the diameters of the material at Z |
| `compare` | The stock against a part (STEP or STL) or the stock of another program: how much is the same, too deep or left, and the worst places, on a lathe by diameter and Z; with another program also what changed for each tool |
| `screenshot` | A picture of the CutSight window or of the 3D view, and of nothing else on the screen |

Lines are counted from 1 and lengths are millimetres, also for inch programs.

## What it cannot do

- It cannot write a file, nor save one. That stays with you, in Notepad++.
- It cannot change a program unless you allow it. Then `edit_lines` changes lines in the Notepad++ tab that is in front, and one Undo takes back the whole change. It has to name the old text of the lines too. When that is not what they say, when you typed something meanwhile, when the file is read-only or when Notepad++ is not there, nothing changes and the AI is told why.
- `open_program` takes only files that are NC programs by their name (`.nc`, `.iso`, `.h`, …, or a number such as `O1001`), on a drive of this computer. `compare` takes `.step`, `.stp` and `.stl` files too. With the [folder of the CAM program](cam-folder.md) beside the program, `compare` without a path takes its part.
- Nothing listens on the network. The AI program starts `CutSight.exe --mcp` itself and talks to it directly; that process reaches the window through a named pipe that only programs of the same user can open.

**What it reads leaves the computer if the AI does.** CutSight sends nothing by itself, but an AI program passes messages, lines and pictures on to its service. Leave this off for programs that must not get there.

**Read each change before the program runs.** An AI can write a wrong number as easily as a right one, and one Undo is all it takes to be back.

A simulation is not a proof. What an AI says about a program needs the same check at the machine as before.

## For developers

`CutSight.exe --mcp` → `ToolHost` (the protocol, with the official C# SDK) → `RemoteClient` ══ pipe `CutSight.Remote.v1.<session id>` (on Linux the name of the user) ══ `RemoteServer` in the viewer → `ViewerControl.Remote.cs`. The tools are described in `ViewerTools`. `settings_help` is answered by `ToolHost` itself, with the text of [settings-in-comments.md](settings-in-comments.md) (`SettingsHelp`). On the pipe there is one connection for each tool, with one line of JSON each way: `{"tool":"simulate","arguments":{"line":12}}`, answered by `{"text":"…","picture":"<PNG, base64>","failed":true}`, the last two only when they apply. With several viewers open, the first one answers.
