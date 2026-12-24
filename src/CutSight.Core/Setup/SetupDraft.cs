using CutSight.Core.Editing;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;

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
}

/// <summary>
/// The stock and what holds it while they are changed in the viewer, before they are applied. Each change gives a new draft,
/// so that the one before can be taken back.
/// </summary>
public sealed record SetupDraft(StockSource Source, StockBox? Stock)
{
    public Vise? Vise { get; init; }
    public IReadOnlyList<ClampItem> Clamps { get; init; } = [];
    public Chuck? Chuck { get; init; }
    public Tailstock? Tailstock { get; init; }

    /// <summary>The fixtures that CAM wrote beside the program hold the part, and nothing set here.</summary>
    public bool FromCam { get; init; }

    public static SetupDraft Of(StockSource source, StockBox? stock, SimpleFixture fixture) => new(source, stock)
    {
        Vise = fixture.Vise, Clamps = ClampItem.Read(fixture.Clamps, stock), Chuck = fixture.Chuck, Tailstock = fixture.Tailstock,
    };

    public SimpleFixture Fixture => new(Vise, [.. Clamps.SelectMany(c => c.Pieces)]) { Chuck = Chuck, Tailstock = Tailstock };

    /// <summary>Another stock; what holds it goes with its sides, and with the bottom that it stands on.</summary>
    public SetupDraft WithStock(StockSource source, StockBox? stock)
    {
        var next = this with { Source = source, Stock = stock };
        if (stock is null || Stock is not { } from || stock == from)
            return next;
        return next with
        {
            Vise = Vise is null ? null : FollowedBy(Vise, from, stock),
            Clamps = [.. Clamps.Select(c => c.On(stock, from))],
        };
    }

    /// <summary>The jaws are put at the sides by the stock itself; they hold as much of its height as before.</summary>
    private static Vise FollowedBy(Vise vise, StockBox from, StockBox to)
    {
        double low = vise.AlongX ? to.Min.Y - from.Min.Y : to.Min.X - from.Min.X, high = vise.AlongX ? to.Max.Y - from.Max.Y : to.Max.X - from.Max.X;
        return vise with { Top = vise.Top + to.Min.Z - from.Min.Z, Centre = vise.Centre is double centre && Math.Abs(low - high) < 1e-9 ? centre + low : vise.Centre };
    }

    /// <summary>Something else holds the part now, in the place of what CAM wrote; nothing when all of it is empty.</summary>
    public SetupDraft Held(Vise? vise, params IReadOnlyList<ClampItem> clamps) => this with { FromCam = false, Vise = vise, Clamps = clamps };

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
        double diameter = new double[] { 125, 160, 200, 250, 315 }.FirstOrDefault(d => d >= bar.Diameter * 2.5, 400), hold = Math.Min(30, Math.Round(bar.Size.Z / 3));
        return new Chuck(diameter, Math.Ceiling(bar.Min.Z + hold), 30, Math.Round(Math.Min(diameter, bar.Diameter + 60)));
    }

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
