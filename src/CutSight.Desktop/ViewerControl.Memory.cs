using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace CutSight.Desktop;

/// <summary>
/// The memory of the simulation. A fine stock and its states along the program take hundreds of megabytes; what is done with is let go when another
/// program comes in front, and given back to Windows when nothing moves: .NET by itself would keep it as long as the computer has enough.
/// </summary>
public partial class ViewerControl
{
    private static readonly TimeSpan BeforeTidying = TimeSpan.FromSeconds(4);

    private DispatcherTimer? _tidying;
    private string? _stockOf; // the program the stock in front is of

    /// <summary>How a program is known to <see cref="_stockRuns"/>.</summary>
    private static string StockKey(string? path) => path is null ? "" : ControlChoice.Key(path);

    /// <summary>Another program is in front than the one the stock was cut for: its states are of no use any more.</summary>
    private void LeaveStockOfOthers()
    {
        string file = StockKey(_path);
        if (file == _stockOf)
            return;
        _stockOf = file;
        (_previousMaterial, _lastStockRun) = (null, null);
        _stockRuns.SetAside(file);
        TidyMemory();
    }

    /// <summary>Its tab is closed.</summary>
    private void ForgetProgram(string? path)
    {
        if (path is null)
            return; // a text without a file, of which there may be others
        _stockRuns.Forget(StockKey(path));
        TidyMemory();
    }

    /// <summary>Soon, once nothing has happened for a moment: it stops everything for a few tenths of a second.</summary>
    private void TidyMemory()
    {
        if (_settings.Temporary)
            return;
        if (_tidying is null)
        {
            _tidying = new DispatcherTimer { Interval = BeforeTidying };
            _tidying.Tick += (_, _) =>
            {
                if (_playing || _dragButton is not null)
                    return; // at the next tick
                _tidying.Stop();
                Rendering.StockMesh.ForgetSpares();
                _material?.ForgetSpares();
                if (!_simActive)
                    _material = null; // made again from the states of the run
                Task.Run(GiveBack);
            };
        }
        _tidying.Stop();
        _tidying.Start();
    }

    /// <summary>On Linux the C library keeps what others have freed, above all the graphics driver the surface of the stock. Windows does not.</summary>
    private static void TrimHeap()
    {
        try
        {
            malloc_trim(0);
        }
        catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException)
        {
            // Another C library than the usual one: then it keeps it.
        }
    }

    [DllImport("libc")]
    private static extern int malloc_trim(nint pad);

    private static void GiveBack()
    {
        long before = Environment.WorkingSet, start = Stopwatch.GetTimestamp();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        if (OperatingSystem.IsLinux())
            TrimHeap();
        double took = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        Log.Write(string.Create(CultureInfo.InvariantCulture, $"Memory given back in {took:0} ms: from {Log.Megabytes(before)} to {Log.Megabytes(Environment.WorkingSet)}"));
    }
}
