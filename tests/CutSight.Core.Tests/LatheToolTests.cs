using CutSight.Core.GCode;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;
using Xunit;

namespace CutSight.Core.Tests;

/// <summary>
/// Inserts (ISO 1832), holders (ISO 5608) and boring bars (ISO 6261) by their codes, what they can reach, and the tools that are kept by name.
/// The codes are examples of the standards.
/// </summary>
public class LatheToolTests
{
    private static TurningTool Tool(string text) => TurningTool.FromComment(text) ?? throw new Xunit.Sdk.XunitException($"{text} is not read");

    [Theory]
    [InlineData("CNMG120408", 80, 0, 12.7, 12.90, 4.76, 0.8)]
    [InlineData("DNMG150604", 55, 0, 12.7, 15.50, 6.35, 0.4)]
    [InlineData("VBMT160402", 35, 5, 9.525, 16.61, 4.76, 0.2)]
    [InlineData("TPMT110304", 60, 11, 6.35, 11.00, 3.18, 0.4)]
    [InlineData("SCMT09T308", 90, 7, 9.525, 9.525, 3.97, 0.8)]
    [InlineData("WNMG080412", 80, 0, 12.7, 8.69, 4.76, 1.2)]
    [InlineData("RCMT1204M0", 360, 7, 12, 12, 4.76, 6)]
    public void An_insert_has_its_sizes_in_its_code(string code, double angle, double clearance, double circle, double edge, double thickness, double nose)
    {
        var insert = InsertCode.Parse(code)!;
        Assert.Equal(code, insert.ToString());
        Assert.Equal((angle, clearance, thickness, nose), (insert.Angle, insert.ClearanceAngle, insert.ThicknessMm, insert.NoseRadius));
        Assert.Equal(circle, insert.Circle, 3);
        Assert.Equal(edge, insert.Edge, 2);
    }

    [Fact]
    public void An_inch_code_is_the_same_insert()
    {
        var (inch, metric) = (InsertCode.Parse("CNMG-432")!, InsertCode.Parse("CNMG120408")!);
        Assert.Equal((metric.Size, metric.Thickness, metric.Radius, metric.Edge), (inch.Size, inch.Thickness, inch.Radius, inch.Edge));
        Assert.Equal(0.794, inch.NoseRadius, 3);
        Assert.Equal("CNMG-432", inch.ToString());
        Assert.Equal("CNMG120412", inch.WithRadius(1.2).ToString());
    }

    [Theory]
    [InlineData("PCLNR2525M12", 'C', 'L', 'R', 25.0, false, "12")]
    [InlineData("SVVBN 2020 K16", 'V', 'V', 'N', 20.0, false, "16")]
    [InlineData("DDJNL3232P15", 'D', 'J', 'L', 32.0, false, "15")]
    [InlineData("A25R-SCLCR09", 'C', 'L', 'R', 25.0, true, "09")]
    [InlineData("S12M-STFPL11", 'T', 'F', 'L', 12.0, true, "11")]
    [InlineData("MCLNR-164D", 'C', 'L', 'R', 25.4, false, null)]
    [InlineData("A16S-SCLCR3", 'C', 'L', 'R', 25.4, true, null)]
    [InlineData("PCLNR", 'C', 'L', 'R', null, false, null)]
    public void A_holder_says_its_insert_style_hand_and_size(string code, char shape, char style, char hand, double? shank, bool bar, string? insert)
    {
        var holder = InsertHolder.Parse("T1 " + code + " ROUGH")!;
        Assert.Equal((shape, style, hand, bar, insert), (holder.Shape, holder.Style.Letter, holder.Hand, holder.IsBar, holder.InsertSize));
        Assert.Equal(shank, holder.Shank);
        Assert.Equal(code.Replace(" ", ""), holder.ToString());
    }

    [Theory]
    [InlineData("STEEL PART 2525")]
    [InlineData("WATER ON")]
    [InlineData("CENTER DRILL D4")]
    [InlineData("MATERIAL 1.4301 D50 L120")]
    [InlineData("T0101 ROUGH TURN")]
    [InlineData("PROGRAM 120408 REV 3")]
    public void Words_are_no_codes(string comment)
    {
        Assert.Null(InsertHolder.Parse(comment));
        Assert.Null(InsertCode.Parse(comment));
    }

    // The way down behind the nose is what is left of 180° after the angle of the holder and that of the insert.
    [Theory]
    [InlineData("CNMG120408 PCLNR2525M12", 95, 5)]
    [InlineData("DNMG150608 DDJNR2525M15", 93, 32)]
    [InlineData("DCMT11T304 SDHCR2020K11", 107.5, 17.5)]
    [InlineData("VBMT160404 SVVBN2525M16", 72.5, 72.5)]
    [InlineData("VBMT160404 SVJBR2525M16", 93, 52)]
    [InlineData("TNMG160408 MTJNR2525M16", 93, 27)]
    [InlineData("SNMG120408 PSSNR2525M12", 45, 45)]
    [InlineData("CCMT09T304 A16R-SCLCR09", 95, 5)]
    [InlineData("DCMT11T304 A20S-SDUCR11", 93, 32)]
    [InlineData("DNMG150608 KR107.5", 107.5, 17.5)]
    [InlineData("DNMG150608 93DEG", 93, 32)]
    [InlineData("CNMG120408 PCKNR2525M12", 115, -15)] // the edge at the end of the shank is 75° from the face
    public void The_holder_says_what_the_insert_reaches(string text, double approach, double down)
    {
        var tool = Tool(text);
        Assert.Equal(approach, TurningOutline.ApproachAngle(tool)!.Value, 6);
        Assert.Equal(down, TurningOutline.BackClearance(tool)!.Value, 6);
    }

    [Theory]
    [InlineData("CNMG120408 PCLNR2525M12 WF32 LH28", 31.0, 40.0, 7.0, 40.0)]
    [InlineData("CNMG120408 PCLNR2525M12", 31.0, 40.0, 6.75, 40.0)]
    public void The_shank_lies_beside_the_tip(string text, double inside, double up, double from, double farUp)
    {
        var shank = TurningOutline.Shank(Tool(text));
        Assert.Equal(from, shank.Min(p => p.Z), 6);
        Assert.Equal(from + 25, shank.Max(p => p.Z), 6);
        Assert.InRange(inside, from, from + 25);
        Assert.InRange(up, shank.Min(p => p.R), farUp + 1);
    }

    [Theory]
    [InlineData("CNMG120408 PCLNR2525M12")]
    [InlineData("WNMG080408 MWLNR2020K08")]
    [InlineData("TNMG160408 MTJNL2525M16 TIP4")]
    [InlineData("SNMG120408 PSSNR2525M12")]
    [InlineData("PNMG110408")]
    [InlineData("RCMT10T3M0 SRDCN2525M10")]
    [InlineData("VBMT160404 SVVBN2525M16")]
    [InlineData("CCMT09T304 A16R-SCLCR09 SO50")]
    [InlineData("INSERT 35DEG R0.4 TIP8 SH20")]
    [InlineData("CNMG120408 PCKNR2525M12")]
    [InlineData("GROOVE W3 R0.2 SH20")]
    [InlineData("THREAD 60DEG SH20")]
    public void Outlines_are_convex_and_touch_the_programmed_point(string text)
    {
        var tool = Tool(text);
        foreach (var outline in new[] { TurningOutline.Insert(tool), TurningOutline.Head(tool), TurningOutline.Shank(tool) }.Where(o => o.Count > 0))
        {
            var turns = Enumerable.Range(0, outline.Count).Select(i =>
            {
                var (a, b, c) = (outline[i], outline[(i + 1) % outline.Count], outline[(i + 2) % outline.Count]);
                return (b.Z - a.Z) * (c.R - b.R) - (b.R - a.R) * (c.Z - b.Z);
            }).ToList();
            Assert.True(turns.All(t => t > -1e-6) || turns.All(t => t < 1e-6), text);
        }
        // Along both axes the insert begins where the program has its point, unless an edge goes on past it.
        var insert = TurningOutline.Insert(tool);
        if (TurningOutline.BackClearance(tool) is null or >= 0)
            Assert.Equal(0, tool.Inside ? insert.Max(p => p.R) : insert.Min(p => p.R), 2);
        if (tool.Kind == TurningToolKind.Insert && tool.Tip is null or 2 && TurningOutline.ApproachAngle(tool) is null or >= 90)
            Assert.Equal(0, insert.Min(p => p.Z), 2);
    }

    [Fact]
    public void What_an_insert_reaches_is_said_in_words()
    {
        Assert.Equal("It cuts a square shoulder. Behind it the contour can go down by 32° at most.", TurningOutline.Abilities(Tool("DNMG150608 DDJNR2525M15"))!.ToString());
        Assert.StartsWith("No square shoulder: its edge leaves a slope of 45°.", TurningOutline.Abilities(Tool("SNMG120408 PSSNR2525M12"))!.ToString(), StringComparison.Ordinal);
        Assert.StartsWith("Only for facing", TurningOutline.Abilities(Tool("CNMG120408 PCKNR2525M12"))!.ToString(), StringComparison.Ordinal);
        Assert.Null(TurningOutline.Abilities(Tool("GROOVE W3")));
    }

    [Fact]
    public void An_insert_that_does_not_go_into_its_holder_is_told()
    {
        Assert.False(Tool("DNMG150608 DDJNR2525M15").HolderDoesNotFit);
        Assert.True(Tool("CNMG120408 DDJNR2525M15").HolderDoesNotFit);
        Assert.True(Tool("CNMG160608 PCLNR2525M12").HolderDoesNotFit);
        var path = Interpreter.Run("(CUTSIGHT T1 CNMG120408 DDJNR2525M15)\nT0101\nG97 S500 M3\nG0 X30. Z2.\nG1 Z-10. F0.2\nG0 X40.\n", new InterpreterOptions { Dialect = Dialect.FanucLathe });
        Assert.Contains(TurningCheck.Holders(path), d => d.Message.Contains("does not go into the holder DDJNR2525M15", StringComparison.Ordinal));
    }

    [Fact]
    public void A_holder_alone_says_all_but_the_nose()
    {
        var tool = Tool("PCLNR2525M12 R0.8");
        Assert.Equal((80.0, 0.8, 25.0), (tool.Angle, tool.NoseRadius, tool.Shank));
        Assert.Equal(12.9, tool.Edge!.Value, 1);
        Assert.True(Tool("A25R-SCLCR09").Inside);
    }

    [Theory]
    [InlineData("T1 CNMG120408 PCLNR2525M12")]
    [InlineData("T1 CCMT09T304 A16R-SCLCR09 SO50")]
    [InlineData("T1 VBMT160404 KR107.5 SH20 WF25 LH30")]
    [InlineData("T1 DNMG150608 DDJNL2525M15 TIP4")]
    [InlineData("T1 INSERT KR93 35DEG R0.4 SH20")]
    [InlineData("T1 GROOVE FACE ID W3 R0.2 SH16 SO40")]
    public void What_is_written_is_read_again(string text)
    {
        var tool = ToolDefinition.FromTurningComment(1, text[3..])!;
        Assert.Equal(text, Editing.SettingsComments.For(tool, inch: false).Text);
        string inches = Editing.SettingsComments.For(tool, inch: true).Text;
        var again = ToolDefinition.FromTurningComment(1, inches[3..], 25.4)!.Turning!;
        Assert.Equal(tool.Turning!.Shank!.Value, again.Shank!.Value, 2);
        Assert.Equal(tool.Turning.Holder, again.Holder);
    }

    [Fact]
    public void Another_shape_takes_a_holder_that_it_can_cut_in()
    {
        var tool = TurningToolEdit.New(TurningToolKind.Insert, inside: false);
        Assert.Equal("CNMG120408 PCLNR2525", SavedTool.Write(new ToolDefinition(0, ToolShape.Turning, 1.6) { Turning = tool }, false));
        tool = tool.WithInsert(InsertCode.Usual('S'));
        Assert.Equal('S', tool.Holder!.Style.Letter); // 95° leaves a square no way behind its nose
        Assert.False(tool.HolderDoesNotFit);
        tool = tool.WithInsert(InsertCode.Usual('D', clearance: true)).WithNose(0.4);
        Assert.Equal(("DCMT11T304", "SDSCR2525"), (tool.Code, tool.Holder!.ToString()));
        tool = tool.WithHolder(InsertHolder.Styles.First(s => s.Letter == 'J'), 'L', 20);
        Assert.Equal(("SDJCL2020", 20.0), (tool.Holder!.ToString(), tool.Shank));
        Assert.Equal(0.15, tool.WithNose(0.15).NoseRadius);
        Assert.Contains("R0.15", SavedTool.Write(new ToolDefinition(0, ToolShape.Turning, 0.3) { Turning = tool.WithNose(0.15) }, false));
    }

    [Fact]
    public void Every_shape_in_every_place_is_read_as_it_was_written()
    {
        foreach (bool inside in new[] { false, true })
        {
            foreach (char shape in InsertCode.CommonShapes)
            {
                foreach (string size in InsertCode.Sizes(shape))
                {
                    var insert = InsertCode.Usual(shape, clearance: inside).WithSize(size);
                    var start = TurningToolEdit.New(TurningToolKind.Insert, inside).WithInsert(insert);
                    Assert.Equal(size, InsertCode.Parse(insert.ToString())!.Size);
                    Assert.NotEmpty(TurningToolEdit.StylesFor(start));
                    foreach (var style in TurningToolEdit.StylesFor(start))
                    {
                        var tool = start.WithHolder(style, 'R', start.Shank);
                        string text = SavedTool.Write(new ToolDefinition(0, ToolShape.Turning, 2 * tool.NoseRadius!.Value) { Turning = tool }, false);
                        var read = SavedTool.Read(ToolUse.Turning, text, false)?.Turning;
                        Assert.True(read is not null && read.Insert == tool.Insert && read.Inside == inside && read.Holder!.Style == style && read.Shank == tool.Shank, text);
                        Assert.Equal(TurningOutline.Insert(tool), TurningOutline.Insert(read!));
                        var drawing = ToolDrawing.Of(new ToolDefinition(0, ToolShape.Turning, 1) { Turning = tool });
                        Assert.True(drawing.To.X - drawing.From.X is > 1 and < 300 && drawing.To.Y - drawing.From.Y is > 1 and < 300, text);
                    }
                }
            }
        }
    }

    [Fact]
    public void Common_tools_are_read_and_written()
    {
        foreach (var tool in SavedTool.Common)
        {
            var read = tool.Read();
            Assert.True(read is not null, tool.Text);
            Assert.False(read.Turning is { HolderDoesNotFit: true } or { ShapeUnknown: true }, tool.Text);
            Assert.True(read.Turning?.Holder is not { } holder || InsertHolder.Fits(holder.Style, read.Turning.Angle!.Value, holder.IsBar), tool.Text);
            var again = SavedTool.Read(tool.Use, SavedTool.Write(read, false), false);
            Assert.Equal(read with { Description = null }, again! with { Description = null });
            Assert.NotEmpty(ToolDrawing.Of(read).Shapes);
        }
    }

    [Theory]
    [InlineData(ToolUse.Turning, "CNMG120408", true, false, false)]
    [InlineData(ToolUse.Milling, "D10 R1", true, true, false)] // a driven tool
    [InlineData(ToolUse.Turning, "D8 RADIAL", true, true, false)]
    [InlineData(ToolUse.Milling, "D8.5 DRILL", true, true, false)]
    [InlineData(ToolUse.Turning, "D8.5 DRILL", true, true, false)]
    [InlineData(ToolUse.Wire, "D0.25 G0.02", false, false, true)]
    public void A_tool_goes_only_into_programs_of_its_kind(ToolUse use, string text, bool turning, bool milling, bool wire)
    {
        var tool = new SavedTool("x", use, text);
        Assert.Equal((turning, milling, wire), (tool.Fits(ToolUse.Turning), tool.Fits(ToolUse.Milling), tool.Fits(ToolUse.Wire)));
    }

    [Fact]
    public void Text_of_another_kind_is_not_read()
    {
        Assert.Null(SavedTool.Read(ToolUse.Wire, "D10 BALL", false));
        Assert.Null(SavedTool.Read(ToolUse.Wire, "CNMG120408", false));
        Assert.Equal(ToolShape.Ball, SavedTool.Read(ToolUse.Turning, "D10 BALL RADIAL", false)?.Shape);
        Assert.Null(SavedTool.Read(ToolUse.Milling, "CNMG120408 PCLNR2525M12", false));
        Assert.Null(SavedTool.Read(ToolUse.Milling, "D10 (BALL)", false));
        Assert.Equal((0.254, 0.0254), SavedTool.Read(ToolUse.Wire, "D0.01 G.001", true) is { } wire ? (wire.Diameter, wire.WireGap) : default);
    }

    [Fact]
    public void A_drawing_is_to_scale()
    {
        var mill = ToolDrawing.Of(ToolDefinition.FromComment(1, "D10 FL22 SO40 HOLDER D32 L50")!);
        var cutter = mill.Shapes[^1];
        Assert.Equal((ToolPart.Cutter, 5.0, -5.0, 0.0, 22.0), (cutter.Part, cutter.Outline.Max(p => p.X), cutter.Outline.Min(p => p.X), cutter.Outline.Min(p => p.Y), cutter.Outline.Max(p => p.Y)));
        Assert.Equal((40.0, 90.0), (mill.Shapes[0].Outline.Where(p => p.X > 6).Min(p => p.Y), mill.Shapes[0].Outline.Max(p => p.Y)));
        var wire = ToolDrawing.Of(SavedTool.Read(ToolUse.Wire, "D0.25 G0.02", false)!);
        Assert.Equal(0.145, wire.To.X, 6);
    }
}
