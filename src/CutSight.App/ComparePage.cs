using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;
using CutSight.Core.Parts;

namespace CutSight.App;

/// <summary>What the stock is compared with, the tolerance, how much is in it, and the places that are not, to go to one by one.</summary>
internal sealed class ComparePage : SidePage
{
    /// <summary>So many places are listed; past that the comparison is of two different parts.</summary>
    public const int Listed = 30;

    private readonly StackPanel _tolerance = new(), _places = new(), _changes = new();
    private readonly ContentControl _file = new() { Focusable = false };
    private IReadOnlyList<ComparedPlace> _list = [];
    private int _chosen = -1;
    private bool _inch, _built;

    public ComparePage()
    {
        var body = Scrolled();
        Figures.Margin = new Thickness(0, 8, 0, 0);
        Figures.Children.Add(Share("#5CC273", Same));
        Figures.Children.Add(Share("#EB4D47", Deep));
        Figures.Children.Add(Share("#5994F2", Left));
        Note.Margin = new Thickness(0, 8, 0, 4);
        With.FontWeight = FontWeights.Normal;
        With.TextTrimming = TextTrimming.CharacterEllipsis;
        With.TextWrapping = TextWrapping.NoWrap;
        foreach (var part in new UIElement[] { _file, _tolerance, Figures, _places, _changes, Note })
            body.Children.Add(part);
        SecondPressed += Close;
        MainPressed += () => Go(_chosen + 1 < Math.Min(_list.Count, Listed) ? _chosen + 1 : 0);
        Rebuild();
        ShowPlaces([], -1, null);
    }

    // Written by the comparison itself: see ViewerControl.Compare.cs.
    public TextBlock With { get; } = PageParts.Text("");
    public TextBlock Same { get; } = PageParts.Text("");
    public TextBlock Deep { get; } = PageParts.Text("");
    public TextBlock Left { get; } = PageParts.Text("");
    public TextBlock Note { get; } = PageParts.Text("", 11, 0.65);
    public StackPanel Figures { get; } = new();

    /// <summary>mm.</summary>
    public double Tolerance { get; private set; } = 0.05;

    public event Action? ToleranceChanged;
    public event Action? AnotherWanted;
    public event Action<int>? PlaceChosen;
    public event Action<int>? LineChosen;

    private static DockPanel Share(string colour, TextBlock text)
    {
        var square = new Rectangle { Width = 10, Height = 10, Fill = PageParts.Brush(colour), Margin = new Thickness(0, 4, 8, 0), VerticalAlignment = VerticalAlignment.Top };
        return new DockPanel { Margin = new Thickness(0, 0, 0, 3), Children = { square, text } };
    }

    public void Use(bool inch)
    {
        if (inch == _inch && _built)
            return;
        _inch = inch;
        Rebuild();
    }

    /// <summary>The names on the page, in the language chosen.</summary>
    public void Rebuild()
    {
        _built = true;
        Title = T("Compare");
        Buttons(T("Stop"), T("Next place"));
        Second.ToolTip = T("Stop comparing");
        if (With.Parent is Panel before)
            before.Children.Remove(With);
        var other = PageParts.Button(T("Another…"), () => AnotherWanted?.Invoke(), T("Compare with another part or program…"));
        (other.Margin, other.VerticalAlignment) = (new Thickness(8, 0, 0, 0), VerticalAlignment.Center);
        DockPanel.SetDock(other, Dock.Right);
        With.VerticalAlignment = VerticalAlignment.Center;
        _file.Content = new Border { Background = PageParts.Brush("#0DFFFFFF"), CornerRadius = new CornerRadius(5), Padding = new Thickness(8, 5, 5, 5), Child = new DockPanel { Children = { other, With } } };

        _tolerance.Children.Clear();
        _tolerance.Children.Add(PageParts.Head(T("Tolerance ±")));
        double unit = _inch ? 25.4 : 1;
        var box = new NumberBox(T("Tolerance ±"), unit, _inch ? 0.001 : 0.01);
        var chips = new List<(double Value, System.Windows.Controls.Primitives.ToggleButton Chip)>();
        foreach (double v in _inch ? new[] { 0.001, 0.002, 0.005, 0.01 } : [0.02, 0.05, 0.1, 0.2])
            chips.Add((v * unit, PageParts.Chip(v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture), false, () => Set(v * unit))));
        box.Changed += v => Set(Math.Max(v, 0));
        var row = PageParts.Chips(chips.Select(c => c.Chip));
        var fields = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, Children = { box, new TextBlock { Text = _inch ? "in" : "mm", Margin = new Thickness(6, 0, 0, 0), Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center } } };
        DockPanel.SetDock(fields, Dock.Right);
        _tolerance.Children.Add(new DockPanel { Children = { fields, row } });
        Follow();

        void Set(double tolerance)
        {
            Tolerance = tolerance;
            Follow();
            ToleranceChanged?.Invoke();
        }

        void Follow()
        {
            box.Show(Tolerance);
            foreach (var (value, chip) in chips)
                chip.IsChecked = Math.Abs(value - Tolerance) < 1e-6;
        }
    }

    // ---------------------------------------------------------------- the places

    /// <param name="chosen">The one that is looked at, or −1.</param>
    /// <param name="say">What a place is called, and what else there is to say of it; null while there is nothing to list.</param>
    public void ShowPlaces(IReadOnlyList<ComparedPlace> places, int chosen, Func<ComparedPlace, (string Text, string? Detail)>? say)
    {
        (_list, _chosen) = (places, chosen);
        Main.IsEnabled = places.Count > 0;
        _places.Children.Clear();
        if (say is null)
            return;
        var count = PageParts.Text(places.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), 11.5, 0.75);
        count.VerticalAlignment = VerticalAlignment.Center;
        _places.Children.Add(PageParts.Head(T("Out of tolerance"), count));
        if (places.Count == 0)
            _places.Children.Add(PageParts.Note(Core.Setup.NoteState.Good, T("Nothing is out of tolerance.")));
        for (int i = 0; i < Math.Min(places.Count, Listed); i++)
        {
            int index = i;
            var place = places[i];
            double off = place.Off / (_inch ? 25.4 : 1);
            var by = new TextBlock
            {
                Text = (off > 0 ? "+" : "−") + Math.Abs(off).ToString(_inch ? "0.0000" : "0.00", System.Globalization.CultureInfo.InvariantCulture), FontWeight = FontWeights.SemiBold,
                Foreground = PageParts.Brush(off < 0 ? "#FF8D86" : "#8DB6FF"), MinWidth = 48, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
            };
            DockPanel.SetDock(by, Dock.Left);
            var (text, detail) = say(place);
            var row = Row(new DockPanel { Children = { by, Lines(text, detail) } }, text, i == chosen, () => Go(index));
            _places.Children.Add(row);
            if (i == chosen)
                row.Loaded += (_, _) => row.BringIntoView();
        }
        if (places.Count > Listed)
            _places.Children.Add(PageParts.Tip(T($"… and {places.Count - Listed} {places.Count - Listed:more place|more places}")));
    }

    private void Go(int index)
    {
        if (index < _list.Count)
            PlaceChosen?.Invoke(index);
    }

    // ---------------------------------------------------------------- what changed, tool by tool

    /// <summary>What changed from another program, tool by tool; null when there is nothing to say.</summary>
    public void ShowChanges(IReadOnlyList<ChangeRow>? rows)
    {
        _changes.Children.Clear();
        ChangesShown = rows is not null;
        if (rows is null)
            return;
        _changes.Children.Add(PageParts.Head(T("What changed, before → in this program")));
        foreach (var row in rows)
        {
            var words = new StackPanel();
            foreach (var change in row.Changes)
            {
                var text = PageParts.Text(change.Text);
                (text.Foreground, text.Cursor, text.ToolTip, text.Background) = (change.Colour, change.Hand, change.Tip, System.Windows.Media.Brushes.Transparent);
                if (change.Line is int line)
                    text.MouseLeftButtonUp += (_, _) => LineChosen?.Invoke(line);
                words.Children.Add(text);
            }
            var name = new TextBlock { Text = row.Name, FontWeight = FontWeights.SemiBold, MinWidth = row.Name.Length > 0 ? 34 : 0, Margin = new Thickness(0, 0, row.Name.Length > 0 ? 8 : 0, 0) };
            _changes.Children.Add(new DockPanel { Margin = new Thickness(0, 1, 0, 3), Children = { name, words } });
        }
    }

    public bool ChangesShown { get; private set; }
}
