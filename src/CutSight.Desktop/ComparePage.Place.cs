using CutSight.Core.Machining;
using CutSight.Core.Setup;
using Point = CutSight.Core.Machining.ZeroPoint;

namespace CutSight.Desktop;

/// <summary>Where the model lies: with the zero it has in its file, or put there by points, as the part of a clamping before is in the setup.</summary>
internal sealed partial class ComparePage
{
    /// <summary>What there is to show of it.</summary>
    /// <param name="Place">Null when the model has the zero of the program.</param>
    /// <param name="Box">The box round the model, where it lies in the program.</param>
    /// <param name="Path">The feed moves from above.</param>
    /// <param name="IsBeside">It does not lie where the stock is.</param>
    /// <param name="Finding">Its place is being looked for.</param>
    /// <param name="Said">What came of that, or where the place is from.</param>
    internal sealed record ModelLies(PartPlace? Place, StockBox Box, Geometry? Path, bool Lathe, bool IsBeside, bool Finding, (NoteState State, string Text)? Said);

    private readonly StackPanel _place = new();
    private readonly List<Action> _followPlace = [];
    private ModelLies? _lies;
    private string _placeForm = "";

    /// <summary>The model is being put in its place: its points are in the view, and the list of places is not.</summary>
    public bool Placing { get; private set; }

    public event Action? PlacingChanged;

    /// <summary>Null for the zero that it has in its file.</summary>
    public event Action<PartPlace?>? ModelPlaced;

    public event Action? FitWanted;

    /// <summary>What <see cref="ModelPlaced"/> is given first when points are chosen.</summary>
    public Func<PartPlace>? FirstPlace { get; set; }

    /// <param name="lies">Null when it is a program that is compared with.</param>
    public void ShowModel(ModelLies? lies)
    {
        _lies = lies;
        string form = string.Join('|', lies is null, Placing, lies?.Place is null, lies?.Lathe, lies?.IsBeside, lies?.Finding, lies?.Said, Placing ? "" : lies?.Place);
        if (form != _placeForm)
        {
            _placeForm = form;
            BuildPlace();
            return;
        }
        foreach (var follow in _followPlace)
            follow();
    }

    public void SetPlacing(bool on)
    {
        if (on == Placing)
            return;
        Placing = on;
        _places.IsVisible = !on;
        PlacingChanged?.Invoke();
    }

    /// <summary>A side of the model was clicked in the view: it comes up.</summary>
    public bool TurnUp(Core.Geometry.Vec3 way)
    {
        if (_lies?.Place is not { } place)
            return false;
        ModelPlaced?.Invoke(place.WithUp(way));
        return true;
    }

    public bool PutZero(Point point)
    {
        if (_lies?.Place is not { } place)
            return false;
        ModelPlaced?.Invoke(place with { Zero = point });
        return true;
    }

    private void BuildPlace()
    {
        _place.Children.Clear();
        _followPlace.Clear();
        if (_lies is not { } lies)
            return;
        if (!Placing)
        {
            if (lies.IsBeside)
            {
                _place.Children.Add(PageParts.Head(T("Zero of the model")));
                _place.Children.Add(PageParts.Note(NoteState.Warning, T("The model does not lie where the program cuts: its zero is another one."),
                    button: PageParts.Button(T("Put it there…"), Begin, T("By the points of the model, or found by itself"))));
                return;
            }
            var how = PageParts.Text(lies.Place is null ? T("as in its file") : T("by points"));
            _place.Children.Add(PageParts.Row(T("Zero of the model"), how, PageParts.Button(T("Change…"), Begin, T("For a model that has another zero than the program"))));
            Say();
            if (lies.Place is { } there)
                _place.Children.Add(PageParts.Tip(InWords(there, lies.Lathe)));
            return;
        }

        _place.Children.Add(PageParts.Head(T("Zero of the model"), PageParts.Button(T("Done"), () => SetPlacing(false))));
        _place.Children.Add(PageParts.Choice((T("As in its file"), lies.Place is null, () => ModelPlaced?.Invoke(null)), (T("By points"), lies.Place is not null, ByPoints)));
        if (lies.Place is null)
        {
            _place.Children.Add(PageParts.Tip(T("The model has the same zero as the program, with Z up.")));
            Say();
            return;
        }
        if (!lies.Lathe)
        {
            var find = PageParts.Button(lies.Finding ? T("Looking for it…") : T("Find the place"), () => FitWanted?.Invoke(), T("Tries every side and turn, and takes the place where the model fits best on what the program cuts"));
            find.IsEnabled = !lies.Finding;
            _place.Children.Add(PageParts.Buttons(find));
        }
        Say();
        _place.Children.Add(PageParts.Tip(lies.Lathe ? T("Which side of the model, as it stands in its file, is at the free end, towards Z+?")
            : T("Which side of the model, as it stands in its file, is up? Click it here or on the model.")));
        _place.Children.Add(PageParts.Chips(SetupPage.Sides().Select(side =>
        {
            var chip = PageParts.Chip(side.Item2, false, () => Put(p => p with { Up = side.Item1, Turn = 0 }));
            _followPlace.Add(() => chip.IsChecked = (_lies?.Place?.Up ?? PartFace.Top) == side.Item1);
            return chip;
        })));
        _place.Children.Add(PageParts.Row(lies.Lathe ? T("Turned about Z") : T("Turned on the table"), Quarter("⟲ 90°", 90, T("Turns the model by 90°, against the clock")), Quarter("90° ⟳", 270, T("Turns the model by 90°, with the clock"))));
        if (!lies.Lathe)
        {
            var points = Enumerable.Range(0, 9).Select(i =>
            {
                var (x, y) = (i % 3 - 1, i / 3 - 1);
                var (point, mark) = SetupPage.PointOn(T("The zero is at this point of the model"), () => Put(p => p with { Zero = new(x, y, ZeroOf(p).Z) }));
                _followPlace.Add(() => mark(_lies?.Place is { } now && (ZeroOf(now).X, ZeroOf(now).Y) == (x, y)));
                return point;
            }).ToList();
            var sketch = new SetupSketch(222, (s, dc) =>
            {
                if (_lies is { } now)
                    SetupSketch.DrawStock(s, dc, now.Box, now.Path, new(null, null, null), points, (N(now.Box.Size.X), N(now.Box.Size.Y), N(now.Box.Size.Z)));
            });
            sketch.Children.AddRange(points);
            _followPlace.Add(sketch.Redraw);
            _place.Children.Add(sketch);
            _place.Children.Add(PageParts.Tip(T("Click the point of the model that the zero of the program is counted from, here or on the model.")));
        }
        var heights = (lies.Lathe ? new[] { (T("at the free end"), 1), (T("in the middle"), 0), (T("at the chuck"), -1) } : [(T("on top"), 1), (T("in the middle"), 0), (T("at the bottom"), -1)]).Select(h =>
        {
            var chip = PageParts.Chip(h.Item1, false, () => Put(p => p with { Zero = ZeroOf(p) with { Z = h.Item2 } }));
            _followPlace.Add(() => chip.IsChecked = _lies?.Place is { } now && ZeroOf(now).Z == h.Item2);
            return (Control)chip;
        });
        _place.Children.Add(PageParts.Row(T("Z0 is"), [.. heights]));
        _place.Children.Add(PageParts.Row(T("Moved from that point"), lies.Lathe ? [PageParts.Text("Z"), Along(2, "Z")] : [PageParts.Text("X"), Along(0, "X"), PageParts.Text("Y"), Along(1, "Y"), PageParts.Text("Z"), Along(2, "Z")]));
        foreach (var follow in _followPlace)
            follow();

        void Say()
        {
            if (_lies?.Said is var (state, text))
                _place.Children.Add(PageParts.Note(state, text));
        }

        Button Quarter(string text, int by, string tip)
        {
            var button = PageParts.Button(text, () => Put(p => p with { Up = p.Up ?? PartFace.Top, Turn = (p.Turn + by) % 360 }), tip);
            button.Margin = new Thickness(4, 0, 0, 0);
            return button;
        }

        NumberBox Along(int axis, string letter)
        {
            var box = new NumberBox($"{T("Moved from that point")} {letter}", _inch ? 25.4 : 1, _inch ? 0.01 : 0.5, 54);
            box.Changed += v => Put(p => p with { Shift = StockEdit.With(p.Shift, axis, v) });
            _followPlace.Add(() => box.Show(_lies?.Place is { } now ? StockEdit.On(now.Shift, axis) : null));
            return box;
        }
    }

    private void Begin()
    {
        SetPlacing(true);
        ByPoints();
    }

    private void ByPoints()
    {
        if (_lies is { Place: null } && FirstPlace is { } first)
            ModelPlaced?.Invoke(first());
    }

    private void Put(Func<PartPlace, PartPlace> change)
    {
        if (_lies?.Place is { } place)
            ModelPlaced?.Invoke(change(place));
    }

    private static Point ZeroOf(PartPlace place) => place.Zero ?? Point.Usual;

    private string N(double mm) => (Math.Abs(mm) < 5e-5 ? 0 : mm / (_inch ? 25.4 : 1)).ToString(_inch ? "0.####" : "0.###", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Which side is up and how far the zero is from which point: a wrong zero in the program is seen in these numbers only.</summary>
    private string InWords(PartPlace place, bool lathe)
    {
        var zero = ZeroOf(place);
        string side = SetupPage.Sides().First(s => s.Item1 == (place.Up ?? PartFace.Top)).Item2;
        string up = lathe ? T($"At the free end: {side}") : place.Up is null or PartFace.Top ? T("Up: as in its file") : T($"Up: {side}");
        if (place.Turn != 0)
            up += ", " + T($"turned {place.Turn}°");
        string[] at = lathe ? [zero.Z > 0 ? T("at the free end") : zero.Z < 0 ? T("at the chuck") : T("in the middle")]
            : [.. new[] { zero.X < 0 ? T("at the left") : zero.X > 0 ? T("at the right") : "", zero.Y < 0 ? T("at the front") : zero.Y > 0 ? T("at the back") : "", (zero.X, zero.Y) == (0, 0) ? T("in the middle") : "", zero.Z > 0 ? T("on top") : zero.Z < 0 ? T("at the bottom") : T("half way up") }.Where(w => w.Length > 0)];
        string point = string.Join(" ", at), moved = lathe ? $"Z{N(place.Shift.Z)}" : $"X{N(place.Shift.X)} Y{N(place.Shift.Y)} Z{N(place.Shift.Z)}";
        return up + ". " + T($"The zero is {moved} from the point {point}.");
    }
}
