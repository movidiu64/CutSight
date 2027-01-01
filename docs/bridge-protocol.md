# Bridge protocol (version 1)

Notepad++ and the viewer talk over a Windows named pipe:

```
\\.\pipe\CutSight.Bridge.v1.<session id>
```

`<session id>` is the Windows session of the two processes, so that users on the same machine do not see each other's viewer. The viewer is the server (one editor at a time, restricted to the current user); the plugin is the client and reconnects every second while the viewer is not there.

Only a viewer that the plugin starts opens the pipe: `CutSight.exe --dock <panel HWND>` in the panel, `CutSight.exe --notepad` in a window of its own. One that was started by itself has no link. A window with `--notepad` that stays open after Notepad++ and is edited in closes the pipe, so that the next Notepad++ starts another viewer.

## Framing

- UTF-8 without BOM, one JSON object per line, lines end with `\n`.
- Every object has a `"type"` field. Unknown types and unknown fields are ignored, so either side can add messages without breaking the other.
- Line numbers are zero-based.

## Messages

| Type | Direction | Fields | Meaning |
|---|---|---|---|
| `hello` | editor → viewer | `client` (string), `version` (number) | Sent once after connecting. |
| `document` | editor → viewer | `path` (string, may be empty), `text` (string) | The whole text of the active document. Sent on connect, when the active tab changes and 300 ms after the last edit. |
| `caret` | editor → viewer | `line` (number) | The caret moved to another line. |
| `selection` | editor → viewer | `first`, `last` (numbers) | Inclusive zero-based range of selected lines. A selection ending at column zero excludes that last line. A new `caret` clears the range. |
| `goto` | viewer → editor | `line` (number), `follow` (`true`, optional) | Move the caret to this line of the document sent last and scroll it into view. Its tab is brought to the front, but not with `follow`: that is the caret going along with the simulation, left out while another document is in front. The viewer sends no more of these once a `caret`, `selection` or `document` comes while it plays: somebody works there. Play or a step starts them again. |
| `open` | viewer → editor | `path` (string) | Open this file (or show its tab if it is open already). Sent when a program is opened in the viewer (Open, or dropped on it). |
| `edit` | viewer → editor | `path`, `revision`, `text` | New text for some lines of the document sent with this `revision`: in `text`, one line for each, with its number, a tab and its new content. The plugin puts them in as one undo step, or says that the document has changed since (or is read-only) and does nothing. `\r` in the new content starts a further line, and a number alone, without a tab, takes the line away: only the settings of a program (CUTSIGHT comments) and an AI program add and remove lines. With `answer`: `true`, the plugin shows no window and answers with `edited`. |
| `edited` | editor → viewer | `revision`, `problem` | What came of an `edit` with `answer`: an empty `problem` when it was done (the changed `document` comes before it), otherwise why nothing was: `changed`, `front` (another tab is in front), `readonly` or `characters` (an ANSI file cannot hold them). |
| `operation` | viewer → editor | `path`, `revision`, `first`, `last`, `colour`, `text` | The lines of the operation the tool or the caret is in, both included, for a bar in the margin: `colour` is `0xRRGGBB` as a number, `text` the tip over the margin. `first` = -1: none. Sent when the operation changes and for each new `revision`; the plugin ignores another one. |
| `diagnostics` | viewer → editor | `path`, `items` | Replace markers on the matching G-code buffer only. An empty array clears them. Each item carries `line`, `severity` (`error`, `warning`, `info`) and `message`. |

Examples:

```json
{"type":"hello","client":"notepad++","version":1}
{"type":"document","path":"C:\\NC\\O1001.nc","text":"G0 X0 Y0\r\nG1 X10 F100\r\n"}
{"type":"caret","line":1}
{"type":"selection","first":2,"last":7}
{"type":"goto","line":12}
{"type":"open","path":"C:\\NC\\O1001.nc"}
{"type":"edit","path":"C:\\NC\\O1001.nc","revision":7,"text":"0\tN10 G0 X0 Y0\n1\tN20 G1 X10 F100\n"}
{"type":"diagnostics","path":"part.nc","items":[{"line":2,"severity":"warning","message":"Missing feed"}]}
```

A document can include a positive numeric `revision`. When present the viewer echoes it in diagnostics. The plugin ignores stale revisions and removes its markers on disconnect. Older peers can omit this field.

## Docking

The pipe does not carry window handles. The plugin passes its panel to the viewer on the command line (`CutSight.exe --dock <HWND>`, decimal or `0x…`), and the viewer's window becomes a child of that panel.

## Notes

- The plugin converts ANSI documents to UTF-8 before sending them.
- Above 64 MiB the plugin sends a document with empty text and an extra boolean field `tooLarge: true`. The viewer clears the previous path and reports the limit.
- Only programs are sent by themselves: documents coloured as G-code, those of an extension that other languages use too, and plain text or a new document as soon as one line of it could be a block (`MayBeGCode` in `GCodeSniff.h`). Another file in front, such as JSON, leaves the viewer as it is. "Send current document" sends any.
- "Live sync" (CutSight menu) turns automatic sending off; `goto` still works and "Send current document" sends on demand.
