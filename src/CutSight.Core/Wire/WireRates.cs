using System.Globalization;
using System.Text.RegularExpressions;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Wire;

/// <summary>
/// Cutting speeds by condition, for a program that gives no F: each condition (C001 on Sodick, S1 on Fanuc) with the
/// speed it reaches on the machine, mm/min. Written as <c>C001 F2.5 C002 F6</c>; the F may be left out.
/// The technology of a machine often gives one average instead, for a number of passes: <c>P3 F2</c> is a contour with
/// three passes, its length counted once over the time of all three.
/// </summary>
public static class WireRates
{
    private static readonly Regex Pair = new(@"\G[\s,;]*([CSP])\s*(\d{1,4})\s*[=:]?\s*(?:F\s*|(?<=[\s=:]))(\d+(?:[.,]\d+)?|[.,]\d+)(?=[\s,;]|[CSP]|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The name of a condition as the toolpath has it: C001, S1.</summary>
    public static string Name(char letter, double number) =>
        letter == 'C' ? FormattableString.Invariant($"C{number:000}") : FormattableString.Invariant($"{letter}{number:0.###}");

    /// <summary>The name of the average over a number of passes: P3.</summary>
    public static string Average(int passes) => Name('P', passes);

    /// <summary>
    /// The feed of each programmed move whose contour has a known average over all its passes. How the time splits
    /// between the passes is not known: each gets the same share, so it runs at the average times their number.
    /// </summary>
    internal static Dictionary<int, double> OverAllPasses(Toolpath toolpath, Func<int, double?> average)
    {
        var feeds = new Dictionary<int, double>();
        foreach (var shape in WirePasses.Find(toolpath))
        {
            if (average(shape.Rounds) is not double speed)
                continue;
            // The average has the time in the corners that are round on the other face only.
            foreach (var pass in shape.Passes)
            {
                double length = 0, swings = 0;
                for (int i = pass.FirstMove; i <= pass.LastMove; i++)
                {
                    length += toolpath.ProgrammedMoves[i].Length;
                    swings += SwingLength(toolpath, i);
                }
                double corners = length > 0 ? 1 + swings / length : 1;
                for (int i = pass.Span.First; i <= pass.Span.Last; i++)
                {
                    if (toolpath.ProgrammedMoves[i].EstimatedFeed)
                        feeds[i] = (pass.Kind == WirePassKind.Tab ? speed : speed * shape.Rounds) * (i >= pass.FirstMove && i <= pass.LastMove ? corners : 1);
                }
            }
        }
        return feeds;
    }

    /// <summary>The average speed of a contour over all its passes, mm/min: its length counted once, over the time cut along it.</summary>
    public static double? AverageOf(Toolpath toolpath, WireShape shape)
    {
        // The tab of an open contour is the rest of it.
        double length = shape.Length + (shape.Closed ? 0 : shape.Passes.Where(p => p.Kind == WirePassKind.Tab).Sum(p => p.Length));
        return Minutes(toolpath, shape) is > 0 and var minutes ? length / minutes : null;
    }

    /// <summary>The time all the passes take along the contour, without the ways in and back; null when a feed is not known.</summary>
    public static double? Minutes(Toolpath toolpath, WireShape shape)
    {
        double minutes = 0;
        foreach (var pass in shape.Passes)
        {
            for (int i = pass.FirstMove; i <= pass.LastMove; i++)
            {
                var move = toolpath.ProgrammedMoves[i];
                if (move.Feed <= 0)
                    return null;
                minutes += (move.Length + SwingLength(toolpath, i)) / move.Feed;
            }
        }
        return minutes;
    }

    /// <summary>What the corners on the other face alone add to a programmed move for the time (<see cref="Toolpath.SwingLength"/>).</summary>
    private static double SwingLength(Toolpath toolpath, int programmed)
    {
        double length = 0;
        for (int i = toolpath.LastMoveFor(programmed); i >= 0 && toolpath.Moves[i].ProgramIndex == programmed; i--)
            length += toolpath.SwingLength(i);
        return length;
    }

    /// <summary>The speeds of a text, by condition; null when it cannot be read. An empty text gives none.</summary>
    public static IReadOnlyDictionary<string, double>? Parse(string text, double scale = 1)
    {
        var rates = new Dictionary<string, double>();
        text = text.Trim();
        int at = 0;
        while (Pair.Match(text, at) is { Success: true } m)
        {
            double rate = double.Parse(m.Groups[3].Value.Replace(',', '.'), CultureInfo.InvariantCulture) * scale;
            if (rate is not (> 0 and < 1e5))
                return null;
            rates[Name(char.ToUpperInvariant(m.Groups[1].Value[0]), int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture))] = rate;
            at = m.Index + m.Length;
        }
        return text[at..].Trim(' ', '\t', ',', ';').Length == 0 ? rates : null;
    }

    /// <summary>The text <see cref="Parse"/> reads.</summary>
    public static string Format(IReadOnlyDictionary<string, double> rates) =>
        string.Join("  ", rates.OrderBy(r => r.Key, StringComparer.Ordinal).Select(r => FormattableString.Invariant($"{r.Key} F{r.Value:0.####}")));
}
