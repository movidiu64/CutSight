using System.Text.Json;
using CutSight.Core.Editing;

namespace CutSight.Core.Remote;

/// <summary>Lines of the open program that an AI program wants changed. Numbers from 1, both included.</summary>
/// <param name="Old">What it thinks they say.</param>
/// <param name="New">What takes their place; empty: they are taken away.</param>
public sealed record LineEdit(int First, int Last, string Old, string New)
{
    /// <summary>The edits in a request, or why they cannot be read.</summary>
    public static (IReadOnlyList<LineEdit> Edits, string? Problem) Read(RemoteRequest request)
    {
        const string form = "edits takes a list of {\"first\", \"last\", \"old_text\", \"new_text\"}.";
        if (request.Arguments.ValueKind != JsonValueKind.Object || !request.Arguments.TryGetProperty("edits", out var list)
            || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() == 0)
            return ([], form);
        var edits = new List<LineEdit>();
        foreach (var item in list.EnumerateArray())
        {
            var one = new RemoteRequest("", item);
            if (one.Whole("first") is not { } first || one.Text("old_text") is not { } old || one.Text("new_text") is not { } @new)
                return ([], form);
            edits.Add(new LineEdit(first, one.Whole("last") ?? first, old, @new));
        }
        return (edits, null);
    }

    /// <summary>
    /// All of them as one edit of the program, or why not: one that does not fit takes the others with it. The old text must be
    /// the one in the program, so that nothing is written over that was not read.
    /// </summary>
    public static (ProgramEdit? Edit, string? Problem) Combine(string source, IReadOnlyList<LineEdit> edits)
    {
        var lines = ProgramEdit.Split(source);
        var changed = new SortedDictionary<int, string>();
        var removed = new HashSet<int>();
        int free = 1;
        foreach (var edit in edits.OrderBy(e => e.First))
        {
            string where = edit.First == edit.Last ? $"line {edit.First}" : $"lines {edit.First} to {edit.Last}";
            if (edit.First < 1 || edit.Last < edit.First || edit.Last > lines.Length)
                return (null, $"There are no {where}: the program has {lines.Length}.");
            if (edit.First < free)
                return (null, $"Two edits speak of line {edit.First}. Put them together.");
            free = edit.Last + 1;

            var now = lines[(edit.First - 1)..edit.Last];
            if (!now.SequenceEqual(Lines(edit.Old)))
                return (null, $"old_text is not what the program has. Nothing was changed. Now {where}:\n{string.Join('\n', now.Take(50))}{(now.Length > 50 ? "\n…" : "")}");
            if (edit.New.Any(c => char.IsControl(c) && c is not ('\t' or '\r' or '\n')))
                return (null, "new_text has control characters.");

            string[] after = edit.New.Length == 0 ? [] : Lines(edit.New);
            // What stays at both ends is not written again.
            int head = 0, tail = 0;
            while (head < now.Length && head < after.Length && now[head] == after[head])
                head++;
            while (tail < now.Length - head && tail < after.Length - head && now[^(tail + 1)] == after[^(tail + 1)])
                tail++;
            int from = edit.First - 1 + head, count = now.Length - head - tail;
            var put = after[head..^tail];
            if (count == 0 && put.Length > 0)
            {
                // Lines that only come in: with the one above them, or the one under them.
                bool above = head > 0;
                int beside = above ? from - 1 : from;
                changed[beside] = above ? string.Join('\n', [lines[beside], .. put]) : string.Join('\n', [.. put, lines[beside]]);
                continue;
            }
            for (int k = 0; k < count; k++)
            {
                if (k >= put.Length)
                    removed.Add(from + k);
                else
                    changed[from + k] = k == count - 1 ? string.Join('\n', put[k..]) : put[k];
            }
        }
        return changed.Count + removed.Count == 0 ? (null, "The program says this already.") : (ProgramEdit.Of(source, changed, removed), null);
    }

    /// <summary>A line end after the last line is not one more line.</summary>
    private static string[] Lines(string text)
    {
        var lines = ProgramEdit.Split(text);
        return lines is [.., _, ""] ? lines[..^1] : lines;
    }
}
