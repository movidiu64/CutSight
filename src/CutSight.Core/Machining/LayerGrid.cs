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

        public Row(int columns) => (Start, Count, Data) = (new int[columns], new ushort[columns], new Layer[columns]);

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

    /// <summary>The memory of the rows, without those that another grid has as well (a copy shares them until they are changed).</summary>
    public long BytesBeside(LayerGrid? other)
    {
        long bytes = 9L * _rows.Length;
        for (int j = 0; j < _rows.Length; j++)
        {
            if (_rows[j] is { } row && !ReferenceEquals(row, other?._rows[j]))
                bytes += row.Bytes;
        }
        return bytes;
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
