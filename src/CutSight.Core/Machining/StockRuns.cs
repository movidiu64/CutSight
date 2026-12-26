namespace CutSight.Core.Machining;

/// <summary>
/// The last run of the stock of each program that was open, so that going back to one shows its stock at once. The one in front keeps the
/// states along its way, for its next edit; of the others only the end is kept, which takes little memory.
/// </summary>
public sealed class StockRuns
{
    private const int Most = 8;

    private readonly List<(string File, StockRun Run)> _runs = []; // the one in front is last

    /// <summary>What <see cref="MaterialSimulation.Run"/> may start from for this program; it finds out itself how much of it still holds.</summary>
    public StockRun? For(string file) => _runs.Find(r => r.File == file).Run;

    public void Keep(string file, StockRun run)
    {
        _runs.RemoveAll(r => r.File == file);
        if (_runs.Count > 0)
            _runs[^1] = _runs[^1] with { Run = _runs[^1].Run.OnlyItsEnd() };
        _runs.Add((file, run));
        if (_runs.Count > Most)
            _runs.RemoveAt(0);
    }
}
