namespace CutSight.Core.Machining;

/// <summary>
/// The last run of the stock of each program that was open, so that going back to one shows its stock at once. The one in front keeps the
/// states along its way, for its next edit; of the others only the end is kept, without the program, of as many as fit the memory for them.
/// </summary>
public sealed class StockRuns
{
    private const int Most = 8;

    /// <summary>Memory for the programs that are not in front.</summary>
    internal const long MostBytes = 192L * 1024 * 1024;

    private readonly List<(string File, EarlierRun Run)> _runs = []; // the newest is last

    /// <summary>What <see cref="MaterialSimulation.Run"/> may start from for this program; it finds out itself how much of it still holds.</summary>
    public EarlierRun? For(string file) => _runs.Find(r => r.File == file).Run;

    /// <summary>What all of them take in memory, about.</summary>
    public long Bytes => _runs.Sum(r => r.Run.Bytes);

    public void Keep(string file, StockRun run)
    {
        Forget(file);
        SetAside(file);
        _runs.Add((file, run));
    }

    /// <summary>Another program comes in front: the others keep only their end, the oldest nothing.</summary>
    public void SetAside(string front)
    {
        long bytes = 0;
        int count = 1;
        for (int i = _runs.Count - 1; i >= 0; i--)
        {
            if (_runs[i].File == front)
                continue;
            var run = _runs[i].Run is StockRun { Saved.Count: > 0 } whole ? new FinishedRun(whole) : _runs[i].Run;
            bytes += run.Bytes;
            if (bytes > MostBytes || ++count > Most)
                _runs.RemoveAt(i);
            else
                _runs[i] = (_runs[i].File, run);
        }
    }

    /// <summary>The program is closed.</summary>
    public void Forget(string file) => _runs.RemoveAll(r => r.File == file);
}
