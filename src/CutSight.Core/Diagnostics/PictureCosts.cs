using System.Globalization;

namespace CutSight.Core.Diagnostics;

/// <summary>What the pictures of one run of the simulation cost, in milliseconds.</summary>
public sealed class PictureCosts
{
    private const double Slow = 100;

    private int _count, _slow;
    private double _all, _card, _longest;

    /// <param name="all">The whole drawing.</param>
    /// <param name="card">Of it, waiting for the graphics card to be done.</param>
    public void Add(double all, double card)
    {
        _count++;
        _all += all;
        _card += card;
        _longest = Math.Max(_longest, all);
        if (all > Slow)
            _slow++;
    }

    public void Clear() => (_count, _slow, _all, _card, _longest) = (0, 0, 0, 0, 0);

    /// <param name="seconds">How long it ran.</param>
    public string Describe(double seconds) => _count == 0 ? "no pictures" : string.Create(CultureInfo.InvariantCulture,
        $"{_count} pictures, {_count / Math.Max(seconds, 0.001):0.0} in a second, {_all / _count:0.0} ms each ({_card / _count:0.0} ms the graphics card), the longest {_longest:0} ms, {_slow} over {Slow:0} ms");
}
