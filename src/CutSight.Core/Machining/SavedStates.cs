namespace CutSight.Core.Machining;

/// <summary>How many states of the stock are kept along a program: as many as their memory allows, evenly spread.</summary>
internal static class SavedStates
{
    /// <summary>Memory for the states along one run.</summary>
    public const long Most = 96L * 1024 * 1024;

    /// <summary>What they take together: a state shares with the one before it what was not cut in between.</summary>
    public static long Bytes(IEnumerable<StockState> states)
    {
        long bytes = 0;
        StockState? before = null;
        foreach (var state in states)
        {
            bytes += state.BytesBeside(before);
            before = state;
        }
        return bytes;
    }

    /// <summary>
    /// Too much, when a grid grew by its layers: every other state goes, and from now on they are saved half as often. The first stays.
    /// </summary>
    /// <returns>Whether some went.</returns>
    public static bool Thin<T>(IDictionary<int, T> saved, Func<T, StockState> state, ref int every)
    {
        bool went = false;
        while (saved.Count > 2 && Bytes(saved.Values.Select(state)) > Most)
        {
            foreach (int at in saved.Keys.Where((_, i) => i % 2 == 1).ToList())
                saved.Remove(at);
            every *= 2;
            went = true;
        }
        return went;
    }
}
