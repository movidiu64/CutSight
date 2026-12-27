using System.Runtime.CompilerServices;

namespace CutSight.Core.Machining;

/// <summary>
/// The lists of layers of the columns that are not simply solid, row by row. They lie side by side in one array for each row: an array for
/// every column would leave hundreds of thousands of small ones, and cleaning those up stops everything for a tenth of a second. Different
/// rows may be changed at the same time.
/// </summary>
internal sealed class LayerGrid
{
    private sealed class Row
    {
        public readonly int[] Start;
        public readonly ushort[] Count; // 0: the column has no list
        public Layer[] Data;
        public int Used;

        public Row(int columns, int room = 64) => (Start, Count, Data) = (new int[columns], new ushort[columns], new Layer[room]);

        /// <summary>The same lists, without the room that was given up between them.</summary>
        public Row(Row other)
        {
            (Start, Count) = (new int[other.Start.Length], (ushort[])other.Count.Clone());
            Data = new Layer[other.Live + 64];
            for (int i = 0; i < Start.Length; i++)
            {
                if (Count[i] == 0)
                    continue;
                other.Data.AsSpan(other.Start[i], Count[i]).CopyTo(Data.AsSpan(Used));
                Start[i] = Used;
                Used += Count[i];
            }
        }

        public long Bytes => 64 + 6L * Start.Length + (long)Unsafe.SizeOf<Layer>() * Data.Length;

        public int Live
        {
            get
            {
                int live = 0;
                foreach (ushort count in Count)
                    live += count;
                return live;
            }
        }
    }

    // A row is replaced when it is shared with a copy, so copies are cheap.
    private readonly int _columns;
    private readonly Row?[] _rows;
    private readonly bool[] _own;

    public LayerGrid(int columns, int rows) => (_columns, _rows, _own) = (columns, new Row?[rows], new bool[rows]);

    private LayerGrid(LayerGrid other)
    {
        (_columns, _rows, _own) = (other._columns, (Row?[])other._rows.Clone(), new bool[other._rows.Length]);
        Array.Clear(other._own); // from now on both share them
    }

    public LayerGrid Clone() => new(this);

    /// <summary>The memory of the rows.</summary>
    public long Bytes => 9L * _rows.Length + _rows.Sum(row => row?.Bytes ?? 0);

    /// <summary>The lists as they are now, to be kept: in short pieces of rows, shared with an earlier state where nothing has changed.</summary>
    public sealed class Saved
    {
        private const int Length = 64; // columns

        /// <summary>The lists of some columns that lie side by side; none is changed once it is made.</summary>
        private sealed record Piece(ushort[] Count, Layer[] Data)
        {
            public long Bytes => 96 + 2L * Count.Length + (long)Unsafe.SizeOf<Layer>() * Data.Length;
        }

        private readonly int _columns, _across;
        private readonly Piece?[]?[] _rows;

        public Saved(LayerGrid grid, Saved? before)
        {
            (_columns, _across, _rows) = (grid._columns, (grid._columns + Length - 1) / Length, new Piece?[]?[grid._rows.Length]);
            Parallel.For(0, _rows.Length, j =>
            {
                if (grid._rows[j] is not { } row)
                    return;
                var pieces = new Piece?[_across];
                bool shared = before?._rows[j] is not null;
                for (int k = 0; k < _across; k++)
                {
                    pieces[k] = Of(row, k, before?._rows[j]?[k]);
                    shared &= ReferenceEquals(pieces[k], before?._rows[j]?[k]);
                }
                _rows[j] = shared ? before!._rows[j] : pieces;
            });
        }

        private Piece? Of(Row row, int k, Piece? before)
        {
            int from = k * Length, count = Math.Min(Length, _columns - from), all = 0;
            var counts = row.Count.AsSpan(from, count);
            foreach (ushort one in counts)
                all += one;
            if (all == 0)
                return null;
            if (before is not null && before.Data.Length == all && counts.SequenceEqual(before.Count))
            {
                int at = 0;
                bool same = true;
                for (int i = 0; same && i < count; at += counts[i++])
                    same = counts[i] == 0 || row.Data.AsSpan(row.Start[from + i], counts[i]).SequenceEqual(before.Data.AsSpan(at, counts[i]));
                if (same)
                    return before;
            }
            var data = new Layer[all];
            for (int i = 0, at = 0; i < count; at += counts[i++])
                row.Data.AsSpan(row.Start[from + i], counts[i]).CopyTo(data.AsSpan(at));
            return new Piece(counts.ToArray(), data);
        }

        public LayerGrid Grid()
        {
            var grid = new LayerGrid(_columns, _rows.Length);
            Parallel.For(0, _rows.Length, j =>
            {
                if (_rows[j] is not { } pieces)
                    return;
                var row = new Row(_columns, pieces.Sum(p => p?.Data.Length ?? 0) + 64);
                for (int k = 0; k < _across; k++)
                {
                    if (pieces[k] is not { } piece)
                        continue;
                    piece.Data.CopyTo(row.Data.AsSpan(row.Used));
                    for (int i = 0; i < piece.Count.Length; i++)
                    {
                        (row.Start[k * Length + i], row.Count[k * Length + i]) = (row.Used, piece.Count[i]);
                        row.Used += piece.Count[i];
                    }
                }
                (grid._rows[j], grid._own[j]) = (row, true);
            });
            return grid;
        }

        /// <summary>The memory it takes beside another one.</summary>
        public long BytesBeside(Saved? other)
        {
            long bytes = 8L * _rows.Length;
            for (int j = 0; j < _rows.Length; j++)
            {
                if (_rows[j] is not { } pieces || ReferenceEquals(pieces, other?._rows[j]))
                    continue;
                bytes += 24 + 8L * pieces.Length;
                for (int k = 0; k < pieces.Length; k++)
                {
                    if (pieces[k] is { } piece && !ReferenceEquals(piece, other?._rows[j]?[k]))
                        bytes += piece.Bytes;
                }
            }
            return bytes;
        }
    }

    /// <summary>The layers of a column from the bottom up, only good until its row is changed; empty when it has no list.</summary>
    public ReadOnlySpan<Layer> this[int column] => _rows[column / _columns] is { } row && column % _columns is var i && row.Count[i] > 0 ? row.Data.AsSpan(row.Start[i], row.Count[i]) : default;

    public bool IsSame(LayerGrid? other, int column) =>
        (other is not null && ReferenceEquals(_rows[column / _columns], other._rows[column / _columns])) || this[column].SequenceEqual(other is null ? default : other[column]);

    /// <summary>Gives a column these layers; none take its list away.</summary>
    public void Set(int column, ReadOnlySpan<Layer> layers)
    {
        int j = column / _columns, i = column % _columns;
        if (_rows[j] is not { } row)
        {
            if (layers.IsEmpty)
                return;
            (_rows[j], _own[j]) = (row = new Row(_columns), true);
        }
        else if (!_own[j])
        {
            (_rows[j], _own[j]) = (row = new Row(row), true);
        }
        if (layers.Length > row.Count[i])
        {
            if (row.Used + layers.Length > row.Data.Length)
            {
                int live = row.Live;
                if (live < row.Used / 2)
                    _rows[j] = row = new Row(row);
                if (row.Used + layers.Length > row.Data.Length)
                    Array.Resize(ref row.Data, 2 * row.Data.Length + layers.Length);
            }
            row.Start[i] = row.Used;
            row.Used += layers.Length;
        }
        layers.CopyTo(row.Data.AsSpan(row.Start[i]));
        row.Count[i] = (ushort)layers.Length;
    }

    /// <summary>Some rows as they are now, to be put back with <see cref="PutBack"/>.</summary>
    public object Keep(int first, int count)
    {
        Array.Clear(_own, first, count);
        return _rows.AsSpan(first, count).ToArray();
    }

    public void PutBack(object kept, int first)
    {
        var rows = (Row?[])kept;
        rows.CopyTo(_rows, first);
        Array.Clear(_own, first, rows.Length);
    }
}
