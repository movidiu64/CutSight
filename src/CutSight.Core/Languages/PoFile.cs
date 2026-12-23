using System.Text;

namespace CutSight.Core.Languages;

/// <summary>A gettext file, as translation programs (Poedit and others) read and write it: msgid "English", msgstr "translation".</summary>
public static class PoFile
{
    public static List<(string Id, string Text)> Read(string content)
    {
        var entries = new List<(string, string)>();
        var (id, text) = (new StringBuilder(), new StringBuilder());
        StringBuilder? into = null;
        foreach (string raw in content.Split('\n'))
        {
            string line = raw.Trim();
            if (line.StartsWith("msgid ", StringComparison.Ordinal))
            {
                End();
                into = id;
                line = line[6..].Trim();
            }
            else if (line.StartsWith("msgstr ", StringComparison.Ordinal))
            {
                into = text;
                line = line[7..].Trim();
            }
            if (into is not null && line.Length >= 2 && line[0] == '"' && line[^1] == '"')
                Unquote(line.AsSpan(1, line.Length - 2), into);
        }
        End();
        return entries;

        void End()
        {
            if (into is not null)
                entries.Add((id.ToString(), text.ToString()));
            id.Clear();
            text.Clear();
        }
    }

    private static void Unquote(ReadOnlySpan<char> quoted, StringBuilder into)
    {
        for (int i = 0; i < quoted.Length; i++)
        {
            if (quoted[i] == '\\' && i + 1 < quoted.Length)
                into.Append(quoted[++i] switch { 'n' => '\n', 't' => '\t', 'r' => '\r', var other => other });
            else
                into.Append(quoted[i]);
        }
    }

    public static string Quote(string text) =>
        "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r").Replace("\t", "\\t") + "\"";
}
