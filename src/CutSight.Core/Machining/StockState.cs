using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace CutSight.Core.Machining;

/// <summary>
/// A state of the stock along a program, to go on from later. It is kept in short pieces of rows, and those that are as they were in the state
/// before it, or the same all along (stock that nothing has cut), are kept only once: most programs change little from one state to the next.
/// </summary>
internal sealed class StockState
{
    private readonly Pieces<float> _height;
    private readonly Pieces<byte> _cutBy;
    private readonly Pieces<bool>? _outside, _kerf;
    private readonly Pieces<float>? _floor, _gapLow, _gapHigh, _besideLow, _besideHigh;
    private readonly Pieces<byte>? _wireBy;
    private readonly Pieces<ushort>? _openedBy;
    private readonly LayerGrid.Saved? _layers;
    private readonly bool _piecesOut;

    public StockState(in Heightmap.Content of, int columns, StockState? before)
    {
        _height = new(of.Height, columns, before?._height);
        _cutBy = new(of.CutBy, columns, before?._cutBy);
        _outside = Of(of.Outside, before?._outside);
        _kerf = Of(of.Kerf, before?._kerf);
        _floor = Of(of.Floor, before?._floor);
        _gapLow = Of(of.GapLow, before?._gapLow);
        _gapHigh = Of(of.GapHigh, before?._gapHigh);
        _besideLow = Of(of.BesideLow, before?._besideLow);
        _besideHigh = Of(of.BesideHigh, before?._besideHigh);
        _wireBy = Of(of.WireBy, before?._wireBy);
        _openedBy = Of(of.OpenedBy, before?._openedBy);
        _layers = of.Layers is null ? null : new(of.Layers, before?._layers);
        _piecesOut = of.PiecesOut;

        Pieces<T>? Of<T>(T[]? all, Pieces<T>? before) where T : unmanaged => all is null ? null : new(all, columns, before);
    }

    public Heightmap.Content Content => new(_height.Whole(), _cutBy.Whole(), _outside?.Whole(), _floor?.Whole(), _gapLow?.Whole(), _gapHigh?.Whole(),
        _besideLow?.Whole(), _besideHigh?.Whole(), _kerf?.Whole(), _wireBy?.Whole(), _openedBy?.Whole(), _layers?.Grid(), _piecesOut);

    /// <summary>The memory it takes beside another state, usually the one before it.</summary>
    public long BytesBeside(StockState? other) => _height.BytesBeside(other?._height) + _cutBy.BytesBeside(other?._cutBy)
        + (_outside?.BytesBeside(other?._outside) ?? 0) + (_kerf?.BytesBeside(other?._kerf) ?? 0) + (_floor?.BytesBeside(other?._floor) ?? 0)
        + (_gapLow?.BytesBeside(other?._gapLow) ?? 0) + (_gapHigh?.BytesBeside(other?._gapHigh) ?? 0)
        + (_besideLow?.BytesBeside(other?._besideLow) ?? 0) + (_besideHigh?.BytesBeside(other?._besideHigh) ?? 0) + (_wireBy?.BytesBeside(other?._wireBy) ?? 0)
        + (_openedBy?.BytesBeside(other?._openedBy) ?? 0) + (_layers?.BytesBeside(other?._layers) ?? 0);

    /// <summary>One value for each cell, row by row.</summary>
    private sealed class Pieces<T> where T : unmanaged
    {
        private const int Length = 256;

        private readonly T[][] _pieces;
        private readonly int _columns, _count;

        public Pieces(T[] all, int columns, Pieces<T>? before)
        {
            (_columns, _count) = (columns, all.Length);
            int across = (columns + Length - 1) / Length, rows = all.Length / columns;
            _pieces = new T[across * rows][];
            Parallel.For(0, Math.Min(rows, 16), part =>
            {
                T[]? same = null; // the last piece with one value all along
                for (int k = rows * part / Math.Min(rows, 16) * across; k < rows * (part + 1) / Math.Min(rows, 16) * across; k++)
                {
                    var now = Of(all, k, across);
                    if (before?._pieces[k] is { } old && Same(now, old))
                        _pieces[k] = old;
                    else if (same?.Length == now.Length && Same(now, same))
                        _pieces[k] = same;
                    else
                        _pieces[k] = IsEven(now) ? same = now.ToArray() : now.ToArray();
                }
            });
        }

        public T[] Whole()
        {
            var all = GC.AllocateUninitializedArray<T>(_count);
            int across = (_columns + Length - 1) / Length;
            for (int k = 0; k < _pieces.Length; k++)
                _pieces[k].CopyTo(Of(all, k, across));
            return all;
        }

        public long BytesBeside(Pieces<T>? other)
        {
            long bytes = 8L * _pieces.Length;
            T[]? last = null;
            for (int k = 0; k < _pieces.Length; k++)
            {
                if (ReferenceEquals(_pieces[k], other?._pieces[k]) || ReferenceEquals(_pieces[k], last))
                    continue;
                last = _pieces[k];
                bytes += 24 + (long)last.Length * Unsafe.SizeOf<T>();
            }
            return bytes;
        }

        private Span<T> Of(T[] all, int k, int across)
        {
            int start = k % across * Length;
            return all.AsSpan(k / across * _columns + start, Math.Min(Length, _columns - start));
        }

        // Bit by bit: what comes back is what was saved, whatever it is.
        private static bool Same(ReadOnlySpan<T> a, ReadOnlySpan<T> b) => MemoryMarshal.AsBytes(a).SequenceEqual(MemoryMarshal.AsBytes(b));

        private static bool IsEven(ReadOnlySpan<T> a) => Same(a[1..], a[..^1]);
    }
}
