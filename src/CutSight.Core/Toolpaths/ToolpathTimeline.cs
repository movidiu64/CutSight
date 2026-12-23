using CutSight.Core.Geometry;

namespace CutSight.Core.Toolpaths;

/// <summary>Where the tool is at a moment of the run.</summary>
/// <param name="MoveIndex">Index in <see cref="Toolpath.Moves"/>; -1 before the first move.</param>
/// <param name="Fraction">How far along that move, 0 to 1.</param>
/// <param name="Swing">Once the move is done: how far a leaning wire has swung round the corners that are only on the other face, 0 to 1 (<see cref="Toolpath.Swings"/>).</param>
public readonly record struct TimelinePosition(int MoveIndex, double Fraction, Vec3 Position, double Swing = 1)
{
    /// <summary>The move is done, with the swing after it.</summary>
    public bool IsDone => Fraction >= 1 && Swing >= 1;
}

/// <summary>
/// The run of a toolpath over time, without acceleration: feed moves at their F, rapids at the
/// rapid rate. Used to animate the tool.
/// </summary>
public sealed class ToolpathTimeline
{
    /// <summary>Feed used for a feed move without F, so that it still takes some time.</summary>
    public const double FallbackFeed = 1000;

    private readonly Toolpath _toolpath;
    private readonly double[] _start;

    public ToolpathTimeline(Toolpath toolpath, double rapidFeedRate = 10_000)
    {
        _toolpath = toolpath;
        _start = new double[toolpath.Moves.Count + 1];
        double t = toolpath.PauseBefore(0);
        for (int i = 0; i < toolpath.Moves.Count; i++)
        {
            _start[i] = t;
            var m = toolpath.Moves[i];
            double rate = m.IsRapid ? (m.RapidSpeed > 0 ? m.RapidSpeed : rapidFeedRate) : m.Feed > 0 ? m.Feed : FallbackFeed;
            t += Math.Max((m.Length + toolpath.SwingLength(i)) / Math.Max(rate, 1e-9) * 60, 1e-6) + toolpath.PauseBefore(i + 1);
        }
        _start[^1] = t;
    }

    public double TotalSeconds => _start[^1];

    /// <summary>Include elapsed days in the hour field for long jobs.</summary>
    public static string FormatDuration(TimeSpan time) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{time.Ticks / TimeSpan.TicksPerHour:00}:{time.Minutes:00}:{time.Seconds:00}");

    public int MoveCount => _toolpath.Moves.Count;

    /// <summary>Seconds from the program start to the start of a move.</summary>
    public double StartOf(int moveIndex) => _start[Math.Clamp(moveIndex, 0, _start.Length - 1)];

    /// <summary>When an operation runs, in seconds from the program start; the first one has the waiting before its first move too.</summary>
    public (double Start, double End) SpanOf(Operation operation)
    {
        if (operation.FirstMove < 0)
            return default;
        double end = StartOf(operation.LastMove + 1);
        return (operation.FirstMove == 0 ? 0 : Math.Min(StartOf(operation.FirstMove), end), end);
    }

    /// <summary>The operation that runs at a moment; null when there are none.</summary>
    public Operation? OperationAt(double seconds)
    {
        Operation? at = null;
        foreach (var operation in _toolpath.Operations)
        {
            if (operation.FirstMove >= 0 && (at is null || SpanOf(operation).Start <= seconds))
                at = operation;
        }
        return at;
    }

    public TimelinePosition Locate(double seconds)
    {
        var moves = _toolpath.Moves;
        if (moves.Count == 0)
            return new TimelinePosition(-1, 0, Vec3.Zero);
        if (seconds <= 0)
            return new TimelinePosition(0, 0, moves[0].Start);
        if (seconds >= TotalSeconds)
            return new TimelinePosition(moves.Count - 1, 1, moves[^1].End);

        // Last move that starts at or before this time.
        int lo = 0, hi = moves.Count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (_start[mid] <= seconds) lo = mid;
            else hi = mid - 1;
        }

        // During a dwell the tool stays at the end of the move, without slowing its feed.
        double duration = _start[lo + 1] - _start[lo] - _toolpath.PauseBefore(lo + 1);
        double part = duration > 0 ? Math.Clamp((seconds - _start[lo]) / duration, 0, 1) : 1;
        double length = moves[lo].Length, swing = _toolpath.SwingLength(lo);
        if (swing <= 0)
            return new TimelinePosition(lo, part, PointAt(moves[lo], part));
        // First the move, then the wire swings round while this end of it stands.
        double run = length / (length + swing);
        double fraction = part < run ? part / run : 1;
        return new TimelinePosition(lo, fraction, PointAt(moves[lo], fraction), part < run ? 0 : (part - run) / (1 - run));
    }

    public static Vec3 PointAt(Move move, double fraction) =>
        move.IsArc ? ArcMath.PointAt(move, fraction) : Vec3.Lerp(move.Start, move.End, fraction);
}
