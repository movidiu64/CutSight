using System.Globalization;
using System.Text.RegularExpressions;
using CutSight.Core.Analysis;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Measure;
using CutSight.Core.Toolpaths;
using CutSight.Core.Wire;
using static CutSight.Core.Languages.Language;

namespace CutSight.Core.Export;

/// <summary>What a setup sheet is made from.</summary>
/// <param name="Name">The program: its file name.</param>
public sealed record SetupSheetSource(string Name, Toolpath Toolpath, ToolpathTimeline Timeline)
{
    /// <summary>A line under the name, e.g. <see cref="SetupSheet.TitleOf"/>.</summary>
    public string? Title { get; init; }

    public DateTime Date { get; init; } = DateTime.Now;

    public string? Control { get; init; }

    /// <summary>The finished part; null without one, then the path is drawn.</summary>
    public Heightmap? Part { get; init; }

    /// <summary>The finished part of a lathe, in place of <see cref="Part"/>.</summary>
    public TurnedStock? Turned { get; init; }

    /// <summary>What holds it there.</summary>
    public SimpleFixture? Clamping { get; init; }

    /// <summary>The stock is worked out from the cuts, not given.</summary>
    public bool StockEstimated { get; init; }

    public string? Fixture { get; init; }

    /// <summary>Wire: its diameter, mm, when it is known.</summary>
    public double? WireDiameter { get; init; }

    public IReadOnlyList<Diagnostic> Messages { get; init; } = [];

    /// <summary>What was checked and what was not.</summary>
    public IReadOnlyList<ProgramCheck> Checks { get; init; } = [];

    public IReadOnlyList<KeptDimension> Dimensions { get; init; } = [];

    /// <summary>Where the large picture looks from, as <see cref="PictureView"/>.</summary>
    public (double Yaw, double Pitch) View { get; init; } = Isometric;

    public static (double Yaw, double Pitch) Isometric => (-Math.PI / 4, 35.264 * Math.PI / 180);

    public string Version { get; init; } = "";
}

/// <summary>
/// The setup sheet of a program, for the machine: the part from two sides, the stock with the program zero, the tools
/// with their lengths and holders, the operations with their times, and what is still open. On A4, as a PDF.
/// </summary>
public sealed partial class SetupSheet
{
    private const double Margin = 36, Bottom = PdfDocument.Height - 44, Inner = PdfDocument.Width - 2 * Margin;
    private const double Small = 8, RowHeight = 13;

    /// <summary>Messages of one kind that are written out; the rest are only counted.</summary>
    private const int MostProblems = 14;

    /// <summary>More moves than this are not drawn as lines.</summary>
    private const int MostLines = 20_000;

    private static readonly PdfColour Ink = new(0.13, 0.15, 0.19), Quiet = new(0.42, 0.45, 0.50), Rule = new(0.80, 0.82, 0.85);
    private static readonly PdfColour Accent = new(0.10, 0.36, 0.62), Bad = new(0.75, 0.15, 0.15), Warn = new(0.72, 0.45, 0.0), Good = new(0.12, 0.50, 0.24);
    private static readonly PdfColour StockColour = new(0.82, 0.84, 0.87);

    // One for each tool, in the order they are used: light enough to read lines and text over.
    private static readonly PdfColour[] ToolColours =
    [
        new(0.62, 0.80, 0.95), new(0.65, 0.88, 0.72), new(0.97, 0.86, 0.52), new(0.94, 0.70, 0.68),
        new(0.80, 0.72, 0.93), new(0.98, 0.76, 0.52), new(0.58, 0.87, 0.87), new(0.93, 0.70, 0.86),
    ];

    private readonly SetupSheetSource _source;
    private readonly Toolpath _toolpath;
    private readonly PdfDocument _document;
    private readonly List<int> _tools; // numbers, in the order of first use
    private PdfPage _page;
    private double _y;

    private SetupSheet(SetupSheetSource source)
    {
        _source = source;
        _toolpath = source.Toolpath;
        _document = new PdfDocument { Title = T($"Setup sheet {source.Name}") };
        _tools = [.. _toolpath.Operations.Select(o => o.Tool).Distinct()];
        _page = _document.AddPage();
    }

    public static PdfDocument Create(SetupSheetSource source, CancellationToken cancel = default)
    {
        var sheet = new SetupSheet(source);
        sheet.Header();
        if (source.Turned is null)
            sheet.Pictures(cancel);
        else
            sheet.TurnedPicture(source.Turned);
        sheet.Summary();
        if (source.Toolpath.IsWireEdm)
        {
            sheet.StartHoles();
            sheet.Passes();
        }
        else if (source.Toolpath.IsTurning)
        {
            sheet.TurningTools();
            sheet.TurningOperations();
            sheet.Diameters();
        }
        else
        {
            sheet.Tools();
            sheet.Operations();
        }
        sheet.Dimensions();
        sheet.Checks();
        sheet.Problems();
        sheet.Notes();
        sheet.Footers();
        return sheet._document;
    }

    [GeneratedRegex(@"\(([^()]*)\)|;(.*)$|^\s*(?:\d+\s+)?BEGIN\s+PGM\s+(\S+)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Heading { get; }

    [GeneratedRegex(@"\bG\s*\d", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Code { get; }

    [GeneratedRegex(@"^(?:T|TOOL)\s*\d", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ToolComment { get; }

    /// <summary>What the program calls itself: the first comment of its first lines, or the name in BEGIN PGM.</summary>
    public static string? TitleOf(string text)
    {
        foreach (var span in text.AsSpan().EnumerateLines())
        {
            string line = span.ToString();
            var match = Heading.Match(line);
            // Once the program does something, a comment is about that line.
            if (!line.TrimStart().StartsWith('%') && Code.IsMatch(match.Success ? line.Remove(match.Index, match.Length) : line))
                return null;
            string title = string.Concat(match.Groups.Values.Skip(1).Select(g => g.Value)).Trim();
            // Not a setting or the list of tools many CAM systems put first.
            if (title.StartsWith("CUTSIGHT", StringComparison.OrdinalIgnoreCase) || ToolComment.IsMatch(title))
                continue;
            if (title.Any(char.IsLetter))
                return title;
        }
        return null;
    }

    // ---------------------------------------------------------------- values

    private double Unit => _toolpath.InchUnits ? 1 / 25.4 : 1;

    private string UnitName => _toolpath.InchUnits ? "in" : "mm";

    private string L(double mm)
    {
        string text = (mm * Unit).ToString(_toolpath.InchUnits ? "0.####" : "0.###", CultureInfo.InvariantCulture);
        return text == "-0" ? "0" : text;
    }

    private static string Time(double seconds)
    {
        if (!(seconds < TimeSpan.MaxValue.TotalSeconds))
            return "-";
        var time = TimeSpan.FromSeconds(Math.Round(Math.Max(seconds, 0)));
        return time.TotalHours >= 1 ? ToolpathTimeline.FormatDuration(time) : time.ToString(@"m\:ss", CultureInfo.InvariantCulture);
    }

    /// <summary>One value, or from the smallest to the largest.</summary>
    private static string Range(IEnumerable<double> values, string format)
    {
        var all = values.Where(v => v > 0).ToList();
        if (all.Count == 0)
            return "-";
        string low = all.Min().ToString(format, CultureInfo.InvariantCulture), high = all.Max().ToString(format, CultureInfo.InvariantCulture);
        return low == high ? low : $"{low} – {high}";
    }

    private static string Lines(int first, int last) => first == last ? $"{first + 1}" : $"{first + 1} – {last + 1}";

    private PdfColour ColourOf(int tool) => _tools.IndexOf(tool) is >= 0 and var i ? ToolColours[i % ToolColours.Length] : StockColour;

    private double Seconds(int first, int last) =>
        first < 0 || last < first ? 0 : _source.Timeline.StartOf(last + 1) - (first == 0 ? 0 : _source.Timeline.StartOf(first));

    private IEnumerable<Move> MovesOf(Operation operation) =>
        operation.FirstMove < 0 ? [] : _toolpath.Moves.Skip(operation.FirstMove).Take(operation.LastMove - operation.FirstMove + 1);

    // ---------------------------------------------------------------- page

    private void Header()
    {
        _y = Margin + 14;
        _page.Text(Margin, _y, 17, PdfText.Fit(_source.Name, Inner - 130, 17, true), true, Ink);
        _page.Text(PdfDocument.Width - Margin, _y - 5, 9, T("SETUP SHEET"), true, Accent, 1);
        _page.Text(PdfDocument.Width - Margin, _y + 6, Small, _source.Date.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), false, Quiet, 1);
        if (!string.IsNullOrWhiteSpace(_source.Title))
        {
            _y += 14;
            _page.Text(Margin, _y, 10, PdfText.Fit(_source.Title, Inner - 130, 10), false, Quiet);
        }
        _y += 8;
        _page.Line(Margin, _y, PdfDocument.Width - Margin, _y, 1.2, Accent);
        _y += 10;
    }

    /// <summary>Makes sure there is room for the next thing, on a new page if need be. True when it started one.</summary>
    private bool Room(double height)
    {
        if (_y + height <= Bottom)
            return false;
        _page = _document.AddPage();
        _y = Margin;
        return true;
    }

    private void Section(string title, double room = 3 * RowHeight)
    {
        _y += 14;
        Room(20 + room);
        _y += 4;
        _page.Text(Margin, _y, 10.5, title, true, Accent);
        _y += 5;
    }

    private void Footers()
    {
        for (int i = 0; i < _document.Pages.Count; i++)
        {
            var page = _document.Pages[i];
            double y = PdfDocument.Height - 24;
            page.Line(Margin, y - 10, PdfDocument.Width - Margin, y - 10, 0.5, Rule);
            page.Text(Margin, y, 7, $"CutSight {_source.Version}".TrimEnd() + " · " + T("Simulation only: check offsets, clamping and tool lengths at the machine."), false, Quiet);
            page.Text(PdfDocument.Width - Margin, y, 7, $"{i + 1} / {_document.Pages.Count}", false, Quiet, 1);
        }
    }

    private sealed record Column(string Header, double Width, double Align = 0, bool Wraps = false);

    private sealed record Cell(string Text, PdfColour? Colour = null, bool Bold = false)
    {
        public static implicit operator Cell(string text) => new(text);
    }

    /// <summary>A table over the whole width: the last wrapping column takes what the others leave. A row may start with a colour.</summary>
    private void Table(IReadOnlyList<Column> columns, IEnumerable<(PdfColour? Swatch, IReadOnlyList<Cell> Cells)> rows)
    {
        const double gap = 6;
        double left = Inner - columns.Sum(c => c.Width);
        var widths = columns.Select(c => c.Wraps ? c.Width + left / columns.Count(x => x.Wraps) : c.Width).ToArray();
        Head();
        foreach (var (swatch, cells) in rows)
        {
            var lines = cells.Select((cell, i) => columns[i].Wraps
                ? PdfText.Wrap(cell.Text, widths[i] - gap, Small, cell.Bold) : [PdfText.Fit(cell.Text, widths[i] - gap, Small, cell.Bold)]).ToList();
            double height = RowHeight + (lines.Max(l => l.Count) - 1) * 9.5;
            if (Room(height))
                Head();
            double x = Margin;
            for (int i = 0; i < lines.Count; i++)
            {
                for (int k = 0; k < lines[i].Count; k++)
                {
                    _page.Text(x + (swatch is not null && i == 0 ? 11 : 0) + columns[i].Align * (widths[i] - gap), _y + 9 + 9.5 * k, Small,
                        lines[i][k], cells[i].Bold, cells[i].Colour ?? Ink, columns[i].Align);
                }
                x += widths[i];
            }
            if (swatch is { } colour)
            {
                _page.Area(Margin, _y + 2.8, 7, 7, colour);
                _page.Frame(Margin, _y + 2.8, 7, 7, 0.4, Quiet);
            }
            _y += height;
            _page.Line(Margin, _y, PdfDocument.Width - Margin, _y, 0.4, Rule);
        }

        void Head()
        {
            double x = Margin;
            for (int i = 0; i < columns.Count; i++)
            {
                _page.Text(x + columns[i].Align * (widths[i] - gap), _y + 9, 7.5, columns[i].Header, true, Quiet, columns[i].Align);
                x += widths[i];
            }
            _y += RowHeight;
            _page.Line(Margin, _y, PdfDocument.Width - Margin, _y, 0.8, Quiet);
        }
    }

    // ---------------------------------------------------------------- pictures

    private void Pictures(CancellationToken cancel)
    {
        const double height = 205, gap = 12, large = 292, small = Inner - gap - large;
        Vec3 min, max;
        if (_source.Part is { } part)
        {
            (min, max) = (part.Stock.Min, part.Stock.Max);
        }
        else if (!_toolpath.Bounds.IsEmpty)
        {
            (min, max) = (_toolpath.Bounds.Min, _toolpath.Bounds.Max);
        }
        else
        {
            return;
        }

        Picture(Margin, large, _source.View, min, max, 0.05);

        // From above, with the program zero in it unless that is far away from the part.
        var size = max - min;
        double reach = Math.Max(size.X, size.Y);
        bool zero = min.X - reach < 0 && max.X + reach > 0 && min.Y - reach < 0 && max.Y + reach > 0;
        var low = zero ? Vec3.Min(min, new Vec3(0, 0, min.Z)) : min;
        var high = zero ? Vec3.Max(max, new Vec3(0, 0, max.Z)) : max;
        double x = Margin + large + gap;
        var (view, scale) = Picture(x, small, (-Math.PI / 2, Math.PI / 2), low, high, 0.17);
        (double X, double Y) On(double px, double py)
        {
            var at = view.Place(new Vec3(px, py, max.Z));
            return (x + at.X * scale, _y + at.Y * scale);
        }
        if (_toolpath.IsWireEdm)
        {
            foreach (var (hole, number) in Holes())
            {
                var at = On(hole.X, hole.Y);
                Ring(at.X, at.Y, 2.2, Accent);
                _page.Text(at.X + 3.5, at.Y - 2.5, 7, $"{number}", true, Accent);
            }
        }
        if (_source.Part is not null)
        {
            Across(On(min.X, min.Y), On(max.X, min.Y), L(size.X), false);
            Across(On(max.X, min.Y), On(max.X, max.Y), L(size.Y), true);
        }
        if (zero)
            Zero(On(0, 0));
        _y += height + 2;

        (PictureView View, double Scale) Picture(double left, double width, (double Yaw, double Pitch) from, Vec3 a, Vec3 b, double margin)
        {
            const double pixels = 4; // for each point: 288 to the inch
            var view = new PictureView(from.Yaw, from.Pitch, a, b, (int)(width * pixels), (int)(height * pixels), margin);
            if (_source.Part is { } map)
            {
                var operations = _toolpath.Operations;
                _page.Picture(StockPicture.Draw(map, view, o => o == 0 || o > operations.Count ? StockColour : ColourOf(operations[o - 1].Tool), cancel), left, _y, width, height);
            }
            else
            {
                DrawPath(view, left, 1 / pixels);
            }
            _page.Frame(left, _y, width, height, 0.6, Rule);
            return (view, 1 / pixels);
        }

    }

    private void DrawPath(PictureView view, double left, double scale)
    {
        if (_toolpath.ProgrammedMoves.Count > MostLines)
            return;
        foreach (var move in _toolpath.ProgrammedMoves)
        {
            if (move.IsRapid || move.NotCutting)
                continue;
            var points = ArcMath.Tessellate(move, 0.05 / view.Scale * 4)
                .Select(p => view.Place(p)).Select(p => (left + p.X * scale, _y + p.Y * scale)).ToList();
            _page.Path(points, 0.7, Accent);
        }
    }

    /// <summary>A dimension along the bottom or the right side of the stock.</summary>
    private void Across((double X, double Y) a, (double X, double Y) b, string text, bool upright)
    {
        const double off = 9;
        if (upright)
        {
            double x = a.X + off;
            _page.Line(a.X + 2, a.Y, x + 2, a.Y, 0.4, Quiet);
            _page.Line(b.X + 2, b.Y, x + 2, b.Y, 0.4, Quiet);
            _page.Line(x, a.Y, x, b.Y, 0.4, Quiet);
            Arrow(x, a.Y, 0, 1);
            Arrow(x, b.Y, 0, -1);
            _page.Text(x + 3, (a.Y + b.Y) / 2 + 2.5, 7.5, text, false, Ink);
        }
        else
        {
            double y = a.Y + off;
            _page.Line(a.X, a.Y + 2, a.X, y + 2, 0.4, Quiet);
            _page.Line(b.X, b.Y + 2, b.X, y + 2, 0.4, Quiet);
            _page.Line(a.X, y, b.X, y, 0.4, Quiet);
            Arrow(a.X, y, -1, 0);
            Arrow(b.X, y, 1, 0);
            _page.Text((a.X + b.X) / 2, y + 8.5, 7.5, text, false, Ink, 0.5);
        }

        void Arrow(double x, double y, double dx, double dy) =>
            _page.Area([(x, y), (x - 4 * dx - 1.3 * dy, y - 4 * dy - 1.3 * dx), (x - 4 * dx + 1.3 * dy, y - 4 * dy + 1.3 * dx)], Quiet);
    }

    /// <summary>The program zero: a circle in quarters, with its two axes.</summary>
    private void Zero((double X, double Y) at, string right = "X", string up = "Y")
    {
        const double r = 3.6;
        _page.Area(Round(at.X, at.Y, r, 0, 360), PdfColour.White);
        _page.Area([at, .. Round(at.X, at.Y, r, 0, 90)], Bad);
        _page.Area([at, .. Round(at.X, at.Y, r, 180, 270)], Bad);
        Ring(at.X, at.Y, r, Bad);
        _page.Line(at.X + r, at.Y, at.X + 16, at.Y, 0.8, Bad);
        _page.Line(at.X, at.Y - r, at.X, at.Y - 16, 0.8, Bad);
        _page.Text(at.X + 17.5, at.Y + 2.4, 6.5, right, true, Bad);
        _page.Text(at.X, at.Y - 18, 6.5, up, true, Bad, 0.5);
    }

    private void Ring(double x, double y, double radius, PdfColour colour) => _page.Path(Round(x, y, radius, 0, 360), 0.8, colour, closed: true);

    private static List<(double X, double Y)> Round(double x, double y, double radius, double from, double to) =>
        [.. Enumerable.Range(0, 25).Select(i => (from + (to - from) * i / 24) * Math.PI / 180).Select(a => (x + radius * Math.Cos(a), y - radius * Math.Sin(a)))];

    // ---------------------------------------------------------------- contents

    private void Summary()
    {
        var facts = new List<(string Name, string Value, PdfColour Colour)>();
        void Fact(string name, string? value, PdfColour? colour = null)
        {
            if (!string.IsNullOrWhiteSpace(value))
                facts.Add((name, value, colour ?? Ink));
        }

        Fact(T("Estimated time"), _toolpath.IsWireEdm ? Time(_source.Timeline.TotalSeconds) : T($"{Time(_source.Timeline.TotalSeconds)} (no acceleration, no tool changes)"));
        if ((_source.Part?.Stock ?? _source.Turned?.Bar) is { } stock)
        {
            string size = stock.IsRound ? $"Ø{L(stock.Diameter)}{(stock.Bore > 0 ? $" / Ø{L(stock.Bore)}" : "")} × {L(stock.Length)} {UnitName}"
                : $"{L(stock.Size.X)} × {L(stock.Size.Y)} × {L(stock.Size.Z)} {UnitName}";
            Fact(T("Stock"), _source.StockEstimated ? T($"{size} (estimated)") : stock.Part?.Place is { } place ? T($"{size}, the part from {place.File}") : stock.Mesh is null ? size : T($"{size}, from a model"), _source.StockEstimated ? Warn : null);
            Fact(T("Program zero"), _toolpath.IsTurning ? T("on the axis") + ", Z " + FromFace(stock.Max.Z)
                : stock is { Shape: StockShape.Bar, CentreY: 0, CentreZ: 0 } ? $"X {FromSide(stock.Min.X, stock.Max.X)}, Y Z {T("on the axis")}" : $"X {FromSide(stock.Min.X, stock.Max.X)}, Y {FromFront(stock.Min.Y, stock.Max.Y)}, Z {FromTop(stock)}");
        }
        if (!_toolpath.Dialect.HeidenhainCycles) // a datum there, set at the machine
            Fact(T("Work offset"), string.Join(", ", _toolpath.ProgrammedMoves.Select(m => _toolpath.ModeOf(m)?.WorkName).OfType<string>().Distinct().Take(12)));
        Fact(T("Machine"), _toolpath.Machine?.Name);
        Fact(T("Control"), _source.Control);
        Fact(T("Units"), _toolpath.InchUnits ? "inch" : "mm");
        if (_toolpath.IsWireEdm)
        {
            Fact(T("Wire"), _source.WireDiameter is double wire ? $"Ø{L(wire)} {UnitName}" : null);
            if (_toolpath.Wire is { TableToProgram: double tp } setup)
                Fact(T("Heights"), $"TP {L(tp)}" + (setup.TableToNext is double tn ? $", TN {L(tn)}" : "") + (setup.Thickness is double part ? ", " + T($"part {L(part)} {UnitName}") : ""));
            var tapers = _toolpath.ProgrammedMoves.Where(m => !m.IsRapid && m.Taper != 0).Select(m => Math.Abs(m.Taper)).ToList();
            Fact(T("Taper"), tapers.Count == 0 ? null : Range(tapers, "0.###") + "°");
            if (WireLean.Find(_toolpath) is { } lean)
            {
                string travel = $"U {L(lean.U.Value)}, V {L(lean.V.Value)} {UnitName}";
                Fact(T("U / V travel"), lean.Estimated ? T($"{travel} (estimated)") : travel);
            }
            Fact(T("Cut length"), T($"{WireGeometry.CutLength(_toolpath) * Unit:0.#} {UnitName}, all passes"));
        }
        else if (_toolpath.IsTurning)
        {
            var cuts = _toolpath.Moves.Where(m => !m.IsRapid && !m.NotCutting).ToList();
            Fact(T("Farthest cut"), cuts.Count == 0 ? null : $"Z {L(cuts.Min(m => Math.Min(m.Start.Z, m.End.Z)))}");
            var limits = cuts.Where(m => m.Turning is { SurfaceSpeed: > 0 }).Select(m => m.Turning!.MaxSpeed).Distinct().ToList();
            Fact(T("Speed limit"), limits.Count == 0 ? null : limits.Contains(null) ? T("none for G96: set one with G50 S") : Range(limits.Select(v => v ?? 0), "0") + " " + T("rpm"), limits.Contains(null) ? Warn : null);
        }
        else if (_toolpath.ProgrammedMoves.Any(m => !m.IsRapid))
        {
            double deepest = _toolpath.Moves.Where(m => !m.IsRapid).Min(m => Math.Min(m.Start.Z, m.End.Z));
            double under = _source.Part is { } map ? map.Bottom - deepest : 0;
            Fact(T("Deepest cut"), $"Z {L(deepest)}" + (under > 1e-3 ? ", " + T($"{L(under)} {UnitName} below the stock") : ""), under > 1e-3 ? Warn : null);
            Fact(T("Highest Z"), L(_toolpath.Bounds.Max.Z));
        }
        Fact(T("Fixture"), _source.Fixture);

        // Two columns, filled downwards.
        _y += 12;
        const double name = 74, line = 12.5;
        double column = Inner / 2;
        int rows = (facts.Count + 1) / 2;
        for (int i = 0; i < facts.Count; i++)
        {
            double x = Margin + i / rows * column, y = _y + i % rows * line;
            _page.Text(x, y, 8, facts[i].Name, false, Quiet);
            _page.Text(x + name, y, 8.5, PdfText.Fit(facts[i].Value, column - name - 6, 8.5), false, facts[i].Colour);
        }
        _y += (rows - 1) * line;

        string FromFace(double face) => Math.Abs(face) < 1e-4 ? T("at the face of the stock")
            : face > 0 ? T($"{L(face)} behind the face of the stock") : T($"{L(-face)} in front of the stock");

        string FromSide(double min, double max) =>
            Math.Abs(min) < 1e-4 ? T("left side") : Math.Abs(max) < 1e-4 ? T("right side") : Math.Abs(min + max) < 1e-3 ? T("middle")
            : min > 0 ? T($"{L(min)} outside left") : max < 0 ? T($"{L(-max)} outside right") : T($"{L(-min)} from the left");

        string FromFront(double min, double max) =>
            Math.Abs(min) < 1e-4 ? T("front side") : Math.Abs(max) < 1e-4 ? T("back side") : Math.Abs(min + max) < 1e-3 ? T("middle")
            : min > 0 ? T($"{L(min)} outside front") : max < 0 ? T($"{L(-max)} outside back") : T($"{L(-min)} from the front");

        string FromTop(StockBox box) => Math.Abs(box.Max.Z) < 1e-4 ? T("top") : Math.Abs(box.Min.Z) < 1e-4 ? T("bottom")
            : box.Max.Z > 0 ? T($"{L(box.Max.Z)} under the top") : T($"{L(-box.Max.Z)} above the top");
    }

    private void Tools()
    {
        if (_tools.Count == 0)
            return;
        Section(T("Tools"));
        // Without any holder its column is left to the comments.
        bool holders = _tools.Exists(t => _toolpath.Tools.GetValueOrDefault(t)?.HeldBy is not null);
        Table([new("T", 38), new(T("Tool"), 96), new(T("Comment"), 60, 0, true), new(T("Flutes"), 38, 1), new(T("Stick-out"), 44, 1), new("", 6), new(holders ? T("Holder") : "", holders ? 92 : 0), new(T("Deepest Z"), 48, 1), new(T("Time"), 42, 1)],
            _tools.Select(number =>
            {
                var operations = _toolpath.Operations.Where(o => o.Tool == number).ToList();
                var first = operations.Select(o => o.FirstProgramMove).First();
                var tool = _toolpath.Tools.GetValueOrDefault(number) ?? _toolpath.ToolFor(_toolpath.ProgrammedMoves[first]);
                bool assumed = tool.Description == "assumed";
                string name = $"Ø{L(tool.Diameter)} {tool.ShapeName.Local}"
                    + (tool.Shape == ToolShape.Bull ? $" R{L(tool.CornerRadius)}" : tool.Shape == ToolShape.Drill ? FormattableString.Invariant($" {tool.EffectivePointAngle:0.#}°") : "");
                var cuts = operations.SelectMany(MovesOf).Where(m => !m.IsRapid).ToList();
                return ((PdfColour?)ColourOf(number), (IReadOnlyList<Cell>)
                [
                    new Cell(number == 0 ? T("none") : $"T{number}", Bold: true),
                    new Cell(name, assumed ? Warn : null),
                    new Cell(assumed ? T("size assumed") : tool.Description ?? "", assumed ? Warn : Quiet),
                    tool.FluteLength > 0 ? L(tool.FluteLength) : "-",
                    tool.StickOut > 0 ? L(tool.StickOut) : "-",
                    "",
                    HolderText(tool),
                    cuts.Count == 0 ? "-" : L(cuts.Min(m => Math.Min(m.Start.Z, m.End.Z))),
                    Time(operations.Sum(o => Seconds(o.FirstMove, o.LastMove))),
                ]);
            }));

        string HolderText(ToolDefinition tool) => tool.Holder is null ? (tool.HeldBy is not null ? T("as in its shape") : holders ? "-" : "")
            : tool.Holder.Standard is { } standard ? standard.Write(_toolpath.InchUnits)
            : string.Join(", ", tool.Holder.Steps.Select(s => $"Ø{L(s.Diameter)}{(s.IsCone ? "/" + L(s.UpperDiameter) : "")}×{L(s.Length)}"));
    }

    private void Operations()
    {
        if (_toolpath.Operations.Count == 0)
            return;
        Section(T("Operations"));
        double k = Unit;
        Table([new(T("No."), 34), new(T("Tool"), 80, 0, true), new(T("Lines"), 62), new("S", 66), new($"F {UnitName}/min", 84), new("Z", 88), new(T("Cut length"), 56, 1), new(T("Time"), 42, 1)],
            _toolpath.Operations.Select((operation, i) =>
            {
                var (first, last) = Operation.LinesOf(_toolpath.Operations, i, _toolpath.ProgrammedMoves);
                var cuts = MovesOf(operation).Where(m => !m.IsRapid).ToList();
                return ((PdfColour?)ColourOf(operation.Tool), (IReadOnlyList<Cell>)
                [
                    $"{operation.Number}",
                    operation.Tool == 0 ? T("none") : $"T{operation.Tool}",
                    Lines(first, last),
                    Range(cuts.Select(m => m.SpindleSpeed), "0"),
                    Range(cuts.Select(m => m.Feed * k), _toolpath.InchUnits ? "0.##" : "0.#"),
                    cuts.Count == 0 ? "-" : Between(cuts.Max(m => Math.Max(m.Start.Z, m.End.Z)), cuts.Min(m => Math.Min(m.Start.Z, m.End.Z))),
                    (operation.FeedLength * k).ToString("0", CultureInfo.InvariantCulture),
                    Time(Seconds(operation.FirstMove, operation.LastMove)),
                ]);
            }));

        string Between(double high, double low) => L(high) == L(low) ? L(low) : $"{L(high)} … {L(low)}";
    }

    /// <summary>Where the wire is threaded, each place once.</summary>
    private IReadOnlyList<(Vec3 At, int Number)> Holes() => _holes ??= [.. WireGeometry.Contours(_toolpath).Select(c => c.StartHole)
        .DistinctBy(p => (Math.Round(p.X, 3), Math.Round(p.Y, 3))).Select((p, i) => (p, i + 1))];

    private IReadOnlyList<(Vec3 At, int Number)>? _holes;

    private void StartHoles()
    {
        var holes = Holes();
        if (holes.Count == 0)
            return;
        Section(T("Start holes"));
        var contours = WireGeometry.Contours(_toolpath);
        Table([new(T("No."), 40), new("X", 80, 1), new("Y", 80, 1), new("", 20), new(T("Lines"), 60, 0, true)],
            holes.Select(h => ((PdfColour?)null, (IReadOnlyList<Cell>)
            [
                new Cell($"{h.Number}", Accent, true), L(h.At.X), L(h.At.Y), "",
                new Cell(T($"cut from line {string.Join(", ", contours.Where(c => Vec3.Distance(c.StartHole, h.At) < 2e-3).Take(10).Select(c => c.FirstLine + 1))}"), Quiet),
            ])));
    }

    private void Passes()
    {
        var shapes = WirePasses.Find(_toolpath);
        if (shapes.Count == 0)
            return;
        Section(T("Contours and passes"));
        Table([new(T("Contour"), 76), new(T("Pass"), 70, 0, true), new(T("Register"), 50), new(T("Offset"), 52, 1), new("", 10), new(T("Condition"), 54), new(T("Lines"), 70), new(T("Length"), 54, 1), new(T("Time"), 44, 1)],
            shapes.SelectMany(shape => shape.Passes.Select((pass, i) => ((PdfColour?)ColourOf(_toolpath.ProgrammedMoves[pass.FirstMove].Tool), (IReadOnlyList<Cell>)
            [
                new Cell(i == 0 ? shape.Closed || shape.Passes.Count > shape.Rounds ? $"{shape.Number}" : T($"{shape.Number} (open)") : "", Bold: true),
                pass.Kind switch
                {
                    WirePassKind.Rough => T("Roughing"),
                    WirePassKind.Finish => shape.Rounds > 2 ? T($"Finishing {pass.Number - 1}") : T("Finishing"),
                    _ => T("Tab"),
                },
                pass.Offset is null && pass.Register == 0 ? "-" : _toolpath.WireRegister(pass.Register),
                pass.Offset is double offset ? (offset * Unit).ToString("0.0###", CultureInfo.InvariantCulture) : "-",
                "",
                pass.Condition ?? "-",
                Lines(pass.FirstLine, pass.LastLine),
                (pass.Length * Unit).ToString("0.#", CultureInfo.InvariantCulture),
                Time(PassSeconds(pass)),
            ]))));

        double PassSeconds(WirePass pass)
        {
            int first = pass.Span.First, last = pass.Span.Last;
            int from = first <= 0 ? 0 : _toolpath.LastMoveFor(first - 1) + 1;
            return Seconds(from, _toolpath.LastMoveFor(last));
        }
    }

    private void Dimensions()
    {
        if (_source.Dimensions.Count == 0)
            return;
        Section(T("Dimensions to check"));
        Table([new(T("No."), 34), new(T("Dimension"), 60, 0, true), new(T("In the program"), 90, 1), new(T("On the drawing"), 110, 1), new(T("Deviation"), 80, 1), new(T("Measured"), 74, 1)],
            _source.Dimensions.Select((kept, i) =>
            {
                string Value(double v) => kept.Dimension.IsAngle ? v.ToString("0.###", CultureInfo.InvariantCulture) + "°" : L(v);
                double? off = kept.Outdated ? null : kept.Nominal?.Deviation(kept.Value);
                var colour = off is null ? null : kept.Nominal!.Accepts(kept.Value) switch { true => Good, false => Bad, _ => (PdfColour?)null };
                string deviation = off is not double d ? "" : Value(Math.Abs(d)) is var text && text is "0" or "0°" ? "0" : (d > 0 ? "+" : "−") + text;
                return ((PdfColour?)null, (IReadOnlyList<Cell>)
                [
                    $"{i + 1}", kept.Title.Local, new Cell(kept.Outdated ? T("before a change") : Value(kept.Value), kept.Outdated ? Warn : null),
                    kept.Nominal?.Text ?? "", new Cell(deviation, colour, colour is not null), "",
                ]);
            }));
    }

    private void Checks()
    {
        if (_source.Checks.Count == 0)
            return;
        Section(T("What was checked"));
        Table([new(T("Check"), 170), new(T("Result"), 90), new(T("Note"), 60, 0, true)], _source.Checks.Select(c =>
            ((PdfColour?)null, (IReadOnlyList<Cell>)
            [
                c.Name.Local,
                c.State switch
                {
                    CheckState.InOrder => new Cell(T("In order"), Good, true),
                    CheckState.Limited => new Cell(T("Nothing found"), Quiet, true),
                    CheckState.Warning => new Cell(T("Warning"), Warn, true),
                    CheckState.Error => new Cell(T("Error"), Bad, true),
                    _ => new Cell(T("Not checked"), Warn, true),
                },
                c.Note?.Local ?? "",
            ])));
    }

    private void Problems()
    {
        // The same message on many lines is written once.
        var problems = _source.Messages.Where(m => m.Severity != DiagnosticSeverity.Info)
            .GroupBy(m => (m.Severity, m.Text)).OrderByDescending(g => g.Key.Severity).ThenBy(g => g.Min(m => m.Line)).ToList();
        if (problems.Count == 0)
            return;
        Section(T("Open problems"));
        Table([new(T("Line"), 90), new("", 50), new(T("Message"), 60, 0, true)], problems.Take(MostProblems).Select(g =>
        {
            bool error = g.Key.Severity == DiagnosticSeverity.Error;
            var lines = g.Select(m => m.Line + 1).Distinct().Order().ToList();
            return ((PdfColour?)null, (IReadOnlyList<Cell>)
            [
                string.Join(", ", lines.Take(4)) + (lines.Count > 4 ? $" + {lines.Count - 4}" : ""),
                new Cell(error ? T("Error") : T("Warning"), error ? Bad : Warn, true), g.Key.Text.Local,
            ]);
        }));
        if (problems.Count > MostProblems)
        {
            Room(RowHeight);
            _page.Text(Margin, _y + 9, Small, T($"and {problems.Count - MostProblems} more in CutSight"), false, Quiet);
            _y += RowHeight;
        }
    }

    /// <summary>Lines to write on by hand, where the page has room for them.</summary>
    private void Notes()
    {
        const double line = 18;
        if (_y + 24 + 2 * line > Bottom)
            return;
        Section(T("Notes"), 2 * line);
        for (int i = 0; i < 5 && _y + line <= Bottom; i++)
        {
            _y += line;
            _page.Line(Margin, _y, PdfDocument.Width - Margin, _y, 0.4, Rule);
        }
    }
}
