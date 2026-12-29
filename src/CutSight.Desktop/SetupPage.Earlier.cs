using Avalonia.Controls.Shapes;
using CutSight.Core.Machining;
using CutSight.Core.Setup;
using Point = CutSight.Core.Machining.ZeroPoint;

namespace CutSight.Desktop;

/// <summary>The stock that another program leaves: which one, which side of its part is up now, and where the zero is on it.</summary>
internal sealed partial class SetupPage
{
    private EarlierProgram? _before;
    private string? _beforeProblem;

    /// <summary>The part of a program is wanted as it stands here; the answer comes with <see cref="UseEarlier"/>.</summary>
    public event Action<PartPlace>? EarlierWanted;

    /// <summary>The program before is to be chosen.</summary>
    public event Action? ProgramWanted;

    private PartPlace Place => Draft!.Place!;

    /// <summary>The part comes from this program: clamped again, with its top still up, until something else is said.</summary>
    public void UseProgram(string name) => PlacePart(Draft?.Place is { } place ? place with { File = name } : Again(name));

    private static PartPlace Again(string name) => new(name, PartFace.Top, 0, Point.Usual);

    /// <summary>Puts the part in another way, or on another zero.</summary>
    public void PlacePart(PartPlace place)
    {
        if (Draft is null || (Draft.Source == StockSource.Earlier && Draft.Place == place))
            return;
        Draft = Draft with { Source = StockSource.Earlier, Place = place };
        Fail(null);
        Refresh();
        EarlierWanted?.Invoke(place);
    }

    /// <summary>The stock that was asked for.</summary>
    /// <param name="problem">Why there is none.</param>
    public void UseEarlier(PartPlace place, EarlierProgram? program, StockBox? stock, string? problem)
    {
        if (Draft is not { Source: StockSource.Earlier } draft || draft.Place != place)
            return; // something else was chosen meanwhile
        (_before, _beforeProblem) = (program, problem);
        Draft = draft.WithStock(StockSource.Earlier, stock) with { Place = place };
        Refresh();
        Changed?.Invoke(false);
    }

    /// <summary>A side of the part was clicked in the view: it comes up.</summary>
    public bool TurnUp(Core.Geometry.Vec3 way)
    {
        if (Draft is not { Source: StockSource.Earlier, Place: { IsSame: false } place })
            return false;
        PlacePart(place.WithUp(way));
        return true;
    }

    public bool PutZero(Point point)
    {
        if (Draft is not { Source: StockSource.Earlier, Place: { IsSame: false } place })
            return false;
        PlacePart(place with { Zero = point });
        return true;
    }

    private string EarlierForm() => string.Join('|', Draft!.Place?.File, Draft.Place?.IsSame, Draft.Stock?.Part is not null, _beforeProblem, _before?.Name, _before?.Doubts.Count());

    private void ChooseEarlier()
    {
        if (Draft!.Source == StockSource.Earlier)
            return;
        (_before, _beforeProblem) = (null, null);
        if (_context!.Before is { } name)
        {
            PlacePart(Again(name));
            return;
        }
        Draft = Draft.WithStock(StockSource.Earlier, null);
        Refresh();
        ProgramWanted?.Invoke();
    }

    private void BuildEarlier()
    {
        var name = PageParts.Text(Draft!.Place is null ? T("not chosen yet") : _before?.Name ?? Place.File);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        (name.TextWrapping, name.MaxWidth) = (TextWrapping.NoWrap, 130);
        Add(PageParts.Row(T("The part comes from"), name, PageParts.Button(Draft.Place is null ? T("Choose…") : T("Another program…"), () => ProgramWanted?.Invoke())));
        if (Draft.Place is null)
        {
            Add(PageParts.Tip(T("The program that cut the part in the clamping before. It stands in the same folder as this one.")));
            return;
        }
        if (_beforeProblem is not null)
            Add(PageParts.Note(NoteState.Error, _beforeProblem));
        bool same = Place.IsSame;
        Add(PageParts.Choice((T("Clamped again"), !same, () => PlacePart(same ? Again(Place.File) : Place)), (T("Same clamping"), same, () => PlacePart(new(Place.File)))));
        bool ready = Draft.Stock?.Part is not null;
        if (same)
        {
            Add(PageParts.Tip(T("The part was not taken out between the two programs, and the zero is where it was.")));
            if (ready)
                AddSketch(222, (s, dc) => DrawPart(s, dc, []));
            AddShift(T("Zero moved by"));
            AddDoubts();
            return;
        }

        Add(PageParts.Tip(T("Which side of the part, as it stood there, is up now? Click it here or on the part.")));
        AddChips(Sides().Select(side => (side.Item2, (Func<bool>)(() => (Place.Up ?? PartFace.Top) == side.Item1), (Action)(() => PlacePart(Place with { Up = side.Item1, Turn = 0 })))));
        AddRow(T("Turned on the table"), Quarter("⟲ 90°", 90, T("Turns the part on the table by 90°, against the clock")), Quarter("90° ⟳", 270, T("Turns the part on the table by 90°, with the clock")));
        if (ready)
        {
            var points = Enumerable.Range(0, 9).Select(i => PartPoint(i % 3 - 1, i / 3 - 1)).ToList();
            AddSketch(222, (s, dc) => DrawPart(s, dc, points), [.. points]);
            Add(PageParts.Tip(T("Click the point where you took the zero, here or on the part.")));
        }
        AddChipRow(T("Z0 is"), [(T("on top"), 1), (T("in the middle"), 0), (T("at the bottom"), -1)]);
        AddShift(T("Moved from that point"));
        AddDoubts();

        Button Quarter(string text, int by, string tip)
        {
            var button = PageParts.Button(text, () => PlacePart(Place with { Up = Place.Up ?? PartFace.Top, Turn = (Place.Turn + by) % 360 }), tip);
            button.Margin = new Thickness(4, 0, 0, 0);
            return button;
        }

        void AddChipRow(string label, IReadOnlyList<(string Text, int Z)> heights)
        {
            var chips = heights.Select(h =>
            {
                var chip = PageParts.Chip(h.Text, false, () => PlacePart(Place with { Zero = Zero with { Z = h.Z } }));
                _follow.Add(() => chip.IsChecked = Zero.Z == h.Z);
                return chip;
            });
            AddRow(label, [.. chips]);
        }
    }

    /// <summary>The sides of a part, with their names.</summary>
    internal static (PartFace, string)[] Sides() =>
        [(PartFace.Top, T("Top side")), (PartFace.Bottom, T("Bottom side")), (PartFace.Front, T("Front side")), (PartFace.Back, T("Back side")), (PartFace.Left, T("Left side")), (PartFace.Right, T("Right side"))];

    private Point Zero => Place.Zero ?? Point.Usual;

    private void DrawPart(SetupSketch sketch, DrawingContext dc, IReadOnlyList<ToggleButton> points)
    {
        if (Draft?.Stock is { } stock)
            SetupSketch.DrawStock(sketch, dc, stock, _path, new(null, null, null), points, (N(stock.Size.X), N(stock.Size.Y), N(stock.Size.Z)));
    }

    private void AddShift(string name)
    {
        NumberBox Along(int axis, string letter) => Number($"{name} {letter}", "o" + letter.ToLowerInvariant(), () => Draft?.Place is { } place ? StockEdit.On(place.Shift, axis) : null, v =>
        {
            PlacePart(Place with { Shift = StockEdit.With(Place.Shift, axis, v) });
            return Draft!;
        }, width: 54);
        AddRow(name, PageParts.Text("X"), Along(0, "X"), PageParts.Text("Y"), Along(1, "Y"), PageParts.Text("Z"), Along(2, "Z"));
    }

    private void AddDoubts()
    {
        if (_beforeProblem is not null)
            return;
        foreach (var doubt in _before?.Doubts ?? [])
            Add(PageParts.Note(NoteState.Warning, char.ToUpper(doubt.Local[0]) + doubt.Local[1..]));
    }

    private ToggleButton PartPoint(int x, int y)
    {
        var (point, mark) = PointOn(T("The zero is at this point of the part"), () => PutZero(new(x, y, Zero.Z)));
        _follow.Add(() => mark(Draft?.Place is not null && (Zero.X, Zero.Y) == (x, y)));
        return point;
    }

    /// <summary>A point on a drawing that can be chosen, and what marks it as the chosen one.</summary>
    internal static (ToggleButton Point, Action<bool> Mark) PointOn(string tip, Action chosen)
    {
        var dot = new Ellipse { Width = 9, Height = 9, StrokeThickness = 1.4 };
        var point = PageParts.Toggle("Tile", dot, false, chosen, tip, tip);
        point.Template = BarePoint;
        (point.Width, point.Height) = (20, 20);
        return (point, on =>
        {
            Mark(dot, on);
            point.IsChecked = on;
        });
    }

    private static void Mark(Ellipse dot, bool on)
    {
        dot.Fill = PageParts.Brush(on ? "#4FC3F7" : "#1B212B");
        dot.Stroke = PageParts.Brush(on ? "#FFFFFF" : "#C9D2DE");
    }
}
