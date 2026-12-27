using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia.Logging;
using CutSight.Core.Diagnostics;

namespace CutSight.Desktop;

/// <summary>
/// The log of this viewer, for finding out what went wrong on a computer nobody else can see. Off until it is started: not for tests and pictures.
/// Nothing of a program goes into it, nor names of files; it is never sent anywhere.
/// </summary>
internal static class Log
{
    private static EventLog? _log;

    public static string Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "CutSight", "log");

    public static bool IsOn => _log is not null;

    public static void Start(string text)
    {
        _log = new EventLog(Folder);
        Write(text);
        // It takes a moment to ask Windows for all processes: not while the window is waited for.
        Task.Run(() => TellOthers("at the start"));
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
                Error("that ends CutSight", ex);
            _log?.Flush();
        };
        TaskScheduler.UnobservedTaskException += (_, e) => Error("in the background", e.Exception);
        Logger.Sink = new OfAvalonia(Logger.Sink);
    }

    public static void Write(string text) => _log?.Write(text);

    public static void WriteOnce(string what) => _log?.WriteOnce(what);

    public static void Error(string where, Exception error) => _log?.Error(where, error);

    public static void Flush() => _log?.Flush();

    public static void End(string text)
    {
        Write(text);
        _log?.Dispose();
    }

    /// <summary>This version and computer, for the first line.</summary>
    public static string System =>
        string.Create(CultureInfo.InvariantCulture, $"{RuntimeInformation.OSDescription}, {RuntimeInformation.FrameworkDescription}, {Environment.ProcessorCount} processors, {Megabytes(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes)} of memory");

    /// <summary>What this process takes now.</summary>
    public static string Memory
    {
        get
        {
            using var own = Process.GetCurrentProcess();
            return string.Create(CultureInfo.InvariantCulture,
                $"memory {Megabytes(own.WorkingSet64)}, private {Megabytes(own.PrivateMemorySize64)}, objects {Megabytes(GC.GetTotalMemory(false))}, handles {own.HandleCount}, threads {own.Threads.Count}");
        }
    }

    public static string Megabytes(long bytes) => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1048576.0:0} MB");

    /// <summary>Other viewers that run: one left behind by an update would show here.</summary>
    private static void TellOthers(string when)
    {
        try
        {
            using var own = Process.GetCurrentProcess();
            foreach (var other in Process.GetProcessesByName(own.ProcessName))
            {
                using (other)
                {
                    if (other.Id != own.Id)
                        Write(string.Create(CultureInfo.InvariantCulture, $"Another CutSight runs {when}{(OperatingSystem.IsWindows() && other.MainWindowHandle == 0 ? ", without a window (for an AI program, or in Notepad++)" : "")}: [{other.Id}], since {other.StartTime:HH:mm:ss}, memory {Megabytes(other.WorkingSet64)}"));
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or global::System.ComponentModel.Win32Exception or NotSupportedException)
        {
            // it has just ended, or belongs to somebody else
        }
    }

    /// <summary>What Avalonia itself has to say: its errors, and its warnings about the window and the graphics card.</summary>
    private sealed class OfAvalonia(ILogSink? next) : ILogSink
    {
        public bool IsEnabled(LogEventLevel level, string area) => IsForUs(level, area) || next?.IsEnabled(level, area) == true;

        private static bool IsForUs(LogEventLevel level, string area) => level >= LogEventLevel.Error
            || (level == LogEventLevel.Warning && area is "OpenGL" or LogArea.Win32Platform or LogArea.X11Platform or LogArea.Platform);

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate) => Log(level, area, source, messageTemplate, []);

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] propertyValues)
        {
            if (IsForUs(level, area))
            {
                if (propertyValues.OfType<Exception>().FirstOrDefault() is { } error)
                    Desktop.Log.Error($"of Avalonia, {area}", error);
                else // the values may be anything, also text of a program
                    WriteOnce($"Avalonia, {level}, {area}: {EventLog.WithoutQuotes(messageTemplate).Trim()} ({source?.GetType().Name})");
            }
            next?.Log(level, area, source, messageTemplate, propertyValues);
        }
    }
}
