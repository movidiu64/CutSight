using System.Buffers.Binary;
using System.Security.Cryptography;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Machining;

/// <summary>What <see cref="MaterialSimulation.Run"/> may start from: the run of the program before an edit, or the end of one that was in front before.</summary>
public abstract class EarlierRun
{
    private protected EarlierRun(StockBox stock, int cells, IReadOnlyList<Collision> collisions, IReadOnlyList<(int Move, bool IfEachAxis)> hitMoves, bool[] cuts,
        SortedList<int, (StockState State, int Collisions)> saved) =>
        (Stock, Cells, AllCollisions, HitMoves, Cuts, Saved) = (stock, cells, collisions, hitMoves, cuts, saved);

    internal StockBox Stock { get; }
    internal int Cells { get; }

    /// <summary>On the straight line and the other way, in the order of the program: a saved state counts them so.</summary>
    internal IReadOnlyList<Collision> AllCollisions { get; }

    /// <summary>Every move that ran into material, in order; <see cref="AllCollisions"/> has one for each line and kind.</summary>
    internal IReadOnlyList<(int Move, bool IfEachAxis)> HitMoves { get; }

    /// <summary>Which of <see cref="Toolpath.Moves"/> took material away.</summary>
    internal bool[] Cuts { get; }

    /// <summary>The stock before some of the moves, by their index, and at the end.</summary>
    internal SortedList<int, (StockState State, int Collisions)> Saved { get; }

    /// <summary>How many moves from the first on cut the same in this program, with rapids that go the same way.</summary>
    internal abstract int SameMoves(Toolpath toolpath, byte[] operations);

    /// <summary>What it takes in memory, about, without the program itself where it has one.</summary>
    internal virtual long Bytes => SavedStates.Bytes(Saved.Values.Select(s => s.State)) + Cuts.Length + 16L * HitMoves.Count + 48L * AllCollisions.Count;
}

/// <summary>
/// The end of a run, for a program that is not in front. It does not hold the program: the moves of a long one take many times the memory of
/// its stock. What they cut is known again by a print of them.
/// </summary>
internal sealed class FinishedRun : EarlierRun
{
    private readonly RapidShape _rapids;
    private readonly Vec3 _rapidSpeeds;
    private readonly int _moves;
    private readonly byte[] _print;
    private readonly List<ToolDefinition> _tools;

    /// <summary>The run must have come to its end: <see cref="EarlierRun.Saved"/> is not empty.</summary>
    public FinishedRun(StockRun run) : base(run.Stock, run.Cells, run.AllCollisions, run.HitMoves, run.Cuts, new() { [run.Saved.Keys[^1]] = run.Saved.Values[^1] })
    {
        (_rapids, _rapidSpeeds, _moves) = (run.Toolpath.Rapids, run.Toolpath.RapidSpeeds, run.Toolpath.Moves.Count);
        (_print, _tools) = Print(run.Toolpath, run.Operations, _moves);
    }

    /// <summary>All or none: only the end was kept, so nothing else is of use.</summary>
    internal override int SameMoves(Toolpath toolpath, byte[] operations)
    {
        if (toolpath.Moves.Count < _moves || toolpath.Rapids != _rapids || toolpath.RapidSpeeds != _rapidSpeeds)
            return 0;
        var (print, tools) = Print(toolpath, operations, _moves);
        return print.AsSpan().SequenceEqual(_print) && tools.SequenceEqual(_tools) ? _moves : 0;
    }

    /// <summary>
    /// The first moves in a few bytes, by all that <see cref="MaterialSimulation.FirstDifference"/> looks at, and the tools in the order they come.
    /// Long enough (SHA-256) that two programs that cut differently never have the same one.
    /// </summary>
    private static (byte[] Print, List<ToolDefinition> Tools) Print(Toolpath toolpath, byte[] operations, int count)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[16 * 1024];
        int used = 0;
        var tools = new List<ToolDefinition>();
        ToolDefinition? last = null;
        int number = -1;

        bool leans = toolpath.TaperPath is not null;
        Whole(leans ? 1 : 0);
        if (leans)
        {
            Number(toolpath.Wire?.TableToProgram ?? double.NaN);
            Number(toolpath.Wire?.TableToNext ?? double.NaN);
        }
        for (int i = 0; i < count; i++)
        {
            var move = toolpath.Moves[i];
            var tool = toolpath.ToolFor(move);
            if (!ReferenceEquals(tool, last))
            {
                number = tools.IndexOf(tool);
                if (number < 0)
                {
                    number = tools.Count;
                    tools.Add(tool);
                }
                last = tool;
            }
            Whole(number);
            Whole((int)move.Kind | (move.NotCutting ? 0x100 : 0) | (move.Frame is not null ? 0x200 : 0) | operations[i] << 16);
            Point(move.Start);
            Point(move.End);
            Number(move.Taper);
            if (move.IsArc)
            {
                Whole((int)move.Plane);
                Point(move.Center);
            }
            if (move.Frame is { } frame)
            {
                Point(frame.X);
                Point(frame.Y);
                Point(frame.Z);
            }
            if (!leans)
                continue;
            foreach (var other in toolpath.OtherMoves(i))
            {
                Whole((int)other.Kind);
                Point(other.Start);
                Point(other.End);
                Point(other.Center);
            }
            Whole(-1); // the end of them
        }
        hash.AppendData(buffer, 0, used);
        return (hash.GetHashAndReset(), tools);

        void Point(Vec3 p)
        {
            Number(p.X);
            Number(p.Y);
            Number(p.Z);
        }

        void Number(double value)
        {
            BinaryPrimitives.WriteDoubleLittleEndian(Next(sizeof(double)), value);
        }

        void Whole(int value)
        {
            BinaryPrimitives.WriteInt32LittleEndian(Next(sizeof(int)), value);
        }

        Span<byte> Next(int size)
        {
            if (used + size > buffer.Length)
            {
                hash.AppendData(buffer, 0, used);
                used = 0;
            }
            used += size;
            return buffer.AsSpan(used - size, size);
        }
    }
}
