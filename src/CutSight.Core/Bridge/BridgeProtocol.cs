using System.Text;
using System.Text.Json;
using CutSight.Core.Editing;

namespace CutSight.Core.Bridge;

/// <summary>A message on the Notepad++ ↔ CutSight pipe. See docs/bridge-protocol.md.</summary>
public abstract record BridgeMessage;

/// <summary>Sent by the editor right after it connects.</summary>
public sealed record HelloMessage(string Client, int ProtocolVersion) : BridgeMessage;

/// <summary>The full text of the active document (editor → viewer).</summary>
public sealed record DocumentMessage(string Path, string Text, bool TooLarge = false, long Revision = 0) : BridgeMessage;

/// <summary>The caret moved to a zero-based line (editor → viewer).</summary>
public sealed record CaretMessage(int Line) : BridgeMessage;

public sealed record SelectionMessage(int First, int Last) : BridgeMessage;

/// <summary>
/// Move the editor's caret to a zero-based line (viewer → editor). <paramref name="Follow"/>: the caret goes along with
/// the simulation, so it stays where it is while another document is in front.
/// </summary>
public sealed record GotoMessage(int Line, bool Follow = false) : BridgeMessage;

/// <summary>Open this file in the editor, or show its tab if it is open already (viewer → editor).</summary>
public sealed record OpenMessage(string Path) : BridgeMessage;

/// <summary>
/// New text for some lines of the document last sent (viewer → editor), put in as one step to undo. The editor
/// does nothing when the document changed since <paramref name="Revision"/>.
/// </summary>
/// <param name="Text">
/// One line for each: its zero-based number, a tab, the new text, with \r where that goes on a further line. The number
/// alone, without a tab: the line is taken away.
/// </param>
/// <param name="Answer">The editor answers with an <see cref="EditedMessage"/>, and shows no window when it does nothing.</param>
public sealed record EditMessage(string Path, string Text, long Revision, bool Answer = false) : BridgeMessage
{
    public static EditMessage For(string path, IReadOnlyDictionary<int, string> lines, long revision) =>
        new(path, string.Concat(lines.OrderBy(l => l.Key).Select(l => FormattableString.Invariant($"{l.Key}\t{l.Value}\n"))), revision);

    public static EditMessage For(string path, ProgramEdit edit, long revision) =>
        new(path, string.Concat(edit.Lines.Keys.Union(edit.Removed).Order().Select(l => edit.Removed.Contains(l)
            ? FormattableString.Invariant($"{l}\n") : FormattableString.Invariant($"{l}\t{edit.Lines[l].Replace('\n', '\r')}\n"))), revision);
}

/// <summary>
/// What came of an <see cref="EditMessage"/> that asked for an answer (editor → viewer). When it was done, the changed document
/// was sent before this.
/// </summary>
/// <param name="Revision">That of the edit.</param>
/// <param name="Problem">Why nothing was done: "changed", "front" (another tab), "readonly", "characters" (the file cannot hold them); empty when it was done.</param>
public sealed record EditedMessage(long Revision, string Problem = "") : BridgeMessage;

/// <summary>The lines of the operation the tool or the caret is in, both included (viewer → editor); -1 for none.</summary>
/// <param name="Colour">The operation's colour in the viewer, 0xRRGGBB.</param>
/// <param name="Text">What the operation is, for the editor's tip.</param>
public sealed record OperationMessage(string Path, int First, int Last, int Colour, string Text, long Revision = 0) : BridgeMessage;

public sealed record EditorDiagnostic(int Line, string Severity, string Message);
/// <param name="Codes">What the G / M codes of the program do on its control ("G98" → text), for the editor's tips.</param>
public sealed record DiagnosticsMessage(string Path, IReadOnlyList<EditorDiagnostic> Items, long Revision = 0,
    IReadOnlyDictionary<string, string>? Codes = null) : BridgeMessage;

/// <summary>
/// Newline-delimited JSON over a named pipe, UTF-8 without BOM. One JSON object per line with
/// a "type" field. Unknown types and fields are ignored so both sides can grow independently.
/// </summary>
public static class BridgeProtocol
{
    public const int Version = 1;

    public const string PipeBaseName = "CutSight.Bridge.v1";

    public static readonly Encoding Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Pipe name for a Windows session, so that two users on one machine do not meet.</summary>
    public static string PipeNameForSession(int sessionId) => $"{PipeBaseName}.{sessionId}";

    public static string Serialize(BridgeMessage message)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            switch (message)
            {
                case HelloMessage m:
                    w.WriteString("type", "hello");
                    w.WriteString("client", m.Client);
                    w.WriteNumber("version", m.ProtocolVersion);
                    break;
                case DocumentMessage m:
                    w.WriteString("type", "document");
                    w.WriteString("path", m.Path);
                    w.WriteString("text", m.TooLarge ? "" : m.Text);
                    if (m.Revision != 0) w.WriteNumber("revision", m.Revision);
                    if (m.TooLarge) w.WriteBoolean("tooLarge", true);
                    break;
                case SelectionMessage m:
                    w.WriteString("type", "selection");
                    w.WriteNumber("first", m.First);
                    w.WriteNumber("last", m.Last);
                    break;
                case CaretMessage m:
                    w.WriteString("type", "caret");
                    w.WriteNumber("line", m.Line);
                    break;
                case GotoMessage m:
                    w.WriteString("type", "goto");
                    w.WriteNumber("line", m.Line);
                    if (m.Follow)
                        w.WriteBoolean("follow", true);
                    break;
                case OpenMessage m:
                    w.WriteString("type", "open");
                    w.WriteString("path", m.Path);
                    break;
                case EditMessage m:
                    w.WriteString("type", "edit");
                    w.WriteString("path", m.Path);
                    w.WriteNumber("revision", m.Revision);
                    w.WriteString("text", m.Text);
                    if (m.Answer) w.WriteBoolean("answer", true);
                    break;
                case EditedMessage m:
                    w.WriteString("type", "edited");
                    w.WriteNumber("revision", m.Revision);
                    w.WriteString("problem", m.Problem);
                    break;
                case OperationMessage m:
                    w.WriteString("type", "operation");
                    w.WriteString("path", m.Path);
                    w.WriteNumber("revision", m.Revision);
                    w.WriteNumber("first", m.First);
                    w.WriteNumber("last", m.Last);
                    w.WriteNumber("colour", m.Colour);
                    w.WriteString("text", m.Text);
                    break;
                case DiagnosticsMessage m:
                    w.WriteString("type", "diagnostics");
                    w.WriteString("path", m.Path);
                    if (m.Revision != 0) w.WriteNumber("revision", m.Revision);
                    w.WriteStartArray("items");
                    foreach (var item in m.Items)
                    {
                        w.WriteStartObject();
                        w.WriteNumber("line", item.Line);
                        w.WriteString("severity", item.Severity);
                        w.WriteString("message", item.Message);
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                    if (m.Codes is { Count: > 0 })
                    {
                        w.WriteStartObject("codes");
                        foreach (var (code, text) in m.Codes)
                            w.WriteString(code, text);
                        w.WriteEndObject();
                    }
                    break;
                default:
                    throw new ArgumentException($"Unknown message {message.GetType().Name}", nameof(message));
            }
            w.WriteEndObject();
        }
        return Encoding.GetString(stream.ToArray());
    }

    /// <summary>Parses one line; returns null for malformed JSON or an unknown type.</summary>
    public static BridgeMessage? Parse(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var type))
                return null;

            return type.GetString() switch
            {
                "hello" => new HelloMessage(GetString(root, "client"), GetInt(root, "version")),
                "document" => new DocumentMessage(GetString(root, "path"), GetString(root, "text"),
                    root.TryGetProperty("tooLarge", out var large) && large.ValueKind == JsonValueKind.True, Revision(root)),
                "selection" when root.TryGetProperty("first", out var first) && first.TryGetInt32(out int a)
                    && root.TryGetProperty("last", out var last) && last.TryGetInt32(out int b)
                    && a >= 0 && b > a && b < int.MaxValue => new SelectionMessage(a, b),
                "caret" => new CaretMessage(GetInt(root, "line")),
                "goto" => new GotoMessage(GetInt(root, "line"),
                    root.TryGetProperty("follow", out var follow) && follow.ValueKind == JsonValueKind.True),
                "open" => new OpenMessage(GetString(root, "path")),
                "edit" => new EditMessage(GetString(root, "path"), GetString(root, "text"), Revision(root),
                    root.TryGetProperty("answer", out var answer) && answer.ValueKind == JsonValueKind.True),
                "edited" => new EditedMessage(Revision(root), GetString(root, "problem")),
                "operation" => new OperationMessage(GetString(root, "path"), GetInt(root, "first"), GetInt(root, "last"),
                    GetInt(root, "colour"), GetString(root, "text"), Revision(root)),
                "diagnostics" when root.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array
                    && root.TryGetProperty("path", out var path) && path.ValueKind == JsonValueKind.String
                    => ReadDiagnostics(path.GetString()!, items, Revision(root)) is { } d ? d with { Codes = ReadCodes(root) } : null,
                _ => null,
            };
        }
        catch (JsonException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static string GetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";

    private static long Revision(JsonElement root) =>
        root.TryGetProperty("revision", out var rev) && rev.TryGetInt64(out long value) ? value : 0;

    private static DiagnosticsMessage? ReadDiagnostics(string path, JsonElement items, long revision)
    {
        var result = new List<EditorDiagnostic>();
        foreach (var item in items.EnumerateArray())
        {
            if (!item.TryGetProperty("line", out var number) || !number.TryGetInt32(out int line) || line < 0 ||
                !item.TryGetProperty("message", out var text) || text.ValueKind != JsonValueKind.String)
                return null;
            string severity = GetString(item, "severity");
            if (severity is "error" or "warning" or "info")
                result.Add(new EditorDiagnostic(line, severity, text.GetString()!));
        }
        return new DiagnosticsMessage(path, result, revision);
    }

    private static IReadOnlyDictionary<string, string>? ReadCodes(JsonElement root)
    {
        if (!root.TryGetProperty("codes", out var codes) || codes.ValueKind != JsonValueKind.Object)
            return null;
        var result = new Dictionary<string, string>();
        foreach (var p in codes.EnumerateObject())
        {
            if (p.Value.ValueKind == JsonValueKind.String)
                result[p.Name] = p.Value.GetString()!;
        }
        return result;
    }

    private static int GetInt(JsonElement root, string name) =>
        root.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out int v) ? v : 0;
}
