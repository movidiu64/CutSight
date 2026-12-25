using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace CutSight.App;

/// <summary>
/// A page of the panel on the right with something to set: its name with the way back, what is set, and at the bottom at most two buttons,
/// the blue one for what is usually done next.
/// </summary>
internal class SidePage : UserControl
{
    private readonly TextBlock _title = new() { FontWeight = FontWeights.SemiBold, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button _back;
    private readonly StackPanel _top;

    protected SidePage()
    {
        _back = PageParts.Link("\uE76B", GoBack);
        (_back.FontFamily, _back.FontSize, _back.Padding) = (PageParts.Glyphs, 11, new Thickness(6, 5, 8, 5));
        Second = PageParts.Button("", () => SecondPressed?.Invoke());
        Main = new Button { Padding = new Thickness(14, 4, 14, 5), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right };
        Main.SetResourceReference(StyleProperty, "AccentButtonStyle");
        Main.Click += (_, _) => MainPressed?.Invoke();
        DockPanel.SetDock(Second, Dock.Left);
        _top = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 0, 12, 2), Children = { _back, _title } };
        DockPanel.SetDock(_top, Dock.Top);
        var foot = new Border
        {
            BorderBrush = PageParts.Brush("#24FFFFFF"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(12, 8, 12, 3), Margin = new Thickness(0, 6, 0, 0),
            Child = new DockPanel { Children = { Second, Main } },
        };
        DockPanel.SetDock(foot, Dock.Bottom);
        Fixed.Margin = new Thickness(12, 0, 12, 0);
        DockPanel.SetDock(Fixed, Dock.Top);
        Layout.Children.Add(_top);
        Layout.Children.Add(foot);
        Layout.Children.Add(Fixed);
        Content = Layout;
        (Foreground, FontSize) = (PageParts.Brush("#F2F2F2"), 12);
        KeyDown += (_, e) =>
        {
            // Only from a field: anywhere else the viewer hears the key.
            if (e.Key != Key.Escape || e.OriginalSource is not TextBox)
                return;
            e.Handled = true;
            GoBack();
        };
    }

    /// <summary>The way back, or Esc.</summary>
    public event Action? Closed;
    protected event Action? MainPressed;
    protected event Action? SecondPressed;

    protected DockPanel Layout { get; } = new();

    /// <summary>What stays in place while the rest scrolls.</summary>
    protected StackPanel Fixed { get; } = new();
    protected Button Main { get; }
    protected Button Second { get; }

    /// <summary>Without a name there is no way back either: the first page of a few.</summary>
    protected string? Title
    {
        set
        {
            _top.Visibility = value is null ? Visibility.Collapsed : Visibility.Visible;
            _title.Text = value ?? "";
            _back.ToolTip = T("Back");
            AutomationProperties.SetName(_back, T("Back"));
        }
    }

    protected void Close() => Closed?.Invoke();

    /// <summary>The arrow beside the name.</summary>
    public virtual void GoBack() => Close();

    /// <summary>What is between the name and the buttons, scrolled when it is too long.</summary>
    protected StackPanel Scrolled()
    {
        var body = new StackPanel { Margin = new Thickness(12, 0, 12, 0) };
        Layout.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body });
        return body;
    }

    protected void Buttons(string? second, string? main)
    {
        Main.Visibility = main is null ? Visibility.Collapsed : Visibility.Visible;
        Second.Visibility = second is null ? Visibility.Collapsed : Visibility.Visible;
        (Second.Content, Main.Content) = (second, main);
    }

    /// <summary>A list in which one row is chosen.</summary>
    protected static System.Windows.Controls.Primitives.ToggleButton Row(UIElement content, string name, bool on, Action chosen, string? tip = null) =>
        PageParts.Toggle("RowTab", content, on, chosen, tip, name);

    /// <summary>A name, and under it what there is to say of it.</summary>
    protected static StackPanel Lines(string text, string? detail)
    {
        var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis } } };
        if (!string.IsNullOrEmpty(detail))
            lines.Children.Add(new TextBlock { Text = detail, FontSize = 11, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
        return lines;
    }
}
