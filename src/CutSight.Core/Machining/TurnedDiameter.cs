namespace CutSight.Core.Machining;

/// <summary>A cylinder of a turned part, to be measured with a caliper or a gauge.</summary>
/// <param name="From">Z of its end nearer to the chuck.</param>
/// <param name="To">Z of its other end.</param>
/// <param name="Inside">A bore, not an outside diameter.</param>
/// <param name="By">The move that cut most of it.</param>
public readonly record struct TurnedDiameter(double Diameter, double From, double To, bool Inside, int By)
{
    public double Length => To - From;

    /// <summary>
    /// The diameters that a program has cut, from the free end to the chuck, the outside ones first. What the blank already had is left out,
    /// and so are places shorter than <paramref name="shortest"/>, such as the crests of a thread.
    /// </summary>
    public static IReadOnlyList<TurnedDiameter> Find(TurnedStock stock, double shortest = 1)
    {
        var found = new List<TurnedDiameter>();
        // One cylinder can be cut by many moves.
        foreach (var face in new TurnedSurface(stock).Faces.Where(f => Math.Abs(f.From.R - f.To.R) < 1e-3 && f.From.R > 1e-3).OrderBy(f => Math.Min(f.From.Z, f.To.Z)))
        {
            var next = new TurnedDiameter(2 * face.From.R, Math.Min(face.From.Z, face.To.Z), Math.Max(face.From.Z, face.To.Z), face.Out.R < 0, face.By);
            int at = found.FindLastIndex(d => d.Inside == next.Inside && Math.Abs(d.Diameter - next.Diameter) < 2e-3 && Math.Abs(d.To - next.From) < 1.5 * stock.Step);
            if (at < 0)
                found.Add(next);
            else
                found[at] = found[at] with { To = next.To, By = next.Length > found[at].Length ? next.By : found[at].By };
        }
        return [.. found.Where(d => d.By >= 0 && d.Length >= shortest).OrderBy(d => d.Inside).ThenByDescending(d => d.To)];
    }
}
