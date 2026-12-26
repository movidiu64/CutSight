using System.Diagnostics;

namespace CutSight.Desktop;

/// <summary>
/// While the program plays, every picture cuts the stock up to the tool and makes what changed of its surface again. With a large cutter in a
/// fine grid that can take longer than a picture may. The mouse and the buttons only have their turn between pictures, so the stock then
/// stays a moment behind: it takes at most about half of the time, and the tool, the view and the mouse go on in between.
/// </summary>
public partial class ViewerControl
{
    private const double FastEnough = 8; // ms for the stock in a picture; below that it is cut for every one

    private double _stockCutting, _stockCost; // ms: of the cut that is not drawn yet, and of the last one with its drawing
    private bool _stockToDraw, _stockWaited;
    private long _stockDone, _readoutAt;

    private bool StockCanWait()
    {
        if (!_playing || _stockCost <= FastEnough || Stopwatch.GetElapsedTime(_stockDone).TotalMilliseconds >= _stockCost)
            return false;
        _stockWaited = true;
        return true;
    }

    private void CutStock()
    {
        long before = Stopwatch.GetTimestamp();
        UpdateStockView();
        _stockCutting = Stopwatch.GetElapsedTime(before).TotalMilliseconds;
        (_stockToDraw, _stockWaited) = (true, false);
        _stockDone = Stopwatch.GetTimestamp();
    }

    /// <summary>The first drawing after a cut makes the surface: it counts as a part of it.</summary>
    private void StockDrawn(TimeSpan drawing)
    {
        if (!_stockToDraw)
            return;
        _stockToDraw = false;
        _stockCost = _stockCutting + drawing.TotalMilliseconds;
        _stockDone = Stopwatch.GetTimestamp();
    }
}
