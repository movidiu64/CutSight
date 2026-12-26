using Avalonia.Media.Immutable;

namespace CutSight.Desktop;

/// <summary>
/// The bar of the time slider, behind its handle: a piece for each operation, in its colour and as long as it takes,
/// with a gap at each tool change. What has been run is bright, what is still to come is dim.
/// </summary>
internal sealed class OperationStrip : Control
{
    private const double Gap = 2;
    private const double Narrowest = 2; // an operation with hardly a move is still seen
    private const double NarrowestMark = 3;
    private const double Coming = 0.38;

    private static readonly IBrush Empty = Frozen(Color.FromRgb(0x4A, 0x51, 0x5E));
    private static readonly IBrush HiddenPath = Frozen(Color.FromRgb(0x8A, 0x91, 0x9C));

    private List<((double Start, double End) Time, IBrush Brush, bool Hidden)> _pieces = [];
    private List<((double Start, double End) Time, IBrush Brush)> _marks = [];
    private Slider? _slider;

    /// <summary>Shows operations on a slider whose values are the seconds of the run. Those with a hidden path are grey.</summary>
    public void Show(IEnumerable<((double Start, double End) Time, IBrush Brush, bool Hidden)> pieces, Slider slider)
    {
        _pieces = [.. pieces.Where(p => p.Time.End > p.Time.Start)];
        if (_slider is null)
        {
            _slider = slider;
            slider.Loaded += (_, _) => InvalidateVisual();
            slider.SizeChanged += (_, _) => InvalidateVisual(); // this one may be drawn before the slider has its new size
            slider.ValueChanged += (_, _) => InvalidateVisual();
        }
        InvalidateVisual();
    }

    /// <summary>Marks over the operations: where the tool hits something, in seconds of the run.</summary>
    public void Mark(IEnumerable<((double Start, double End) Time, IBrush Brush)> marks)
    {
        _marks = [.. marks];
        InvalidateVisual();
    }

    /// <summary>The part of a slider that its thumb moves along; null before it is shown.</summary>
    public static Track? TrackOf(Slider slider) => slider.GetVisualDescendants().OfType<Track>().FirstOrDefault();

    public override void Render(DrawingContext context)
    {
        if (_slider is null || TrackOf(_slider) is not { Bounds.Width: > 0 } track || !(_slider.Maximum > 0))
            return;
        // The value is where the middle of the thumb is: the ends are half a thumb inside the track.
        double thumb = track.Thumb?.Bounds.Width ?? 0;
        double left = (track.TranslatePoint(default, this)?.X ?? 0) + thumb / 2, width = track.Bounds.Width - thumb;
        if (width <= 0)
            return;
        double X(double seconds) => left + width * Math.Clamp(seconds / _slider.Maximum, 0, 1);
        double now = X(_slider.Value);

        var whole = new Rect(left, 0, width, Bounds.Height);
        using var clip = context.PushClip(new RoundedRect(whole, 3));
        if (_pieces.Count == 0)
        {
            context.DrawRectangle(Empty, null, whole);
        }
        for (int i = 0; i < _pieces.Count; i++)
        {
            var (time, colour, hidden) = _pieces[i];
            var brush = hidden ? HiddenPath : colour;
            double from = X(time.Start), to = Math.Max(X(time.End) - (i + 1 < _pieces.Count ? Gap : 0), from + Narrowest);
            Piece(from, Math.Min(to, now), brush, 1);
            Piece(Math.Max(from, now), to, brush, Coming);
        }
        foreach (var (time, brush) in _marks)
        {
            double from = X(time.Start), to = X(time.End), middle = (from + to) / 2;
            from = Math.Min(from, middle - NarrowestMark / 2);
            context.DrawRectangle(brush, null, new Rect(from, 0, Math.Max(to, middle + NarrowestMark / 2) - from, Bounds.Height));
        }

        void Piece(double from, double to, IBrush brush, double opacity)
        {
            if (to <= from)
                return;
            using var dim = context.PushOpacity(opacity);
            context.DrawRectangle(brush, null, new Rect(from, 0, to - from, Bounds.Height));
        }
    }

    private static ImmutableSolidColorBrush Frozen(Color colour) => new(colour);
}
