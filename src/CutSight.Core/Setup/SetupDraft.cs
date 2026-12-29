using CutSight.Core.Editing;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Setup;

/// <summary>Where the stock comes from.</summary>
public enum StockSource
{
    /// <summary>The blank of the program, or round what it cuts.</summary>
    Automatic,
    Block,
    Round,

    /// <summary>From an STL.</summary>
    Mesh,

    /// <summary>The part as the program of the clamping before leaves it.</summary>
    Earlier,
}

/// <summary>
/// The stock and what holds it while they are changed in the viewer, before they are applied. Each change gives a new draft,
/// so that the one before can be taken back.
/// </summary>
public sealed record SetupDraft(StockSource Source, StockBox? Stock)
{
    /// <summary>How the part of the program before stands here, for <see cref="StockSource.Earlier"/>. It is known also when that program is not found.</summary>
    public PartPlace? Place { get; init; }

    public Vise? Vise { get; init; }
    public IReadOnlyList<ClampItem> Clamps { get; init; } = [];
    public Chuck? Chuck { get; init; }
    public Tailstock? Tailstock { get; init; }

    /// <summary>The chuck of the second spindle of a lathe.</summary>
    public Chuck? SecondChuck { get; init; }

    /// <summary>The fixtures that CAM wrote beside the program hold the part, and nothing set here.</summary>
    public bool FromCam { get; init; }

    public static SetupDraft Of(StockSource source, StockBox? stock, SimpleFixture fixture) => new(source, stock)
    {
        Vise = fixture.Vise, Clamps = ClampItem.Read(fixture.Clamps, stock), Chuck = fixture.Chuck, Tailstock = fixture.Tailstock, SecondChuck = fixture.SecondChuck,
    };

    public SimpleFixture Fixture => new(Vise, [.. Clamps.SelectMany(c => c.Pieces)]) { Chuck = Chuck, Tailstock = Tailstock, SecondChuck = SecondChuck };

    /// <summary>Another stock; what holds it goes with its sides, and with the bottom that it stands on.</summary>
    public SetupDraft WithStock(StockSource source, StockBox? stock)
    {
        var next = this with { Source = source, Stock = stock, Place = source == StockSource.Earlier ? stock?.Part?.Place ?? Place : null };
        if (stock is null || Stock is not { } from || stock == from)
            return next;
        return next with
        {
            Vise = Vise is null ? null : FollowedBy(Vise, from, stock),
            Clamps = [.. Clamps.Select(c => c.On(stock, from))],
            // On a table the jaws go with the end that they hold; on a lathe the chuck stays, and the bar is pulled out of it.
            Chuck = Chuck is { AlongX: true } chuck ? chuck with { Face = chuck.Face + (chuck.AtRight ? stock.Max.X - from.Max.X : stock.Min.X - from.Min.X) } : Chuck,
        };
    }

    /// <summary>The jaws are put at the sides by the stock itself; they hold as much of its height as before.</summary>
    private static Vise FollowedBy(Vise vise, StockBox from, StockBox to)
    {
        double low = vise.AlongX ? to.Min.Y - from.Min.Y : to.Min.X - from.Min.X, high = vise.AlongX ? to.Max.Y - from.Max.Y : to.Max.X - from.Max.X;
        return vise with { Top = vise.Top + to.Min.Z - from.Min.Z, Centre = vise.Centre is double centre && Math.Abs(low - high) < 1e-9 ? centre + low : vise.Centre };
    }

    /// <summary>Something else holds the part now, in the place of what CAM wrote; nothing when all of it is empty.</summary>
    public SetupDraft Held(Vise? vise, params IReadOnlyList<ClampItem> clamps) => this with { FromCam = false, Vise = vise, Clamps = clamps, Chuck = null };

    /// <summary>The chuck of a rotary table holds the part, and nothing else.</summary>
    public SetupDraft HeldBy(Chuck chuck) => Held(null) with { Chuck = chuck };

    /// <summary>What CAM wrote holds the part again.</summary>
    public SetupDraft HeldByCam() => Held(null) with { FromCam = true };

    /// <summary>What the program has to say about what holds the part.</summary>
    /// <param name="cam">There are fixtures of CAM: that they do not hold has to be said too.</param>
    public IReadOnlyList<SettingText> FixtureTexts(bool inch, bool cam) =>
        FromCam ? [] : cam && Fixture.IsEmpty ? [SettingsComments.NoFixture] : SettingsComments.For(Fixture, inch);

    public SetupDraft WithClamp(int index, ClampItem item) => this with { Clamps = [.. Clamps.Select((c, i) => i == index ? item : c)] };

    /// <summary>A strap clamp with other sizes, or at another place, kept on the stock.</summary>
    public SetupDraft WithStrap(int index, StrapClamp strap) =>
        Stock is not { } stock || !strap.IsValid ? this : WithClamp(index, ClampItem.Of(strap with { At = strap.Within(stock, strap.At) }, stock));

    /// <summary>A vise to begin with: it holds about a third of the height, along the shorter way of the stock.</summary>
    public static Vise NewVise(StockBox stock)
    {
        bool alongX = stock.Size.X < stock.Size.Y;
        double side = alongX ? stock.Size.Y : stock.Size.X, hold = Math.Max(3, Math.Round(stock.Size.Z / 3));
        double width = new double[] { 100, 125, 150, 160, 200 }.FirstOrDefault(w => w >= side, 200);
        return new Vise(alongX, Math.Min(stock.Max.Z, stock.Min.Z + hold), width, 20);
    }

    /// <summary>A chuck to begin with: it holds 30 mm of the bar, or a third of a short one.</summary>
    public static Chuck NewChuck(StockBox bar)
    {
        double diameter = SizeFor(bar.Diameter), hold = Math.Min(30, Math.Round(bar.Size.Z / 3));
        return new Chuck(diameter, Math.Ceiling(bar.Min.Z + hold), 30, Math.Round(Math.Min(diameter, bar.Diameter + 60)));
    }

    /// <summary>
    /// The chuck of a rotary table to begin with: at the end of the stock where the cuts leave more room, 30 mm of it in the jaws, or as much as is free there.
    /// </summary>
    /// <param name="usual">The chuck that was set last: its body and its jaws are taken, for it is the same on every program. How far the jaws are open is by the bar.</param>
    public static Chuck NewTableChuck(StockBox stock, Toolpath path, Chuck? usual = null)
    {
        const double least = 8, gap = 2;
        var cuts = Bounds3.Empty;
        foreach (var move in path.Moves.Where(m => !m.IsRapid && !m.NotCutting))
        {
            double r = path.ToolFor(move).Diameter / 2;
            var bounds = ArcMath.Bounds(move);
            cuts = cuts.Include(bounds.Min - new Vec3(r, 0, 0)).Include(bounds.Max + new Vec3(r, 0, 0));
        }
        double across = Across(stock), length = stock.Size.X, left = cuts.IsEmpty ? length : cuts.Min.X - stock.Min.X, right = cuts.IsEmpty ? length : stock.Max.X - cuts.Max.X;
        bool atRight = right > left + 1e-6;
        double free = Math.Max(left, right) - gap, hold = Math.Min(30, Math.Round(length / 3));
        if (free >= least)
            hold = Math.Min(hold, Math.Floor(free));
        double diameter = usual?.Diameter ?? SizeFor(across);
        return new Chuck(diameter, atRight ? Math.Floor(stock.Max.X - hold) : Math.Ceiling(stock.Min.X + hold), usual?.JawLength ?? 30, Math.Round(Math.Min(diameter, across + 60)))
        {
            AlongX = true, AtRight = atRight, Body = usual?.Body,
        };
    }

    /// <summary>What the jaws of a rotary table are opened to.</summary>
    private static double Across(StockBox stock) => stock.Shape == StockShape.Bar ? stock.Diameter : Math.Max(stock.Size.Y, stock.Size.Z);

    /// <summary>
    /// The chuck of the second spindle to begin with: over the free end of the part as far as the first side is turned to one diameter,
    /// at most 25 mm, and half of a short part at most.
    /// </summary>
    /// <param name="main">The chuck of the main spindle: that of the second one is mostly of its size or smaller.</param>
    public static Chuck NewSecondChuck(StockBox bar, Toolpath path, Chuck? main = null)
    {
        double end = path.Stages.Select(s => s.CutAt).FirstOrDefault(c => c is not null) ?? bar.Min.Z, length = Math.Max(bar.Max.Z - end, 1);
        double diameter = Math.Min(main?.Diameter ?? 400, SizeFor(bar.Diameter));
        return new Chuck(diameter, Math.Floor(Math.Min(bar.Max.Z, 0) - Math.Min(25, Math.Round(length / 2.5))), 25, Math.Round(Math.Min(diameter, bar.Diameter + 50))) { AtRight = true };
    }

    /// <summary>A usual size of chuck for a bar.</summary>
    private static double SizeFor(double bar) => new double[] { 125, 160, 200, 250, 315 }.FirstOrDefault(d => d >= bar * 2.5, 400);

    public static Tailstock NewTailstock() => new(0, 60, 35);

    /// <summary>The way each clamp stands in a common arrangement, on a stock.</summary>
    public SetupDraft WithClamps(params ClampSide[] sides)
    {
        if (Stock is not { } stock)
            return this;
        var middle = new Vec3((stock.Min.X + stock.Max.X) / 2, (stock.Min.Y + stock.Max.Y) / 2, 0);
        var items = sides.Select(s => StrapClamp.Near(stock, s == ClampSide.Left ? stock.Min.X - 1e6 : s == ClampSide.Right ? stock.Max.X + 1e6 : middle.X,
            s == ClampSide.Front ? stock.Min.Y - 1e6 : s == ClampSide.Back ? stock.Max.Y + 1e6 : middle.Y)).Select(s => ClampItem.Of(s, stock));
        return Held(Vise, [.. items]);
    }
}
