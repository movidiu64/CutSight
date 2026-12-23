using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace CutSight.App;

/// <summary>Under the time bar: a piece for each operation, in its colour and as long as it takes, with a gap at each tool change.</summary>
internal sealed class OperationStrip : FrameworkElement
{
    private const double Gap = 1.5;
    private const double Narrowest = 1; // a tool change with hardly a move after it is still seen

    private List<((double Start, double End) Time, Brush Brush, bool Hidden)> _pieces = [];
    private Slider? _slider;

    /// <summary>Shows operations under a slider whose values are the seconds of the run. Those with a hidden path are dimmed.</summary>
    public void Show(IEnumerable<((double Start, double End) Time, Brush Brush, bool Hidden)> pieces, Slider slider)
    {
        _pieces = [.. pieces.Where(p => p.Time.End > p.Time.Start)];
        if (_slider is null)
        {
            _slider = slider;
            slider.Loaded += (_, _) => InvalidateVisual();
            slider.SizeChanged += (_, _) => InvalidateVisual(); // this one may be drawn before the slider has its new size
        }
        InvalidateVisual();
    }

    /// <summary>The part of a slider that its thumb moves along; null before it is shown.</summary>
    public static Track? TrackOf(Slider slider) => slider.Template?.FindName("PART_Track", slider) as Track;

    protected override void OnRender(DrawingContext context)
    {
        if (_slider is null || TrackOf(_slider) is not { ActualWidth: > 0 } track || !(_slider.Maximum > 0))
            return;
        // The value is where the middle of the thumb is: the ends are half a thumb inside the track.
        double thumb = track.Thumb?.ActualWidth ?? 0;
        double left = track.TranslatePoint(default, this).X + thumb / 2, width = track.ActualWidth - thumb;
        if (width <= 0)
            return;
        double X(double seconds) => left + width * Math.Clamp(seconds / _slider.Maximum, 0, 1);
        for (int i = 0; i < _pieces.Count; i++)
        {
            var (time, brush, hidden) = _pieces[i];
            double from = X(time.Start), to = X(time.End) - (i + 1 < _pieces.Count ? Gap : 0);
            context.PushOpacity(hidden ? 0.25 : 0.9);
            context.DrawRectangle(brush, null, new Rect(from, 0, Math.Max(to - from, Narrowest), ActualHeight));
            context.Pop();
        }
    }
}
