using System.Buffers;

namespace CutSight.Core.Machining;

/// <summary>
/// Arrays for the surface of the stock, used again from one picture to the next. The pool that .NET shares would hold on to them for as long as the
/// program runs; this one is given up when nothing plays.
/// </summary>
public static class SpareArrays<T>
{
    private const int Longest = 1 << 18;

    private static ArrayPool<T> _pool = Create();

    private static ArrayPool<T> Create() => ArrayPool<T>.Create(Longest, 8 * Environment.ProcessorCount);

    public static T[] Rent(int length) => length == 0 ? [] : _pool.Rent(length);

    public static void Return(T[] array)
    {
        if (array.Length > 0)
            _pool.Return(array);
    }

    public static void Forget() => _pool = Create();
}
