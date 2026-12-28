using Avalonia.Automation;
using Avalonia.Controls.Shapes;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using CutSight.Desktop.Rendering;
using CutSight.Core.Setup;
using Path = Avalonia.Controls.Shapes.Path;

namespace CutSight.Desktop;

/// <summary>What the pages of the panel on the right are made of, in one look: tiles, chips, rows with a number, notes with a button.</summary>
internal static class PageParts
{
    /// <summary>What App.axaml has under this name.</summary>
    public static T Resource<T>(string name) => Application.Current!.TryGetResource(name, null, out object? found) && found is T thing ? thing
        : throw new KeyNotFoundException(name);

    public static FontFamily Glyphs => Resource<FontFamily>("Icons");

    public static FontFamily Mono => Resource<FontFamily>("Mono");

    public static ControlTheme Style(string name) => Resource<ControlTheme>(name);

    /// <summary>The brush for a colour of the dark look; it follows the theme.</summary>
    public static IBrush Brush(string colour) => Palette.Brush(Color.Parse(colour));

    /// <summary>The brush for a colour of the 3D view.</summary>
    public static IBrush Brush(Rgb colour) => Palette.Brush(colour);

    /// <summary>A brush that stays the same in both themes: what is drawn on the material, or lies on a strong colour.</summary>
    public static IBrush Fixed(string colour) => new ImmutableSolidColorBrush(Color.Parse(colour));

    public static Path Picture(string name, double width = 34) => new()
    {
        Data = Resource<Geometry>(name), Width = width, Height = width * 32 / 44, Stretch = Stretch.Uniform, StrokeThickness = 1.3, StrokeJoin = PenLineJoin.Round,
        Stroke = Brush("#D5E4F5"), Fill = Brush("#1F9FCFFF"),
    };

    public const string Red = "#FF6B6B", Amber = "#FFC04D";

    /// <summary>How many errors (red) and warnings (amber) there are, to be seen at once; null when there are none.</summary>
    /// <param name="small">Only the counts, for the narrow row of tabs: their colours say what they are.</param>
    public static Panel? Badges(int errors, int warnings, bool small = false)
    {
        if (errors + warnings == 0)
            return null;
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (errors > 0)
            row.Children.Add(Badge("⛔", errors, "#D9363E", Fixed("#FFFFFF")));
        if (warnings > 0)
            row.Children.Add(Badge("⚠", warnings, Amber, Brush("#1B1405")));
        return row;

        Border Badge(string sign, int count, string fill, IBrush ink) => new()
        {
            Background = Brush(fill), CornerRadius = new CornerRadius(7), Padding = small ? new Thickness(4, 0, 4, 1) : new Thickness(6, 0, 6, 1), Margin = new Thickness(1, 1, 1, 0),
            Child = new TextBlock { Text = small ? count > 99 ? "99+" : $"{count}" : $"{sign} {count}", FontSize = 10.5, FontWeight = FontWeight.Bold, Foreground = ink },
        };
    }

    public static TextBlock Text(string text, double size = 12, double opacity = 1) => new() { Text = text, FontSize = size, Opacity = opacity, TextWrapping = TextWrapping.Wrap };

    public static TextBlock Tip(string text) => new() { Text = text, FontSize = 11, Opacity = 0.65, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 5) };

    /// <summary>The name of a group, and at its right end something to press.</summary>
    public static Control Head(string text, Control? right = null)
    {
        var head = new HeaderedContentControl { Theme = Style("SectionHead"), Header = text, Margin = new Thickness(0, 9, 0, 6), VerticalAlignment = VerticalAlignment.Center };
        if (right is null)
            return head;
        DockPanel.SetDock(right, Dock.Right);
        return new DockPanel { Children = { right, head } };
    }

    public static ToggleButton Tile(string picture, string text, bool on, Action chosen, string? tip = null)
    {
        // A name that is too long for its tile takes a second line.
        var name = new TextBlock
        {
            Text = text, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 4, 0, 0),
            TextWrapping = TextWrapping.WrapWithOverflow, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        return Toggle("Tile", new StackPanel { Children = { Picture(picture), name } }, on, chosen, tip, text);
    }

    public static Panel Tiles(params ToggleButton[] tiles)
    {
        var row = new UniformGrid { Rows = 1, Margin = new Thickness(-2, 0, -2, 6) };
        foreach (var tile in tiles)
        {
            tile.Margin = new Thickness(2, 0, 2, 0);
            row.Children.Add(tile);
        }
        return row;
    }

    /// <summary>One choice of a few, side by side, each as wide as its name needs.</summary>
    public static Panel Choice(params (string Text, bool On, Action Chosen)[] parts)
    {
        var row = new Grid { Margin = new Thickness(-1, 0, -1, 6) };
        foreach (var (text, on, chosen) in parts)
        {
            var part = Toggle("StepTab", new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis }, on, chosen, null, text);
            part.Margin = new Thickness(1, 0, 1, 0);
            Grid.SetColumn(part, row.ColumnDefinitions.Count);
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(text.Length + 3, GridUnitType.Star) });
            row.Children.Add(part);
        }
        return row;
    }

    public static ToggleButton Chip(string text, bool on, Action chosen, string? tip = null) => Toggle("Chip", new TextBlock { Text = text }, on, chosen, tip, text);

    public static Panel Chips(IEnumerable<ToggleButton> chips)
    {
        var row = new WrapPanel();
        foreach (var chip in chips)
            row.Children.Add(chip);
        return row;
    }

    /// <summary>A button that stays pressed as long as what it chooses holds: the page says when, a click alone does not.</summary>
    public static ToggleButton Toggle(string style, Control content, bool on, Action chosen, string? tip, string name)
    {
        var button = new ToggleButton { Theme = Style(style), Content = content, IsChecked = on, [ToolTip.TipProperty] = tip };
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) =>
        {
            button.IsChecked = button.IsChecked != true;
            chosen();
        };
        return button;
    }

    public static Button Link(string text, Action chosen) => Press("PageLink", text, chosen);

    public static Button Button(string text, Action chosen, string? tip = null)
    {
        var button = Press("PageButton", text, chosen);
        ToolTip.SetTip(button, tip);
        return button;
    }

    private static Button Press(string style, string text, Action chosen)
    {
        var button = new Button { Theme = Style(style), Content = text };
        button.Click += (_, _) => chosen();
        return button;
    }

    public static Panel Buttons(params Button[] buttons)
    {
        var row = new WrapPanel { Margin = new Thickness(0, 4, 0, 2) };
        foreach (var button in buttons)
        {
            button.Margin = new Thickness(0, 0, 6, 6);
            row.Children.Add(button);
        }
        return row;
    }

    /// <summary>A name with its number (or more than one) at the right end.</summary>
    public static Grid Row(string name, params Control[] fields)
    {
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var field in fields)
        {
            if (field is TextBlock text)
                (text.VerticalAlignment, text.Margin, text.Opacity) = (VerticalAlignment.Center, new Thickness(7, 0, 4, 0), 0.75);
            right.Children.Add(field);
        }
        Grid.SetColumn(right, 1);
        var label = Text(name);
        label.VerticalAlignment = VerticalAlignment.Center;
        return new Grid
        {
            Margin = new Thickness(0, 2, 0, 2),
            ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } },
            Children = { label, right },
        };
    }

    public static CheckBox Check(string text, bool on, Action<bool> chosen, string? tip = null)
    {
        var box = new CheckBox { IsChecked = on, Content = Text(text), [ToolTip.TipProperty] = tip, Margin = new Thickness(0, 1, 0, 1) };
        box.Click += (_, _) => chosen(box.IsChecked == true);
        return box;
    }

    /// <summary>A slider, and what it is about before it when there is a name.</summary>
    public static Slider Slider(string name, double from, double to, double step, Action<double> moved)
    {
        var slider = new Slider { Minimum = from, Maximum = to, SmallChange = step, LargeChange = step * 10, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(slider, name);
        slider.ValueChanged += (_, e) => moved(e.NewValue);
        return slider;
    }

    /// <summary>A line of code, or a few, as they go into the program.</summary>
    public static Border Code(IReadOnlyList<string> lines, int most = 3)
    {
        var text = new StackPanel();
        foreach (string line in lines.Take(most))
            text.Children.Add(new TextBlock { Text = line, FontFamily = Mono, FontSize = 11.5, Foreground = Brush("#D7E9A8"), TextWrapping = TextWrapping.Wrap });
        if (lines.Count > most)
            text.Children.Add(Text(T($"… and {lines.Count - most} {lines.Count - most:line more|lines more}"), 11, 0.65));
        return new Border { Background = Brush("#99101319"), CornerRadius = new CornerRadius(4), Padding = new Thickness(7, 5, 7, 6), Margin = new Thickness(0, 6, 0, 2), Child = text };
    }

    /// <summary>One thing that was checked: a sign, a line, what it means, and the button that puts it right.</summary>
    public static Control Note(NoteState state, string text, string? detail = null, Control? button = null, Action? chosen = null)
    {
        var (sign, colour) = state switch { NoteState.Good => ("✓", "#81C784"), NoteState.Warning => ("⚠", "#FFC857"), NoteState.Error => ("⛔", "#FF6B6B"), _ => ("i", "#9FCFFF") };
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Text(text) } };
        if (!string.IsNullOrEmpty(detail))
            words.Children.Add(Text(detail, 11, 0.7));
        Grid.SetColumn(words, 1);
        var row = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(20) }, new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } },
            Children = { new TextBlock { Text = sign, Foreground = Brush(colour), FontSize = 12, Margin = new Thickness(1, 1, 0, 0) }, words },
        };
        if (button is Control end)
        {
            Grid.SetColumn(end, 2);
            (end.VerticalAlignment, end.Margin) = (VerticalAlignment.Center, new Thickness(6, 0, 0, 0));
            row.Children.Add(end);
        }
        var frame = new Border { CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1), Padding = new Thickness(6, 4, 5, 5), Margin = new Thickness(0, 0, 0, 3), Child = row,
            Background = state == NoteState.Error ? Brush("#26FF6B6B") : Brushes.Transparent, BorderBrush = state == NoteState.Error ? Brush("#99FF6B6B") : Brushes.Transparent };
        if (chosen is not null)
        {
            frame.Cursor = Cursors.Hand;
            words.PointerReleased += (_, _) => chosen();
            words.Background = Brushes.Transparent;
        }
        return frame;
    }
}
