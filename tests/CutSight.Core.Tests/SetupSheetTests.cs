using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using CutSight.Core.Analysis;
using CutSight.Core.Export;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Measure;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>The setup sheet, the PDF it is written in and its pictures.</summary>
public class SetupSheetTests
{
    private const string Milling = """
        O1 (PLATE 12)
        (CUTSIGHT STOCK X0 Y0 Z-20 X60 Y40 Z0)
        (CUTSIGHT T1 D10 FL30 SO45 HOLDER D32 L50 D50 L30)
        G21 G90
        T1 M6
        G0 X-10 Y20 Z5 S3000 M3
        G1 Z-5 F200
        X70 F600
        G0 Z50
        T2 M6 (D6 DRILL)
        G0 X30 Y20 S1500
        Z2
        G1 Z-25 F150
        G0 Z50
        M30
        """;

    private static byte[] Saved(PdfDocument document)
    {
        var stream = new MemoryStream();
        document.Save(stream);
        return stream.ToArray();
    }

    /// <summary>The texts of a PDF, read back from its packed pages.</summary>
    private static List<string> Texts(byte[] pdf)
    {
        var texts = new List<string>();
        string all = Encoding.Latin1.GetString(pdf);
        foreach (Match m in Regex.Matches(all, @"\n<< /Filter /FlateDecode /Length (\d+) >>\nstream\n"))
        {
            using var zip = new ZLibStream(new MemoryStream(pdf, m.Index + m.Length, int.Parse(m.Groups[1].Value)), CompressionMode.Decompress);
            string page = new StreamReader(zip, Encoding.Latin1).ReadToEnd();
            texts.AddRange(Regex.Matches(page, @"Td \(((?:[^\\()]|\\.)*)\) Tj").Select(t => Regex.Replace(t.Groups[1].Value, @"\\(.)", "$1")));
        }
        return texts;
    }

    private static List<string> Sheet(string text, Func<SetupSheetSource, SetupSheetSource>? with = null, bool cut = true)
    {
        var tp = Interpreter.Run(text);
        var source = new SetupSheetSource("part.nc", tp, new ToolpathTimeline(tp))
        {
            Title = SetupSheet.TitleOf(text),
            Part = cut ? MaterialSimulation.Run(tp, StockBox.Automatic(tp)!, 120).Result : null,
            Messages = tp.Diagnostics,
        };
        return Texts(Saved(SetupSheet.Create(with?.Invoke(source) ?? source)));
    }

    [Fact]
    public void Has_the_stock_the_tools_and_the_operations_of_a_milling_program()
    {
        var texts = Sheet(Milling);
        string[] expected = ["part.nc", "PLATE 12", "60 × 40 × 20 mm", "X left side, Y front side, Z top", "Z -25, 5 mm below the stock", "G54",
            "T1", "Ø10 flat", "30", "45", "Ø32×50, Ø50×30", "T2", "Ø6 drill 118°", "3000", "200 \u0096 600", "5 \u0096 9", "10 \u0096 14"];
        Assert.All(expected, text => Assert.Contains(text, texts));
        Assert.DoesNotContain("Start holes", texts);
        Assert.DoesNotContain("Dimensions to check", texts);
    }

    [Fact]
    public void Has_the_bar_the_inserts_and_the_diameters_of_a_lathe_program()
    {
        const string turning = """
            (CUTSIGHT STOCK D50 Z-80 Z1)
            (CUTSIGHT CHUCK D160 Z-60)
            (CUTSIGHT T1 CNMG120408 SH25 SO40)
            (CUTSIGHT T2 D12 DRILL)
            T0101
            G50 S2500
            G96 S180 M4
            G0 X52. Z0
            G1 X-1.6 F0.2
            G0 X44. Z2.
            G1 Z-30. F0.25
            X52.
            G0 X100. Z100.
            T0202
            G97 S900 M3
            G0 X0 Z3.
            G1 Z-25. F0.12
            G0 Z50.
            M30
            """;
        var path = Interpreter.Run(turning, new InterpreterOptions { Dialect = Dialect.FanucLathe });
        var bar = StockBox.Cylinder(0, 0, 50, -80, 1);
        var texts = Texts(Saved(SetupSheet.Create(new SetupSheetSource("shaft.nc", path, new ToolpathTimeline(path))
        {
            Turned = TurnedSimulation.Run(path, bar).Result,
            Clamping = new SimpleFixture(null, []) { Chuck = new Chuck(160, -60) },
            Messages = path.Diagnostics,
        })));
        string[] expected = ["Ø50 × 81 mm", "2500 rpm", "T01", "R0.8", "25", "40", "T02", "G96 180 m/min", "Diameters of the part", "Ø44", "outside", "Ø12", "inside"];
        Assert.All(expected, text => Assert.Contains(text, texts));
        Assert.DoesNotContain("Size", texts);
    }

    [Fact]
    public void Has_the_start_holes_and_the_passes_of_a_wire_program()
    {
        var texts = Sheet("(DIE)\nH001 = 0.2\nH002 = 0.15\nTP 0 TN 20\nG90 G54\nG92 X5 Y0\nC001 G41 H001 G01 X10 Y0\nY10\nX-10\nY-10\nX10\nY0\nG40 X5\n"
            + "C002 G41 H002 G01 X10\nY10\nX-10\nY-10\nX10\nY0\nG40 X5\nM02", s => s with { WireDiameter = 0.25 });
        string[] expected = ["Start holes", "Contours and passes", "Roughing", "Finishing", "H001", "H002", "0.2", "0.15", "C001", "C002", "Ø0.25 mm", "TP 0, TN 20, part 20 mm"];
        Assert.All(expected, text => Assert.Contains(text, texts));
        Assert.DoesNotContain("Tools", texts);
    }

    [Fact]
    public void Lists_problems_once_and_the_dimensions_kept()
    {
        var problems = Enumerable.Range(0, 9).Select(i => new Diagnostic(i, DiagnosticSeverity.Error, "The holder hits the clamp"))
            .Append(new Diagnostic(3, DiagnosticSeverity.Info, "Only to know")).ToList();
        var dimension = new Measure.Dimension(DimensionKind.Linear, new Vec3(0, 0, 0), new Vec3(30.05, 0, 0), default, 30.05);
        var texts = Sheet(Milling, s => s with
        {
            Messages = problems,
            Dimensions = [new KeptDimension("Distance", dimension, s.Toolpath) { Nominal = Nominal.Parse("30 ±0.02") }],
        });
        Assert.Single(texts, "The holder hits the clamp");
        Assert.Contains("1, 2, 3, 4 + 5", texts);
        Assert.DoesNotContain("Only to know", texts);
        Assert.Contains("30.05", texts);
        Assert.Contains("+0.05", texts);
    }

    [Fact]
    public void Says_what_was_checked_and_what_was_not()
    {
        var texts = Sheet(Milling, s => s with
        {
            Checks = [new("Tool sizes", CheckState.InOrder), new("Travel of the machine", CheckState.NotChecked, "no machine chosen (Machines)")],
        });
        Assert.All(["What was checked", "Tool sizes", "In order", "Travel of the machine", "Not checked", "no machine chosen (Machines)"], text => Assert.Contains(text, texts));
        Assert.DoesNotContain("What was checked", Sheet(Milling));
    }

    [Fact]
    public void Goes_on_over_more_pages_with_the_headings_again()
    {
        var program = new StringBuilder("G21 G90\n");
        for (int t = 1; t <= 70; t++)
            program.Append($"T{t} M6 (D{4 + t % 9} FLAT)\nG0 X{t} Y0 Z5 S1000 M3\nG1 Z-1 F100\nY20\nG0 Z50\n");
        var tp = Interpreter.Run(program.ToString());
        var sheet = SetupSheet.Create(new SetupSheetSource("long.nc", tp, new ToolpathTimeline(tp)));
        var texts = Texts(Saved(sheet));
        Assert.True(sheet.Pages.Count >= 3);
        Assert.Contains($"{sheet.Pages.Count} / {sheet.Pages.Count}", texts);
        Assert.True(texts.Count(t => t == "Stick-out") >= 2);
        Assert.Equal(2, texts.Count(t => t == "T70"));
    }

    [Theory]
    [InlineData("%\nO100 (PUNCH 40)\nG21", "PUNCH 40")]
    [InlineData("(CUTSIGHT T1 D10)\n(T1 D10 FLAT)\n(PLATE)\nG21", "PLATE")]
    [InlineData("0 BEGIN PGM FLANGE MM\n1 BLK FORM", "FLANGE")]
    [InlineData("%123 G71 *\n; COVER\nN10 G30", "COVER")]
    [InlineData("%\nG21 G90 (METRIC)\n(LATER)", null)]
    [InlineData("", null)]
    public void The_title_is_the_first_comment_that_is_one(string text, string? title) => Assert.Equal(title, SetupSheet.TitleOf(text));

    [Fact]
    public void Works_without_a_part_and_in_inches()
    {
        var texts = Sheet("(INCH)\nG20 G90\nT1 M6 (D.5 FLAT)\nG0 X0 Y0 Z1 S1000 M3\nG1 Z-.25 F10\nX2\nG0 Z1\nM30", cut: false);
        Assert.Contains("Ø0.5 flat", texts);
        Assert.Contains("F in/min", texts);
        Assert.Contains("Z -0.25", texts);
    }

    [Fact]
    public void The_file_has_every_object_where_its_table_says()
    {
        var document = new PdfDocument { Title = "a (b) \\ ș" };
        var picture = new PdfImage(2, 1, [255, 0, 0, 0, 0, 255]);
        document.AddPage().Picture(picture, 10, 10, 20, 10);
        document.AddPage().Text(10, 20, 12, "(x)");
        byte[] pdf = Saved(document);
        string all = Encoding.Latin1.GetString(pdf);
        Assert.StartsWith("%PDF-1.4", all);
        Assert.Contains(@"/Title (a \(b\) \\ s)", all);
        int table = int.Parse(Regex.Match(all, @"startxref\n(\d+)\n%%EOF").Groups[1].Value);
        Assert.StartsWith("xref\n", all[table..]);
        var offsets = Regex.Matches(all[table..], @"(\d{10}) 00000 n ").Select(m => int.Parse(m.Groups[1].Value)).ToList();
        Assert.All(offsets.Select((offset, i) => (offset, i)), o => Assert.StartsWith($"{o.i + 1} 0 obj\n", all[o.offset..]));
        Assert.Contains($"/Size {offsets.Count + 1} ", all);
    }

    [Fact]
    public void Text_is_measured_cut_and_wrapped()
    {
        Assert.Equal(5.56, PdfText.Width("5", 10), 6);
        Assert.Equal(PdfText.Width("sta", 10), PdfText.Width("șță", 10), 6); // letters the fonts lack
        Assert.Equal("abc", PdfText.Fit("abc", 100, 10));
        Assert.EndsWith("…", PdfText.Fit("a long line of text", 40, 10));
        var lines = PdfText.Wrap("one two three averyveryverylongword", 40, 10);
        Assert.All(lines, l => Assert.True(PdfText.Width(l, 10) <= 40));
        Assert.Equal("onetwothreeaveryveryverylongword", string.Concat(lines).Replace(" ", ""));
    }

    [Fact]
    public void The_picture_shows_what_each_operation_cut()
    {
        var tp = Interpreter.Run(Milling);
        var part = MaterialSimulation.Run(tp, StockBox.Automatic(tp)!, 240).Result;
        var view = new PictureView(-Math.PI / 2, Math.PI / 2, part.Stock.Min, part.Stock.Max, 300, 200);
        var image = StockPicture.Draw(part, view, o => o switch { 1 => new(1, 0, 0), 2 => new(0, 0, 1), _ => new(0, 1, 0) });
        (int R, int G, int B) At(double x, double y)
        {
            var p = view.Place(new Vec3(x, y, 0));
            int at = ((int)p.Y * image.Width + (int)p.X) * 3;
            return (image.Rgb[at], image.Rgb[at + 1], image.Rgb[at + 2]);
        }
        Assert.True(At(10, 20) is { R: > 100, G: 0, B: 0 });  // the slot
        Assert.True(At(10, 35) is { R: 0, G: > 100, B: 0 });  // as it was
        Assert.Equal((255, 255, 255), At(30, 20));            // through the hole
        Assert.Equal((255, 255, 255), At(-2, 20));            // beside the stock
        Assert.True(view.Place(new Vec3(10, 30, 0)).Y < view.Place(new Vec3(10, 10, 0)).Y); // Y goes up
    }
}
