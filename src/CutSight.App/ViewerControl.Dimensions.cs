using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CutSight.Core.Measure;
using CutSight.Core.Toolpaths;
using OpenTK.Mathematics;

namespace CutSight.App;

/// <summary>
/// Dimensions kept in the view: several at once, listed on the Measure page, each with a nominal size and tolerance
/// if one is typed, and the deviation from it. They stay when measuring is turned off.
/// </summary>
public partial class ViewerControl
{
    private readonly List<KeptDimension> _kept = [];

    private static readonly Brush KeptBrush = Frozen(Color.FromRgb(167, 213, 255));
    private static readonly Brush GoodBrush = Frozen(Color.FromRgb(129, 199, 132));
    private static readonly Brush BadBrush = Frozen(Color.FromRgb(255, 107, 107));
    private static readonly Brush OutdatedBrush = Frozen(Color.FromRgb(150, 155, 165));

    /// <summary>The buttons that keep a dimension of the measurement just made.</summary>
    private void UpdateKeepChoices()
    {
        var choices = _measured is null ? [] : KeptDimension.Choices(_measured);
        KeepPanel.Visibility = choices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        KeepChoices.ItemsSource = choices.Select(c => new { Choice = c, Text = $"{c.Name.Local}  {ValueText(c.Dimension)}" }).ToList();
    }

    private void Keep_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: DimensionChoice choice })
            return;
        if (!_kept.Exists(d => d.Name == choice.Name && d.Dimension == choice.Dimension))
        {
            _kept.Add(new KeptDimension(choice.Name, choice.Dimension, _toolpath) 
            {
                Picks = MeasuringProgram ? [.. _picks] : [],
                Moment = !MeasuringProgram && _simActive && _simTime < _timeline.TotalSeconds - 1e-6 ? ClockText(_simTime) : null,
            });
        }
        ClearMeasure(); // ready for the next one
        KeptChanged();
        ViewHost.Focus();
    }

    private void KeptChanged()
    {
        KeptPanel.Visibility = _kept.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        KeptHeader.Text = T($"Kept in the view ({_kept.Count})");
        KeptList.ItemsSource = _kept.Select((d, i) => new KeptRow(d)
        {
            Title = $"{i + 1}  {d.Title.Local}",
            Value = ValueText(d.Dimension),
            NominalText = d.Nominal?.Text ?? "",
            Deviation = d.Outdated ? T("before the change") : DeviationText(d),
            Brush = BrushOf(d),
            ToolTip = d.Outdated ? T("The program changed since, and this dimension could not be measured again.")
                : d.Picks.Count > 0 ? T("Click: go to the line it was measured on. It follows the changes of the program.") : T("Measured on the stock"),
        }).ToList();
        View.InvalidateVisual();
    }

    /// <summary>The program was read again: its dimensions are taken from it as it is now.</summary>
    private void FollowKept(bool newFile)
    {
        if (_kept.Count == 0)
            return;
        if (newFile)
        {
            _kept.Clear();
        }
        else
        {
            for (int i = 0; i < _kept.Count; i++)
                _kept[i] = _kept[i].After(_toolpath);
        }
        KeptChanged();
    }

    private string ValueText(Dimension d) => d.IsAngle ? Angle(d.Value) : L(d.Value);

    private string DeviationText(KeptDimension d)
    {
        if (d.Nominal is not { } nominal)
            return "";
        double off = nominal.Deviation(d.Value);
        // What is shown as zero has no sign.
        string text = d.Dimension.IsAngle ? Angle(Math.Abs(off)) : L(Math.Abs(off));
        bool zero = !text.Any(c => c is >= '1' and <= '9');
        return (zero ? "" : off > 0 ? "+" : "−") + text + (nominal.Accepts(d.Value) switch { true => "  ✓", false => "  ✗", _ => "" });
    }

    private static Brush BrushOf(KeptDimension d) => d.Outdated ? OutdatedBrush
        : d.Nominal?.Accepts(d.Value) switch { true => GoodBrush, false => BadBrush, _ => KeptBrush };

    private void DrawKept(Matrix4 vp, float w, float h)
    {
        if (KeptEye.IsChecked == false)
            return;
        for (int i = 0; i < _kept.Count; i++)
        {
            string deviation = _kept[i].Outdated ? "" : DeviationText(_kept[i]);
            DrawDimension(_kept[i].Dimension, vp, w, h, BrushOf(_kept[i]), $"{i + 1}: ", deviation.Length == 0 ? "" : $"  ({deviation})");
        }
    }

    private void SetNominal(TextBox box)
    {
        if (box.DataContext is not KeptRow row || _kept.IndexOf(row.Kept) is not (>= 0 and int index) || box.Text == row.NominalText)
            return;
        Nominal? nominal = null;
        if (!string.IsNullOrWhiteSpace(box.Text))
        {
            nominal = Nominal.Parse(box.Text, _toolpath.InchUnits && !row.Kept.Dimension.IsAngle ? 25.4 : 1);
            if (nominal is null)
            {
                box.BorderBrush = BadBrush;
                MeasureNote.Text = T("Nominal not understood. Write it as 30, 30 ±0.02, 30 +0.02 -0.01 or 30 H7 (H, h and JS, grades 5 to 11).");
                return;
            }
        }
        _kept[index] = row.Kept with { Nominal = nominal };
        KeptChanged();
    }

    // Later: the click that takes the focus away may be on a button of the list, which is made anew here.
    private void Nominal_LostFocus(object sender, RoutedEventArgs e) =>
        Dispatcher.BeginInvoke(() => SetNominal((TextBox)sender), System.Windows.Threading.DispatcherPriority.Background);

    private void Nominal_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
            ((TextBox)sender).Text = (((TextBox)sender).DataContext as KeptRow)?.NominalText ?? "";
        if (e.Key is not (Key.Enter or Key.Escape))
            return;
        e.Handled = true;
        SetNominal((TextBox)sender);
        ViewHost.Focus();
    }

    private void Kept_Click(object sender, MouseButtonEventArgs e)
    {
        if (_parseCancel is not null || sender is not FrameworkElement { DataContext: KeptRow { Kept: { Outdated: false, Picks: [var pick, ..] } } })
            return;
        HighlightLine(pick.Move.Line, fromEditor: false);
        ViewHost.Focus();
    }

    private void KeptRemove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: KeptRow row })
            _kept.Remove(row.Kept);
        KeptChanged();
        ViewHost.Focus();
    }

    private void KeptClear_Click(object sender, RoutedEventArgs e)
    {
        _kept.Clear();
        KeptChanged();
        ViewHost.Focus();
    }

    private void KeptEye_Click(object sender, RoutedEventArgs e)
    {
        View.InvalidateVisual();
        ViewHost.Focus();
    }

    /// <summary>The kept dimensions as a table, for the clipboard.</summary>
    private string KeptText() => string.Join(Environment.NewLine, _kept.Select((d, i) => string.Format(CultureInfo.InvariantCulture,
        "{0,-24}{1,12}  {2,-18}{3}", $"{i + 1}  {d.Title.Local}", ValueText(d.Dimension), d.Nominal?.Text ?? "", d.Outdated ? T("before the change") : DeviationText(d)).TrimEnd()));
}

/// <summary>A row of the kept dimensions.</summary>
public sealed record KeptRow(KeptDimension Kept)
{
    public string Title { get; init; } = "";
    public string Value { get; init; } = "";
    public string NominalText { get; init; } = "";
    public string Deviation { get; init; } = "";
    public Brush? Brush { get; init; }
    public string ToolTip { get; init; } = "";
}
