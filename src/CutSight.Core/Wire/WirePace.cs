using CutSight.Core.Toolpaths;

namespace CutSight.Core.Wire;

/// <summary>
/// How fast a wire program is played so that it can be followed. A wire takes hours where a mill takes minutes, and how
/// many depends on the part, so no single speed fits.
/// </summary>
public static class WirePace
{
    /// <summary>The slowest and the fastest that the simulation of a wire program goes.</summary>
    public const double Slowest = 1, Fastest = 10_000;

    /// <summary>What one pass takes on the screen, seconds.</summary>
    private const double PassSeconds = 5;

    /// <summary>In one second the wire crosses at most this share of the part: a long contour with many details takes longer.</summary>
    private const double PartPerSecond = 1.0 / 3;

    /// <summary>The speed that fits a wire program, as a multiple of real time.</summary>
    public static double SpeedFor(Toolpath toolpath, double totalSeconds)
    {
        var passes = WirePasses.Find(toolpath).SelectMany(s => s.Passes).Where(p => p.Kind != WirePassKind.Tab).ToList();
        double cut = WireGeometry.CutLength(toolpath);
        if (passes.Count == 0 || cut <= 0 || !(totalSeconds > 0) || !double.IsFinite(totalSeconds))
            return 100;
        double size = Math.Max(toolpath.Bounds.Size.X, toolpath.Bounds.Size.Y);
        double shown = Math.Min(passes.Average(p => p.Length) / PassSeconds, size * PartPerSecond); // mm in a second
        double speed = shown / (cut / totalSeconds);
        return double.IsFinite(speed) ? Math.Clamp(speed, Slowest, Fastest) : 100;
    }
}
