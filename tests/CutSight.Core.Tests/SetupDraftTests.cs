using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Setup;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>The stock and its fixture while they are changed: sizes, faces, the zero point, clamps, and the checks with their repairs.</summary>
public class SetupDraftTests
{
    private static readonly StockBox Block = new(new Vec3(-5, -5, -24), new Vec3(165, 105, 1));

    // ---------------------------------------------------------------- the stock

    [Fact]
    public void A_face_moves_alone_and_never_through_the_other()
    {
        var wider = StockEdit.MoveFace(Block, 0, true, 170);
        Assert.Equal((-5.0, 170.0, 105.0), (wider.Min.X, wider.Max.X, wider.Max.Y));
        Assert.Equal(-4.5, StockEdit.MoveFace(Block, 0, true, -50).Max.X);
        Assert.Equal(0.5, StockEdit.MoveFace(Block, 2, false, 20).Min.Z);
    }

    [Fact]
    public void The_side_of_a_bar_changes_its_diameter_about_the_centre()
    {
        var bar = StockBox.Cylinder(10, 20, 60, -40, 0);
        var larger = StockEdit.MoveFace(bar, 0, false, -25);
        Assert.Equal((70.0, 10.0, 20.0), (larger.Diameter, larger.CentreX, larger.CentreY));
        Assert.True(StockEdit.MoveFace(bar with { Bore = 20 }, 0, true, 0) is { IsValid: true, Bore: 20 });
    }

    [Theory]
    [InlineData(0, -5, 175)]
    [InlineData(0.5, -10, 170)]
    [InlineData(1, -15, 165)]
    public void A_new_size_keeps_the_point_of_the_zero(double anchor, double from, double to)
    {
        var box = StockEdit.Resize(Block, 0, 180, anchor);
        Assert.Equal((from, to), (box.Min.X, box.Max.X));
        Assert.Equal((Block.Min.Y, Block.Max.Y), (box.Min.Y, box.Max.Y));
    }

    [Fact]
    public void The_zero_goes_to_a_point_of_the_stock()
    {
        Assert.Equal((5.0, 5.0), StockEdit.ZeroFrom(Block, 0, 0));
        Assert.Equal((0.0, 0.0), StockEdit.NearestAnchor(Block));
        var middle = StockEdit.ZeroAt(Block, 0.5, 0.5);
        Assert.Equal((-85.0, 85.0, -55.0, 55.0), (middle.Min.X, middle.Max.X, middle.Min.Y, middle.Max.Y));
        Assert.Equal((0.5, 0.5), StockEdit.NearestAnchor(middle));
        Assert.Equal(Block, StockEdit.ZeroAt(middle, 0, 0, 5, 5));
        Assert.Equal((Block.Min.Z, Block.Max.Z), (middle.Min.Z, middle.Max.Z));
    }

    // ---------------------------------------------------------------- clamps

    [Theory]
    [InlineData(ClampSide.Left)]
    [InlineData(ClampSide.Right)]
    [InlineData(ClampSide.Front)]
    [InlineData(ClampSide.Back)]
    public void A_strap_clamp_is_read_again_from_its_comments(ClampSide side)
    {
        var clamp = new StrapClamp(side, 50.5, 16, 30, 70, 14);
        var draft = new SetupDraft(StockSource.Block, Block) { Clamps = [ClampItem.Of(clamp, Block), new(null, [new StockBox(new Vec3(200, 0, -24), new Vec3(210, 10, 5))])] };
        string program = string.Join("\n", SettingsComments.For(draft.Fixture, false).Select(t => $"(CUTSIGHT {t.Text})"))
            + "\nG21 G90\nT1 M06\nM03 S1000\nG00 X10 Y50 Z5\nG01 Z-2 F100\nX90\nM30";
        var fixture = Interpreter.Run(program).Settings!.Fixture;
        Assert.Equal(4, fixture.Clamps.Count);
        var read = ClampItem.Read(fixture.Clamps, Block);
        Assert.Equal(2, read.Count);
        Assert.Equal(clamp, read[0].Strap);
        Assert.Null(read[1].Strap);
    }

    [Fact]
    public void A_strap_clamp_stands_on_the_edge_with_its_bolt_beside_the_stock()
    {
        var pieces = new StrapClamp(ClampSide.Left, 50).Pieces(Block);
        Assert.Equal((-59.0, 11.0, 1.0, 15.0), (pieces[0].Min.X, pieces[0].Max.X, pieces[0].Min.Z, pieces[0].Max.Z));
        Assert.Equal((-59.0, -43.0, -24.0, 1.0), (pieces[1].Min.X, pieces[1].Max.X, pieces[1].Min.Z, pieces[1].Max.Z));
        Assert.True(pieces[2].Max.X < Block.Min.X && pieces[2].Min.X > pieces[1].Max.X);
    }

    [Fact]
    public void On_a_round_stock_it_reaches_over_the_round_edge()
    {
        var bar = StockBox.Cylinder(0, 0, 100, -20, 0);
        Assert.Equal(-40, new StrapClamp(ClampSide.Left, 30).Edge(bar), 6);
        Assert.Equal(50, new StrapClamp(ClampSide.Back, 0).Edge(bar), 6);
    }

    [Fact]
    public void Clamps_go_with_the_edge_of_a_stock_that_changes()
    {
        var draft = new SetupDraft(StockSource.Block, Block).WithClamps(ClampSide.Left, ClampSide.Right);
        Assert.Equal(2, draft.Clamps.Count);
        var smaller = draft.WithStock(StockSource.Block, Block with { Max = new Vec3(140, 105, 3) });
        Assert.Equal(140 - 16, smaller.Clamps[1].Pieces[0].Min.X, 6);
        Assert.Equal(3, smaller.Clamps[0].Pieces[0].Min.Z);
    }

    [Fact]
    public void A_click_near_a_side_puts_a_clamp_there()
    {
        var clamp = StrapClamp.Near(Block, 150, 60);
        Assert.Equal((ClampSide.Right, 60.0), (clamp.Side, clamp.At));
        Assert.Equal((ClampSide.Front, 10.0), (StrapClamp.Near(Block, 3, -4) with { Side = ClampSide.Front }) is var f ? (f.Side, f.Within(Block, 0)) : default);
        Assert.Equal(ClampSide.Left, clamp.Mirrored(Block).Side);
    }

    // ---------------------------------------------------------------- the checks

    private const string Slot = """
        (CUTSIGHT T1 D10 FL30 SO45)
        G21 G90
        T1 M06
        M03 S3000
        G00 X80 Y-20
        Z5
        G01 Z-6 F300
        Y50
        G00 Z5
        X20 Y20
        X140
        G00 Z50
        M30
        """;

    private static SetupReview Review(string program, SetupDraft draft, bool estimated = false) => SetupReview.Find(Interpreter.Run(program), draft, estimated);

    [Fact]
    public void A_stock_that_is_too_high_is_told_and_repaired()
    {
        var review = Review(Slot, new SetupDraft(StockSource.Block, Block with { Max = new Vec3(165, 105, 8) }));
        var note = Assert.Single(review.StockNotes, n => n.State == NoteState.Error);
        Assert.Contains("into the stock with a rapid", note.Text.English);
        var repaired = note.Repair!.Find(default)!;
        Assert.InRange(repaired.Stock!.Max.Z, 0, 5);
        Assert.DoesNotContain(Review(Slot, repaired).StockNotes, n => n.State == NoteState.Error);
    }

    [Fact]
    public void What_stays_on_the_top_and_under_the_cuts_is_told()
    {
        var notes = Review(Slot, new SetupDraft(StockSource.Block, Block)).StockNotes;
        Assert.Contains(notes, n => n.Text.English == "1 mm stay on the top, above Z0");
        Assert.Contains(notes, n => n.Text.English == "18 mm stay under the deepest cut" && n.Line == 7);
        Assert.DoesNotContain(notes, n => n.State is NoteState.Error or NoteState.Warning);
        Assert.Contains(Review(Slot, new SetupDraft(StockSource.Automatic, Block), true).StockNotes, n => n.State == NoteState.Warning);
    }

    [Fact]
    public void A_stock_away_from_the_cuts_is_told()
    {
        var note = Assert.Single(Review(Slot, new SetupDraft(StockSource.Block, StockEdit.MovedTo(Block, new Vec3(500, 500, -24)))).StockNotes);
        Assert.Equal(NoteState.Error, note.State);
        Assert.Equal(StockSource.Automatic, note.Repair!.Find(default)!.Source);
    }

    [Fact]
    public void Jaws_in_the_way_are_lowered()
    {
        var draft = new SetupDraft(StockSource.Block, Block) { Vise = new Vise(false, -2, 125, 20) };
        var review = Review(Slot, draft);
        var note = Assert.Single(review.FixtureNotes, n => n.State == NoteState.Error);
        Assert.Equal("T1 runs into the vise", note.Text.English);
        Assert.Single(review.Hits);
        Assert.NotEmpty(review.Struck);
        var repaired = note.Repair!.Find(default)!;
        Assert.InRange(repaired.Vise!.Top, -10, -6);
        var after = Review(Slot, repaired).FixtureNotes;
        Assert.DoesNotContain(after, n => n.State is NoteState.Error or NoteState.Warning);
        Assert.Contains(after, n => n.Text.English.StartsWith("The vise holds", StringComparison.Ordinal));
    }

    [Fact]
    public void A_clamp_in_the_way_goes_to_the_nearest_free_place()
    {
        var draft = new SetupDraft(StockSource.Block, Block)
        {
            Clamps = [ClampItem.Of(new StrapClamp(ClampSide.Left, 90), Block), ClampItem.Of(new StrapClamp(ClampSide.Front, 80), Block)],
        };
        var review = Review(Slot, draft);
        Assert.Equal([null, 1], review.ClampHits);
        var note = Assert.Single(review.FixtureNotes, n => n.State == NoteState.Error);
        Assert.Equal("T1 runs into clamp 2", note.Text.English);
        var repaired = note.Repair!.Find(default)!;
        Assert.Equal(draft.Clamps[0], repaired.Clamps[0]);
        Assert.Equal([null, null], Review(Slot, repaired).ClampHits);
    }

    [Fact]
    public void The_stock_is_not_run_again_when_only_the_fixture_changes()
    {
        var path = Interpreter.Run(Slot);
        var draft = new SetupDraft(StockSource.Block, Block);
        var first = SetupReview.Find(path, draft, false);
        var second = SetupReview.Find(path, draft with { Vise = SetupDraft.NewVise(Block) }, false, before: first);
        Assert.Same(first.Cut, second.Cut);
    }

    [Fact]
    public void What_CAM_wrote_holds_until_something_else_or_nothing_is_chosen()
    {
        var cam = new SetupDraft(StockSource.Automatic, Block) { FromCam = true };
        Assert.Empty(cam.FixtureTexts(false, cam: true));
        Assert.True(cam.WithStock(StockSource.Block, Block with { Max = Block.Max + new Vec3(5, 0, 0) }).FromCam);
        Assert.Equal("FIXTURE NONE", Assert.Single(cam.Held(null).FixtureTexts(false, cam: true)).Text);
        Assert.Empty(cam.Held(null).FixtureTexts(false, cam: false));
        Assert.StartsWith("VISE", Assert.Single(cam.Held(SetupDraft.NewVise(Block)).FixtureTexts(false, cam: true)).Text);
        Assert.False(cam.WithClamps(ClampSide.Left).FromCam);
        Assert.True(cam.WithClamps(ClampSide.Left).HeldByCam() is { FromCam: true, Fixture.IsEmpty: true });
    }

    private const string Shaft = """
        (CUTSIGHT T1 CNMG120408 PCLNR2525M12)
        (CUTSIGHT T5 D10 DRILL SO60)
        G21
        T0101
        G96 S200 M03
        G50 S2500
        G00 X54 Z2
        X46
        G01 Z-62 F0.25
        X54
        G00 Z50
        T0505
        G97 S900 M03
        G00 X0 Z5
        G01 Z-20 F0.1
        G00 Z50
        M30
        """;

    private static SetupReview OnLathe(SetupDraft draft) =>
        SetupReview.Find(Interpreter.Run(Shaft, new InterpreterOptions { Dialect = Dialect.FanucLathe }), draft, false);

    [Fact]
    public void A_bar_is_pulled_out_of_the_jaws_that_a_tool_runs_into()
    {
        var bar = StockBox.Cylinder(0, 0, 50, -85, 1);
        var draft = new SetupDraft(StockSource.Round, bar) { Chuck = new Chuck(160, -55, 30, 110) };
        var note = Assert.Single(OnLathe(draft).FixtureNotes, n => n.State == NoteState.Error);
        Assert.Contains("into the jaws", note.Text.English);
        var repaired = note.Repair!.Find(default)!;
        Assert.InRange(repaired.Chuck!.Face, -75, -62);
        Assert.Equal(30, repaired.Chuck.Face - repaired.Stock!.Min.Z, 6);
        Assert.DoesNotContain(OnLathe(repaired).FixtureNotes, n => n.State == NoteState.Error);
    }

    [Fact]
    public void A_drill_on_the_axis_and_a_tailstock_do_not_go_together()
    {
        var draft = new SetupDraft(StockSource.Round, StockBox.Cylinder(0, 0, 50, -120, 1)) { Chuck = new Chuck(160, -90, 30, 110), Tailstock = new Tailstock(0, 20, 35) };
        var note = Assert.Single(OnLathe(draft).FixtureNotes, n => n.Repair is not null);
        Assert.Contains("T5 runs into the tailstock", note.Text.English);
        Assert.Null(note.Repair!.Find(default)!.Tailstock);
    }

    [Fact]
    public void A_bar_far_out_of_the_chuck_wants_a_tailstock()
    {
        var draft = new SetupDraft(StockSource.Round, StockBox.Cylinder(0, 0, 50, -230, 1)) { Chuck = new Chuck(160, -200, 30, 110) };
        var note = Assert.Single(OnLathe(draft).FixtureNotes, n => n.State == NoteState.Warning);
        Assert.StartsWith("The bar stands out 4 times", note.Text.English);
        Assert.NotNull(note.Repair!.Find(default)!.Tailstock);
    }
}
