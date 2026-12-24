using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CutSight.Core.Analysis;
using CutSight.Core.Toolpaths;

namespace CutSight.App;

/// <summary>
/// The Properties page of the panel on the right. It follows what is chosen: an operation with its tool and how it cuts, or, with none, what the
/// program runs on. A size that a check needs is filled in here.
/// </summary>
public partial class PropertiesCard : UserControl
{
    private OperationRow? _row;
    private ToolDefinition? _tool;
    private bool _inch;

    public PropertiesCard() => InitializeComponent();

    public event Action? WholeChosen;
    /// <summary>What the click on a row of the setup opens.</summary>
    public event Action<StepKind>? SetupChosen;
    public event Action<Operation>? ToolChosen;
    public event Action<Operation>? RunChosen;
    public event Action<Operation>? OnlyChosen;
    public event Action<Operation>? LineChosen;
    /// <summary>A tool with the sizes that were filled in.</summary>
    public event Action<ToolDefinition>? Filled;

    /// <summary>No operation: what the program runs on.</summary>
    internal void Show(IReadOnlyList<SetupRow> setup)
    {
        (_row, _tool) = (null, null);
        SetupList.ItemsSource = setup;
        SetupPanel.Visibility = Visibility.Visible;
        OperationPanel.Visibility = Visibility.Collapsed;
    }

    internal void Show(OperationRow row, ToolDefinition? tool, OperationFacts facts, (int First, int Last) lines, bool inch, bool alone)
    {
        bool same = _row?.Operation.Number == row.Operation.Number && _tool?.Number == tool?.Number;
        (_row, _tool, _inch) = (row, tool, inch);
        SetupPanel.Visibility = Visibility.Collapsed;
        OperationPanel.Visibility = Visibility.Visible;
        OperationColour.Background = row.Brush;
        OperationTitle.Text = row.Title.Replace("  ", " ");
        ToolButton.Content = tool is { Shape: ToolShape.Wire } ? T("Machine setup") : tool is not null && OperationFacts.IsUnknown(tool) ? T("Set the tool") : T("Change the tool");
        ToolFacts.ItemsSource = facts.Tool.Select(f => new FactRow(f)).ToList();
        CutFacts.ItemsSource = (List<FactRow>)
        [
            .. facts.Cut.Select(f => new FactRow(f)), new(T("Time"), row.Time),
            new(T("Lines"), $"{lines.First + 1} – {lines.Last + 1}"),
        ];
        OnlyButton.Content = alone ? T("Show all") : T("Only this one");

        var missing = tool is null ? [] : OperationFacts.Missing(tool);
        FillBox.Visibility = missing.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        // What is being typed stays when the program is read again.
        if (!same || FillList.ItemsSource is not List<FillRow> rows || !rows.Select(r => r.Size).SequenceEqual(missing))
        {
            FillList.ItemsSource = missing.Select(size => new FillRow(size, tool!, inch)).ToList();
            FillError.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>The caret goes into the first size that is missing.</summary>
    public void StartFilling() => Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
    {
        if (FillBox.IsVisible && FillList.ItemContainerGenerator.ContainerFromIndex(0) is FrameworkElement first)
            first.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    });

    private void Whole_Click(object sender, RoutedEventArgs e) => WholeChosen?.Invoke();

    private void Setup_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: SetupRow row })
            SetupChosen?.Invoke(row.Opens);
    }

    private void Tool_Click(object sender, RoutedEventArgs e) => With(ToolChosen);

    private void Run_Click(object sender, RoutedEventArgs e) => With(RunChosen);

    private void Only_Click(object sender, RoutedEventArgs e) => With(OnlyChosen);

    private void Line_Click(object sender, RoutedEventArgs e) => With(LineChosen);

    private void With(Action<Operation>? action)
    {
        if (_row is { } row)
            action?.Invoke(row.Operation);
    }

    private void Fill_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        Fill_Click(sender, e);
    }

    /// <summary>One size may be left empty when the other is filled in; none is not enough.</summary>
    internal void Fill_Click(object sender, RoutedEventArgs e)
    {
        if (_tool is not { } tool || FillList.ItemsSource is not List<FillRow> rows)
            return;
        bool any = false;
        foreach (var row in rows.Where(r => !string.IsNullOrWhiteSpace(r.Text)))
        {
            if (!double.TryParse(row.Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double value) || value <= 0 || value > 1000)
            {
                Fail(T($"{row.Name}: write a number above 0."));
                return;
            }
            (tool, any) = (OperationFacts.With(tool, row.Size, _inch ? value * 25.4 : value), true);
        }
        if (!any)
        {
            Fail(T("Write at least one size."));
            return;
        }
        FillError.Visibility = Visibility.Collapsed;
        Filled?.Invoke(tool);
    }

    private void Fail(string why) => (FillError.Text, FillError.Visibility) = (why, Visibility.Visible);

    /// <summary>A name and its value; an assumed one says so.</summary>
    private sealed class FactRow
    {
        private static readonly Brush Plain = Frozen(0xF2, 0xF2, 0xF2), Amber = Frozen(0xFF, 0xC8, 0x57);

        public FactRow(Fact fact)
        {
            Name = fact.Name.Local;
            Value = fact.Assumed ? T($"{fact.Value} (assumed)") : fact.Value.Local;
            Colour = fact.Assumed ? Amber : Plain;
            Tip = fact.Assumed ? T("The program does not say it.") : null;
        }

        public FactRow(string name, string value) => (Name, Value, Colour) = (name, value, Plain);

        public string Name { get; }
        public string Value { get; }
        public Brush Colour { get; }
        public string? Tip { get; }

        private static SolidColorBrush Frozen(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }
    }

    private sealed class FillRow(ToolSize size, ToolDefinition tool, bool inch)
    {
        public ToolSize Size { get; } = size;

        public string Name { get; } = size switch
        {
            ToolSize.Shank => tool.Turning is { Inside: true } ? T("Bar (SH)") : T("Shank (SH)"),
            ToolSize.StickOut => T("Stands out (SO)"),
            _ => T("Flute length (FL)"),
        };

        public string Tip { get; } = size switch
        {
            ToolSize.Shank => T("The side of the square shank, or the diameter of the boring bar"),
            ToolSize.StickOut => T("How far the tool stands out of its holder"),
            _ => T("How long the cutting edges are"),
        } + (inch ? " (in)" : " (mm)");

        public string Text { get; set; } = "";
    }
}

/// <summary>A part of the setup: what is given and what is not.</summary>
/// <param name="Opens">What a click opens.</param>
internal sealed record SetupRow(string Name, string Note, bool Given, StepKind Opens)
{
    private static readonly Brush Good = Frozen(0x7B, 0xD8, 0x8F), Amber = Frozen(0xFF, 0xC8, 0x57);

    public string Icon => Given ? "✓" : "◇";

    public Brush Colour => Given ? Good : Amber;

    public string Tip => Given ? T("Click to change it") : T("Click to give it");

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
