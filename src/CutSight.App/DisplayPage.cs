using System.Windows;
using System.Windows.Controls;
using CutSight.App.Rendering;

namespace CutSight.App;

/// <summary>What the view shows.</summary>
/// <param name="Faces">The profiles of a tapered wire cut that are drawn; null when there is only one.</param>
/// <param name="Centre">The path of the centre can be chosen: not while the program is measured.</param>
internal sealed record DisplayView(bool Stock, double Opacity, bool? Fixture, bool Holder, bool SeeThrough, bool Cuts, bool Rapids, PathMode Path, bool Centre, WireFaces? Faces,
    ColourMode Colours, bool Axes, bool Grid, bool Wire);

/// <summary>What is seen in the 3D view and how. All of it holds at once; there is nothing to apply.</summary>
internal sealed class DisplayPage : SidePage
{
    private readonly StackPanel _body;
    private DisplayView? _view;

    public DisplayPage()
    {
        _body = Scrolled();
        MainPressed += Close;
    }

    public event Action<DisplayView>? Changed;

    public void Show(DisplayView view)
    {
        // Under the hand on the slider the page stays as it is.
        bool same = _view is { } before && _body.Children.Count > 0 && before with { Opacity = view.Opacity } == view;
        _view = view;
        if (!same)
            Build(view);
    }

    public void Rebuild()
    {
        if (_view is { } view)
            Build(view);
    }

    private void Build(DisplayView view)
    {
        Title = T("Display");
        Buttons(null, T("Done"));
        void Set(DisplayView next) => Changed?.Invoke(next);
        DisplayView Now() => _view!;
        _body.Children.Clear();

        bool path = view is { Cuts: true, Rapids: true }, part = view.Stock && view.Fixture != false;
        _body.Children.Add(PageParts.Chips(
        [
            PageParts.Chip(T("Everything"), path && part, () => Set(Now() with { Stock = true, Fixture = Now().Fixture is null ? null : true, Cuts = true, Rapids = true })),
            PageParts.Chip(T("Only the part"), view is { Stock: true, Cuts: false, Rapids: false } && view.Fixture != true, () => Set(Now() with { Stock = true, Fixture = Now().Fixture is null ? null : false, Cuts = false, Rapids = false })),
            PageParts.Chip(T("Only the path"), path && !view.Stock && view.Fixture != true, () => Set(Now() with { Stock = false, Fixture = Now().Fixture is null ? null : false, Cuts = true, Rapids = true })),
        ]));

        _body.Children.Add(PageParts.Head(T("Part")));
        _body.Children.Add(PageParts.Check(T("Stock"), view.Stock, on => Set(Now() with { Stock = on })));
        var share = PageParts.Text(FormattableString.Invariant($"{view.Opacity:0} %"));
        (share.Width, share.TextAlignment, share.VerticalAlignment) = (40, TextAlignment.Right, VerticalAlignment.Center);
        var opacity = PageParts.Slider(T("Opacity"), 10, 100, 1, v =>
        {
            v = Math.Round(v / 5) * 5;
            share.Text = FormattableString.Invariant($"{v:0} %");
            if (v != Now().Opacity)
                Set(Now() with { Opacity = v });
        });
        opacity.Value = view.Opacity;
        opacity.IsEnabled = view.Stock;
        DockPanel.SetDock(share, Dock.Right);
        var name = PageParts.Text(T("Opacity"));
        (name.VerticalAlignment, name.Margin) = (VerticalAlignment.Center, new Thickness(24, 0, 10, 0));
        _body.Children.Add(new DockPanel { Margin = new Thickness(0, 0, 0, 2), Children = { name, share, opacity } });
        if (view.Fixture is bool fixture)
            _body.Children.Add(PageParts.Check(T("What holds the part"), fixture, on => Set(Now() with { Fixture = on })));

        _body.Children.Add(PageParts.Head(T("Tool")));
        if (!view.Wire)
            _body.Children.Add(PageParts.Check(T("Show the holder"), view.Holder, on => Set(Now() with { Holder = on })));
        _body.Children.Add(PageParts.Check(T("See-through"), view.SeeThrough, on => Set(Now() with { SeeThrough = on })));

        _body.Children.Add(PageParts.Head(T("Path")));
        _body.Children.Add(PageParts.Check(T("Cuts"), view.Cuts, on => Set(Now() with { Cuts = on })));
        _body.Children.Add(PageParts.Check(T("Rapid moves"), view.Rapids, on => Set(Now() with { Rapids = on })));
        _body.Children.Add(Space(PageParts.Choice(
            (T("As programmed"), view.Path == PathMode.Programmed, () => Set(Now() with { Path = PathMode.Programmed })),
            (view.Wire ? T("Centre of the wire") : T("Centre of the tool"), view.Path == PathMode.ToolCentre, () =>
            {
                if (view.Centre)
                    Set(Now() with { Path = PathMode.ToolCentre });
            }))));
        if (view.Faces is { } faces)
            _body.Children.Add(PageParts.Choice(
                (T("Both profiles"), faces == WireFaces.Both, () => Set(Now() with { Faces = WireFaces.Both })),
                (T("Upper"), faces == WireFaces.Upper, () => Set(Now() with { Faces = WireFaces.Upper })),
                (T("Lower"), faces == WireFaces.Lower, () => Set(Now() with { Faces = WireFaces.Lower }))));

        _body.Children.Add(PageParts.Head(T("Line colours")));
        _body.Children.Add(PageParts.Chips(
        [
            PageParts.Chip(T("By motion"), view.Colours == ColourMode.Motion, () => Set(Now() with { Colours = ColourMode.Motion })),
            PageParts.Chip(T("By feed rate"), view.Colours == ColourMode.Feed, () => Set(Now() with { Colours = ColourMode.Feed })),
            PageParts.Chip(T("By tool"), view.Colours == ColourMode.Tool, () => Set(Now() with { Colours = ColourMode.Tool })),
        ]));

        _body.Children.Add(PageParts.Head(T("Around the part")));
        _body.Children.Add(PageParts.Check(T("Axes at the zero"), view.Axes, on => Set(Now() with { Axes = on })));
        _body.Children.Add(PageParts.Check(T("Grid"), view.Grid, on => Set(Now() with { Grid = on })));
    }

    private static Panel Space(Panel panel)
    {
        panel.Margin = new Thickness(-1, 5, -1, 6);
        return panel;
    }
}
