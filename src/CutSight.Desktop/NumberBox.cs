using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls.Shapes;

namespace CutSight.Desktop;

/// <summary>
/// A field for a size: typed, or changed step by step with its buttons, the arrow keys or the wheel. Every change counts at once.
/// It holds mm (or degrees) and shows the unit of the program.
/// </summary>
internal sealed class NumberBox : Border
{
    private static readonly IBrush Edge = PageParts.Brush("#38FFFFFF"), HotEdge = PageParts.Brush("#4FC3F7"), WrongEdge = PageParts.Brush("#FF6B6B"), Fill = PageParts.Brush("#F2262C36");

    private readonly TextBox _text;
    private double? _value;
    private bool _showing;

    /// <param name="unit">What one of the shown unit is in the unit held: 25.4 for inches, 0.5 for a radius shown as a diameter.</param>
    /// <param name="step">In the shown unit.</param>
    public NumberBox(string name, double unit = 1, double step = 1, double width = 62)
    {
        (Unit, Step, Width) = (unit, step, width);
        (Height, CornerRadius, BorderThickness, BorderBrush, Background) = (24, new CornerRadius(4), new Thickness(1), Edge, Fill);
        var up = StepButton(1, "M0,4 L3.5,0.5 L7,4");
        var down = StepButton(-1, "M0,0.5 L3.5,4 L7,0.5");
        var steps = new UniformGrid { Columns = 1, Rows = 2, Children = { up, down } };
        DockPanel.SetDock(steps, Dock.Right);
        _text = new TextBox { Theme = PageParts.Style("NumberText") };
        AutomationProperties.SetName(_text, name);
        ToolTip.SetTip(this, name);
        Child = new DockPanel { Children = { steps, _text } };

        _text.WhenTyped(Typed);
        _text.GotFocus += (_, _) =>
        {
            BorderBrush = HotEdge;
            Entered?.Invoke(true);
            Dispatcher.UIThread.Post(_text.SelectAll);
        };
        _text.LostFocus += (_, _) =>
        {
            BorderBrush = Edge;
            Entered?.Invoke(false);
            Write(_value); // also what was no number
        };
        AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (!_text.IsFocused)
                return; // the page scrolls
            Nudge(Math.Sign(e.Delta.Y));
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key is Key.Up or Key.Down)
            {
                Nudge(e.Key == Key.Up ? 1 : -1);
                e.Handled = true;
            }
            else if (e.Key is Key.Enter or Key.Escape)
            {
                if (e.Key == Key.Escape && _text.Text == Format(_value))
                    return; // nothing to take back: Esc is for the page
                Write(_value);
                _text.SelectAll();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
    }

    public double Unit { get; }
    public double Step { get; }

    /// <summary>Another value, by hand.</summary>
    public event Action<double>? Changed;

    /// <summary>The field is being written in, or not any more.</summary>
    public event Action<bool>? Entered;

    public void Show(double? value)
    {
        bool typing = _text.IsFocused && Number() is double typed && value is double v && Math.Abs(typed * Unit - v) < 1e-6;
        _value = value;
        if (!typing)
            Write(value);
    }

    public void Focus() => _text.Focus();

    private void Write(double? value)
    {
        _showing = true;
        _text.Text = Format(value);
        _showing = false;
        if (_text.IsFocused)
            _text.CaretIndex = _text.Text.Length;
        BorderBrush = _text.IsFocused ? HotEdge : Edge;
    }

    private string Format(double? value) => value is double v ? Tidy(v / Unit).ToString(Unit == 25.4 ? "0.####" : "0.###", CultureInfo.InvariantCulture) : "";

    // Never "-0".
    private static double Tidy(double v) => Math.Abs(v) < 5e-5 ? 0 : v;

    private double? Number() =>
        double.TryParse(_text.Text?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value) ? value : null;

    private void Typed()
    {
        if (_showing)
            return;
        if (Number() is not double value)
        {
            BorderBrush = WrongEdge;
            return;
        }
        BorderBrush = HotEdge;
        Take(value * Unit);
    }

    private void Nudge(int way)
    {
        // To the next whole step, not by a step from a crooked number.
        double now = (_value ?? 0) / Unit, next = way > 0 ? Math.Floor(now / Step + 1 + 1e-6) * Step : Math.Ceiling(now / Step - 1 - 1e-6) * Step;
        Take(next * Unit);
        Write(_value);
    }

    private void Take(double value)
    {
        _value = value;
        Changed?.Invoke(value);
    }

    private RepeatButton StepButton(int way, string arrow)
    {
        var button = new RepeatButton
        {
            Theme = PageParts.Style("NumberStep"), Delay = 350, Interval = 60,
            Content = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(arrow), Stroke = PageParts.Brush("#B4BCC9"), StrokeThickness = 1.2 },
        };
        button.Click += (_, _) => Nudge(way);
        return button;
    }
}
