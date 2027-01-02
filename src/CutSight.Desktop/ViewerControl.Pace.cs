using System.Diagnostics;
using Avalonia.Threading;
using CutSight.Core.Machining;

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
        _stockCutting = Stopwatch.GetElapsedTime(before).TotalMilliseconds + _cutAhead;
        _cutAhead = 0;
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
        if (_playing)
            FollowCost();
        _movesCut = 0;
    }

    // At a high speed there is so much to cut from one picture to the next that the view would jump from one still picture to another. The
    // program then runs only as fast as it can be shown in motion; the clock and the tool stay with the stock.
    private const double LongEnough = 40;   // ms for the stock in a picture; above that the program slows down
    private const double StartingPace = 60; // times the real time, until it is known what a picture costs

    private double _pace = double.PositiveInfinity; // the most that can be shown now
    private int _cutTo, _movesCut; // the move the stock is cut to, and how many were done since the last drawing

    internal double Pace => Math.Min(_speed, _pace);

    internal void LimitPace(double pace) => _pace = pace; // for the tests: as after pictures that took long

    /// <summary>The stock of the simulation, cut to a time of the program.</summary>
    private void CutTo(double time, StockBox stock)
    {
        var position = _timeline.Locate(time);
        if (_toolpath.IsTurning)
        {
            _turnedSimulation ??= new TurnedSimulation(_toolpath, stock);
            _turnedSimulation.AdvanceTo(position.MoveIndex, position.Fraction);
            return;
        }
        if (_material is null)
        {
            _material = new MaterialSimulation(_toolpath, stock, StockCells, _previousMaterial);
            _previousMaterial = null;
            if (StockRunInUse is { } run)
                _material.UseStatesOf(run);
        }
        // Until the run of the whole program is finished there are no states to go on from, and a heavy program can take a minute to get there.
        bool there = _material.AdvanceTo(position.MoveIndex, position.Fraction, position.Swing, _stockBehind || _playing ? NextCut : LongestCut);
        if (!there && !_playing)
            Dispatcher.UIThread.Post(CatchUp, DispatcherPriority.Background);
        if (_stockBehind != !there)
        {
            _stockBehind = !there;
            UpdateStockFileItem();
        }
        _movesCut += Math.Max(0, position.MoveIndex - _cutTo);
        _cutTo = position.MoveIndex;
    }

    /// <summary>The longest that the window stands still for the stock at a place that was jumped to; then it is cut on between the clicks.</summary>
    internal TimeSpan LongestCut { get; set; } = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan NextCut = TimeSpan.FromSeconds(0.25);

    /// <summary>The stock shown has not got to the tool yet.</summary>
    private bool _stockBehind;

    internal bool StockIsBehind => _stockBehind;

    private void CatchUp()
    {
        if (_stockBehind && !_playing)
            UpdateStockView();
    }

    private const double FirstPiece = 0.1; // seconds of the program

    /// <summary>
    /// How far the program gets in this picture. What a stretch of it costs is only known once it is cut, so a long one is cut in pieces: a
    /// short one first, longer ones as long as they cost little. The picture is shown where it has got to when the time is up.
    /// </summary>
    private double AsFarAsCut(double from, double to)
    {
        if (_stockBehind)
            return from; // the tool waits for the stock
        double piece = FirstPiece;
        if (to - from <= piece || StockCheck.IsChecked != true || _stock is not { } stock || _timeline.MoveCount == 0 || StockCanWait())
            return to;
        long start = Stopwatch.GetTimestamp();
        for (double at = from + piece; at < to; at += piece)
        {
            CutTo(at, stock);
            double before = _cutAhead;
            _cutAhead = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (_cutAhead > LongEnough / 2)
            {
                // It does not get as far as the speed asks for: the pictures in between do not run ahead of the stock either.
                if (_movesCut > 2)
                    _pace = Math.Max(Pace * Math.Max(0.5, (at - from) / (to - from)), Math.Min(Pace, _speed / 10));
                return at;
            }
            if (_cutAhead - before < LongEnough / 10)
                piece *= 2;
        }
        return to;
    }

    private double _cutAhead; // ms, of the stock that is cut next

    private void StartPace() => _pace = StartingPace;

    private void FollowCost() => _pace = PaceAfter(_pace, _speed, _stockCost, _movesCut);

    /// <summary>The most that can be shown after a picture whose stock took some time (ms) and was cut by so many moves.</summary>
    internal static double PaceAfter(double pace, double speed, double cost, int moves)
    {
        if (cost < LongEnough * 0.7)
            return Math.Min(pace * 1.3, 1e6);
        // A picture with part of a move or two costs what the size of the cutter does, however short the way is: slower still would not
        // help. One with many moves, such as the short ones of a tool that turns over, costs less when there are fewer. If the program
        // ran on, the stock would stay further and further behind and then be cut in one long stop.
        double now = Math.Min(speed, pace), least = Math.Min(speed, moves > 2 ? speed / 10 : Math.Max(speed / 4, 30));
        // Where every picture takes long, as without a graphics card, the time never says that it may go faster again: it goes back to
        // the least by itself, else it would stay for good at the lowest it ever had, whatever the speed that is asked for.
        if (now < least)
            return Math.Min(least, now * 1.3);
        return cost <= LongEnough ? pace : Math.Max(now * Math.Max(0.5, LongEnough / cost), least);
    }
}
