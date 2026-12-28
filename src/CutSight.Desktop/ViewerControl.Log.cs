using System.Diagnostics;
using System.Globalization;
using CutSight.Core.Diagnostics;

namespace CutSight.Desktop;

/// <summary>
/// What the log is told about the work of the viewer: each run of the simulation with what its pictures cost, and whether anything goes on when
/// nothing should. Numbers only, nothing of the program itself.
/// </summary>
public partial class ViewerControl
{
    private const double SlowPicture = 500; // ms

    private readonly DispatcherTimer _watch = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(10) };
    private readonly PictureCosts _played = new();
    private long _playedSince, _watchedAt;
    private double _playedFrom;
    private TimeSpan _processorAtPlay, _processorBefore;
    private int _picturesSince, _quietChecks;
    private bool _busy;

    private static TimeSpan Processor
    {
        get
        {
            using var own = Process.GetCurrentProcess();
            return own.TotalProcessorTime;
        }
    }

    private void SetUpLog()
    {
        if (!Log.IsOn)
            return;
        View.GraphicsKnown += () => Log.Write(View.Graphics == "" ? "No OpenGL" : $"{View.Graphics}{View.VideoMemory()}");
        View.GraphicsEnds += lost => Log.Write(lost ? "The OpenGL of the window is lost" : "The OpenGL of the window ends");
        View.Drawn += (all, card) =>
        {
            _picturesSince++;
            if (_playing)
                _played.Add(all, card);
            else if (all > SlowPicture)
                Log.WriteOnce("A picture took more than half a second, not playing");
        };
        _watch.Tick += (_, _) => Watch();
        (_watchedAt, _processorBefore) = (Stopwatch.GetTimestamp(), Processor);
        _watch.Start();
    }

    private void LogPlay()
    {
        if (!Log.IsOn)
            return;
        _played.Clear();
        (_playedSince, _playedFrom, _processorAtPlay) = (Stopwatch.GetTimestamp(), _simTime, Processor);
        var size = View.PictureSize;
        Log.Write(string.Create(CultureInfo.InvariantCulture,
            $"Play at {_speed:0.#}×: {_toolpath.Dialect.Name}, {_toolpath.Moves.Count} moves, {_toolpath.Operations.Count} operations, {_timeline.TotalSeconds:0} s; picture {size.Width} × {size.Height}, stock {(StockCheck.IsChecked == true ? $"{_renderer.StockOpacity * 100:0} %" : "off")}; {Log.Memory}"));
    }

    private void LogPause()
    {
        if (!Log.IsOn)
            return;
        double took = Stopwatch.GetElapsedTime(_playedSince).TotalSeconds;
        Log.Write(string.Create(CultureInfo.InvariantCulture,
            $"Stopped after {took:0.0} s, {_simTime - _playedFrom:0} s of the program: {_played.Describe(took)}; stock {_renderer.StockTriangles} triangles; processor {(Processor - _processorAtPlay).TotalSeconds:0.0} s; {Log.Memory}"));
        // What comes next is looked at by itself, without the work of playing.
        _watch.Stop();
        (_watchedAt, _processorBefore, _picturesSince, _quietChecks, _busy) = (Stopwatch.GetTimestamp(), Processor, 0, 0, false);
        _watch.Start();
    }

    /// <summary>Every ten seconds: does the window answer, and is there work when nobody asks for any?</summary>
    private void Watch()
    {
        double passed = Stopwatch.GetElapsedTime(_watchedAt).TotalSeconds;
        var processor = Processor;
        double used = (processor - _processorBefore).TotalSeconds / passed;
        int pictures = _picturesSince;
        (_watchedAt, _processorBefore, _picturesSince) = (Stopwatch.GetTimestamp(), processor, 0);
        if (passed > _watch.Interval.TotalSeconds + 2)
            Log.Write(string.Create(CultureInfo.InvariantCulture, $"The window did not answer for {passed - _watch.Interval.TotalSeconds:0.0} s, or the computer slept"));
        if (_playing)
            return;
        bool busy = used > 0.3 || pictures > 50;
        _quietChecks++;
        // Soon after playing, and a minute later: is it quiet, and does the memory go down?
        if (busy != _busy || _quietChecks is 1 or 6 || (busy && _quietChecks % 30 == 0))
        {
            Log.Write(string.Create(CultureInfo.InvariantCulture,
                $"{(busy ? "Busy" : "Quiet")}, not playing: {pictures} pictures and {used * 100:0} % of one processor in {passed:0} s; {Log.Memory}"));
        }
        _busy = busy;
    }

    private void OpenLog_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(Log.Folder);
            Log.Write("The folder of the log is opened");
            Log.Flush();
            Process.Start(new ProcessStartInfo(Log.Folder) { UseShellExecute = true })?.Dispose();
            SettingsCard.LogText.IsVisible = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            (SettingsCard.LogText.Text, SettingsCard.LogText.IsVisible) = (Log.Folder, true); // to go there by hand
        }
    }
}
