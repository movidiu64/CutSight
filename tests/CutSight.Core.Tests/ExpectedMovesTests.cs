using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CutSight.Core.Editing;
using CutSight.Core.Export;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>
/// Whole programs against the moves they are expected to give: every program in tests/programs and samples has a file
/// with its moves, arcs still as arcs. How to add one and what the files are worth: tests/programs/README.md.
/// </summary>
public class ExpectedMovesTests
{
    /// <summary>Set to 1, the files are written with what CutSight does now instead of being compared.</summary>
    private const string RenewVariable = "CUTSIGHT_RENEW_EXPECTED";
    private const string NotChecked = "no, only recorded from CutSight: it shows a change, not that the moves are right";

    /// <summary>The files have 4 digits: one more or less in the last is rounding, which is not the same on every system.</summary>
    private const double Tolerance = 0.00011;

    internal static readonly string Root = FindRoot();
    private static readonly string Folder = Path.Combine(Root, "tests", "programs");
    private static readonly Regex Number = new(@"-?\d+(\.\d+)?", RegexOptions.CultureInvariant);

    public static TheoryData<string> Programs()
    {
        var data = new TheoryData<string>();
        foreach (string file in Directory.EnumerateFiles(Folder, "*", SearchOption.AllDirectories)
            .Where(f => Path.GetExtension(f) is not (".txt" or ".md"))
            .Concat(Directory.EnumerateFiles(Path.Combine(Root, "samples"), "*.nc")).Order(StringComparer.Ordinal))
            data.Add((file.StartsWith(Folder, StringComparison.Ordinal) ? Path.GetRelativePath(Folder, file) : Path.GetRelativePath(Root, file)).Replace('\\', '/'));
        return data;
    }

    [Theory]
    [MemberData(nameof(Programs))]
    public void Moves_are_as_expected(string program)
    {
        var (text, path) = Read(program);
        string file = Path.Combine(Folder, program + ".expected.txt");
        string[] now = Describe(path);
        string[]? before = File.Exists(file) ? File.ReadAllLines(file) : null;

        if (Environment.GetEnvironmentVariable(RenewVariable) == "1")
        {
            // Who checked the moves stays only as long as the moves do.
            bool same = before is not null && Differences(Moves(before), Moves(now)).Count == 0;
            string[] renewed = [same ? before![0] : $"checked      {NotChecked}", .. now];
            if (before is null || Differences(before, renewed).Count > 0)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, string.Join('\n', renewed) + "\n");
            }
            return;
        }

        string renew = $"{RenewVariable}=1 dotnet test tests/CutSight.Core.Tests --filter \"DisplayName~{Path.GetFileName(program)}\"";
        Assert.True(before is not null, $"{program} has no expected moves yet. Write them with: {renew}");
        Assert.StartsWith("checked ", before![0]);
        var differences = Differences(before[1..], now);
        if (differences.Count == 0)
            return;
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        var report = new StringBuilder($"{program}: {differences.Count} lines are not as expected (- expected, + now; the number is the line of the program)\n");
        int shown = -1;
        foreach (var (sign, line) in differences.Take(40))
        {
            if (Regex.Match(line, @"^ *(\d+) G") is { Success: true } move && int.Parse(move.Groups[1].Value, CultureInfo.InvariantCulture) is var number
                && number != shown && number <= lines.Length)
                report.AppendLine($"  {shown = number}: {lines[number - 1].Trim()}");
            report.AppendLine($"  {sign} {line}");
        }
        if (differences.Count > 40)
            report.AppendLine($"  … and {differences.Count - 40} more");
        report.AppendLine($"Moves checked: {before[0]["checked".Length..].Trim()}").Append($"If the change is right, renew the file and look at its diff: {renew}");
        Assert.Fail(report.ToString());
    }

    /// <summary>
    /// What holds for any path, whoever wrote its expected file: it has no gaps, arcs lie on their circles, and the short
    /// lines that the viewer draws for an arc stay on it. A picture that is wrong with these right is the viewer's.
    /// </summary>
    [Theory]
    [MemberData(nameof(Programs))]
    public void Paths_are_whole_and_arcs_are_drawn_where_they_are(string program)
    {
        var (_, path) = Read(program);
        Assert.NotEmpty(path.Moves);
        foreach (var (name, moves) in MoveList.Paths(path).Where(p => p.Name != "other-face"))
        {
            for (int i = 0; i < moves.Count; i++)
            {
                var m = moves[i];
                string where = $"{name}, {MoveList.Text(m).Trim()}";
                Assert.True(double.IsFinite(m.Length) && m.Length < 1e5, where);
                Assert.True(i == 0 || Vec3.Distance(moves[i - 1].End, m.Start) < 1e-6, $"{where}: a gap before it");
                if (!m.IsArc)
                    continue;
                var (start, end) = ArcMath.Radii(m);
                Assert.True(Math.Abs(start - end) < 0.005, $"{where}: radius {start} at its start, {end} at its end");
                const double chord = 0.01;
                var points = ArcMath.Tessellate(m, chord);
                Assert.True(Vec3.Distance(points[0], m.Start) < 1e-6 && Vec3.Distance(points[^1], m.End) < 1e-6, $"{where}: drawn from or to another point");
                double drawn = 0;
                for (int k = 1; k < points.Count; k++)
                {
                    drawn += Vec3.Distance(points[k - 1], points[k]);
                    var middle = ArcMath.Radii(m with { Start = points[k - 1] + (points[k] - points[k - 1]) * 0.5, End = points[k] });
                    Assert.True(Math.Abs(middle.End - start) < 0.005 && start - middle.Start < chord + 0.005, $"{where}: drawn beside its circle");
                }
                Assert.True(Math.Abs(drawn - m.Length) < 0.02 * m.Length + 1e-6, $"{where}: {m.Length} mm long, drawn with {drawn} mm");
            }
        }
    }

    /// <summary>As the viewer reads it with its settings untouched; the folder names the control ("auto" and samples: from the program).</summary>
    private static (string Text, Toolpath Path) Read(string program)
    {
        string folder = program.Split('/')[0];
        bool sample = folder == "samples";
        string text = ProgramFile.Read(File.ReadAllBytes(Path.Combine(sample ? Root : Folder, program))).Text;
        Assert.True(sample || ControlCatalog.All.ContainsKey(folder), $"tests/programs/{folder}: the folder is the id of a control: {string.Join(", ", ControlCatalog.All.Keys)}");
        var (dialect, machine) = ControlCatalog.All[sample ? ControlCatalog.Auto : folder];
        return (text, Interpreter.Run(text, new InterpreterOptions { Dialect = dialect, Machine = machine, WireFeedIsAverage = true }));
    }

    private static string[] Describe(Toolpath path) =>
    [
        $"control      {path.Dialect.Name}{(path.IsWireEdm ? ", wire EDM" : "")}{(path.InchUnits ? ", inch (shown in mm)" : "")}",
        .. path.Diagnostics.Select(d => $"{d.Severity.ToString().ToLowerInvariant(),-12} line {d.Line + 1} [{d.Kind}]: {d.Message.ReplaceLineEndings(" ")}"),
        .. MoveList.Paths(path).SelectMany(p => (string[])[$"{p.Name}:", .. p.Moves.Select(MoveList.Text)]),
    ];

    /// <summary>The part of a file with the paths, without the messages.</summary>
    private static string[] Moves(string[] lines) => [.. lines.SkipWhile(l => l != "programmed:")];

    /// <summary>The lines that are only in one of the two, in order, as in a diff.</summary>
    private static List<(char Sign, string Line)> Differences(string[] expected, string[] now)
    {
        int first = 0, last = 0;
        while (first < expected.Length && first < now.Length && Same(expected[first], now[first]))
            first++;
        while (last < expected.Length - first && last < now.Length - first && Same(expected[^(last + 1)], now[^(last + 1)]))
            last++;
        string[] a = expected[first..^last], b = now[first..^last];
        // The longest run of lines that both have, from each pair of places to the end.
        var common = new int[a.Length + 1, b.Length + 1];
        for (int i = a.Length - 1; i >= 0; i--)
        {
            for (int j = b.Length - 1; j >= 0; j--)
                common[i, j] = Same(a[i], b[j]) ? common[i + 1, j + 1] + 1 : Math.Max(common[i + 1, j], common[i, j + 1]);
        }
        var result = new List<(char, string)>();
        for (int i = 0, j = 0; i < a.Length || j < b.Length;)
        {
            if (i < a.Length && j < b.Length && Same(a[i], b[j]))
                (i, j) = (i + 1, j + 1);
            else if (j == b.Length || (i < a.Length && common[i + 1, j] >= common[i, j + 1]))
                result.Add(('-', a[i++]));
            else
                result.Add(('+', b[j++]));
        }
        return result;
    }

    /// <summary>The same words, and numbers that differ by no more than their rounding.</summary>
    private static bool Same(string a, string b)
    {
        if (a == b)
            return true;
        if (Number.Replace(a, "#") != Number.Replace(b, "#"))
            return false;
        return Number.Matches(a).Zip(Number.Matches(b)).All(p =>
            Math.Abs(double.Parse(p.First.Value, CultureInfo.InvariantCulture) - double.Parse(p.Second.Value, CultureInfo.InvariantCulture)) <= Tolerance);
    }

    private static string FindRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "CutSight.sln")))
                return folder.FullName;
        }
        throw new DirectoryNotFoundException("CutSight.sln is in no folder above the tests");
    }
}
