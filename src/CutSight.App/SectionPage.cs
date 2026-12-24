using System.Windows;
using System.Windows.Controls;

namespace CutSight.App;

/// <summary>What the section can do in this program.</summary>
/// <param name="Span">From where to where it can go along the axis, mm; null when there is nothing to cut.</param>
/// <param name="Holes">The places of the holes along the axis, mm, in order.</param>
/// <param name="Deepest">Where the deepest cut is along the axis, or null.</param>
internal sealed record SectionView(int Axis, double At, bool Other, (double Min, double Max)? Span, IReadOnlyList<double> Holes, double? Deepest, bool Inch);

/// <summary>Where the part is cut open: the axis, the place, and the places one usually wants to see.</summary>
internal sealed class SectionPage : SidePage
{
    private readonly StackPanel _body;
    private readonly Slider _slider;
    private NumberBox? _place;
    private SectionView? _view;
    private bool _showing;

    public SectionPage()
    {
        _body = Scrolled();
        _slider = PageParts.Slider("", 0, 1, 0.5, v =>
        {
            if (!_showing && _view is { } view)
                Moved?.Invoke(view.Axis, Math.Round(v / Step) * Step);
        });
        MainPressed += Close;
    }

    /// <summary>The section goes across this axis (0 X, 1 Y, 2 Z), at this place; null for where it was on that axis.</summary>
    public event Action<int, double?>? Moved;

    /// <summary>The other part is to be seen.</summary>
    public event Action? Turned;

    private double Step => _view!.Inch ? 0.254 : 0.5;

    public void Show(SectionView view)
    {
        bool same = _view is { } before && _body.Children.Count > 0 && before.Axis == view.Axis && before.Other == view.Other && before.Inch == view.Inch && before.Span == view.Span && before.Holes.SequenceEqual(view.Holes);
        _view = view;
        if (!same)
            Build(view);
        _showing = true;
        _slider.Value = view.At;
        _place!.Show(view.At);
        _showing = false;
    }

    public void Rebuild()
    {
        if (_view is not { } view)
            return;
        _body.Children.Clear();
        Show(view);
    }

    private void Build(SectionView view)
    {
        Title = T("Section");
        Buttons(null, T("Done"));
        _body.Children.Clear();
        _body.Children.Add(PageParts.Choice([.. "XYZ".Select((name, axis) => (name.ToString(), view.Axis == axis, (Action)(() => Moved?.Invoke(axis, null))))]));
        _showing = true;
        (_slider.Minimum, _slider.Maximum) = view.Span ?? (0, 1);
        _showing = false;
        _slider.IsEnabled = view.Span is not null;
        _slider.ToolTip = T("Place of the section");
        _slider.Margin = new Thickness(0, 2, 0, 4);
        _body.Children.Add(_slider);
        _place = new NumberBox(T("Place of the section"), view.Inch ? 25.4 : 1, view.Inch ? 0.02 : 0.5) { IsEnabled = view.Span is not null };
        _place.Changed += v => Moved?.Invoke(view.Axis, v);
        _body.Children.Add(PageParts.Row(T($"At {"XYZ"[view.Axis].ToString()}"), _place, PageParts.Text(view.Inch ? "in" : "mm")));
        if (view.Span is not var (min, max))
        {
            _body.Children.Add(PageParts.Tip(T("There is nothing to cut open along this axis.")));
            return;
        }
        _body.Children.Add(PageParts.Head(T("Cut through")));
        var chips = new List<System.Windows.Controls.Primitives.ToggleButton> { PageParts.Chip(T("the middle"), false, () => Moved?.Invoke(view.Axis, (min + max) / 2)) };
        var holes = view.Holes.Where(h => h > min && h < max).ToList();
        if (holes.Count > 0)
            chips.Add(PageParts.Chip(T($"{holes.Count:a hole|holes}"), false, () => Moved?.Invoke(view.Axis, Next(holes)), holes.Count > 1 ? T("Click again for the next one") : null));
        if (view.Deepest is double deepest && deepest > min && deepest < max)
            chips.Add(PageParts.Chip(T("the deepest cut"), false, () => Moved?.Invoke(view.Axis, deepest)));
        _body.Children.Add(PageParts.Chips(chips));
        _body.Children.Add(PageParts.Buttons(PageParts.Button(T("The other part"), () => Turned?.Invoke(), T("What was cut away is seen, and the other part goes"))));
        _body.Children.Add(PageParts.Tip(T("Or click the part, and the section goes through there. The arrow in the view moves it too.")));
    }

    /// <summary>The next hole after the place of the section, and after the last one the first.</summary>
    private double Next(List<double> holes) => holes.Where(h => h > _view!.At + 0.01).DefaultIfEmpty(holes[0]).First();
}
