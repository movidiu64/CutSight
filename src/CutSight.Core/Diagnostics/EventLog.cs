using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace CutSight.Core.Diagnostics;

/// <summary>
/// A small log on this computer: what the viewer did and which errors it met. It never grows past its limit: a full file becomes the older one,
/// and the one that was the older is dropped. An error that comes back is written once, then only how often. What stands between quotation marks in
/// the message of an error is left out, since that is where names of files and pieces of a program would be.
/// </summary>
public sealed partial class EventLog : IDisposable
{
    public const string Name = "cutsight.log", OlderName = "cutsight.older.log";

    private const int LongestEntry = 8000;   // characters
    private const int MostWaiting = 500;     // entries, while the file cannot be written
    private const int MostDifferent = 200;   // errors told apart

    private readonly long _limit;
    private readonly Lock _writing = new(); // taken before the other one
    private readonly Lock _adding = new();
    private readonly Queue<string> _waiting = [];
    private readonly Dictionary<string, Repeated> _seen = [];
    private bool _asked;

    private sealed class Repeated(string what)
    {
        public readonly string What = what;
        public long Times = 1, Told = 1;
    }

    /// <param name="limit">Bytes, for both files together.</param>
    public EventLog(string folder, long limit = 1 << 20)
    {
        Folder = folder;
        _limit = limit;
    }

    public string Folder { get; }

    /// <summary>Written soon, by another thread: whoever calls does not wait for the disk.</summary>
    public void Write(string text)
    {
        if (text.Length > LongestEntry)
            text = text[..LongestEntry] + " …";
        string entry = string.Create(CultureInfo.InvariantCulture, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{Environment.ProcessId}] ")
            + text.ReplaceLineEndings(Environment.NewLine + "    ") + Environment.NewLine;
        lock (_adding)
        {
            if (_waiting.Count < MostWaiting)
                _waiting.Enqueue(entry);
            if (_asked)
                return;
            _asked = true;
        }
        Task.Run(Flush);
    }

    /// <summary>Something that may come back very often: the first is written, then the tenth, the hundredth and so on.</summary>
    public void WriteOnce(string what, string? details = null)
    {
        long times;
        lock (_adding)
        {
            if (!_seen.TryGetValue(what, out var seen))
            {
                if (_seen.Count >= MostDifferent)
                    return;
                _seen[what] = new Repeated(what);
                times = 1;
            }
            else
            {
                times = ++seen.Times;
                if (times < seen.Told * 10)
                    return;
                seen.Told = times;
            }
        }
        Write(times == 1 ? details is null ? what : what + Environment.NewLine + details : string.Create(CultureInfo.InvariantCulture, $"{times} times by now: {what}"));
    }

    public void Error(string where, Exception error)
    {
        var details = new StringBuilder();
        for (var inner = error; inner is not null; inner = inner.InnerException)
        {
            if (inner != error)
                details.Append("caused by ").AppendLine(Describe(inner));
            details.AppendLine(inner.StackTrace);
        }
        WriteOnce($"Error {where}: {Describe(error)}", details.ToString().TrimEnd());

        static string Describe(Exception error) => $"{error.GetType().FullName}: {WithoutQuotes(error.Message)}";
    }

    /// <summary>What stands between quotation marks may be the name of a file or a piece of a program.</summary>
    public static string WithoutQuotes(string message) => Quoted().Replace(message, "'…'");

    [GeneratedRegex("""'[^\r\n]*'|"[^\r\n]*"|„[^\r\n]*”|“[^\r\n]*”""")]
    private static partial Regex Quoted();

    /// <summary>Writes what waits, now. A file that cannot be written is tried again with the next entry.</summary>
    public void Flush()
    {
        lock (_writing)
        {
            string[] entries;
            lock (_adding)
            {
                _asked = false;
                entries = [.. _waiting];
            }
            if (entries.Length == 0)
                return;
            int written = 0;
            try
            {
                Directory.CreateDirectory(Folder);
                string file = Path.Combine(Folder, Name);
                while (written < entries.Length)
                {
                    long size = File.Exists(file) ? new FileInfo(file).Length : 0;
                    using (var stream = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.Read))
                    {
                        for (; written < entries.Length; written++)
                        {
                            byte[] bytes = Encoding.UTF8.GetBytes(entries[written]);
                            if (size > 0 && size + bytes.Length > _limit / 2)
                                break;
                            stream.Write(bytes);
                            size += bytes.Length;
                        }
                    }
                    if (written < entries.Length)
                        File.Move(file, Path.Combine(Folder, OlderName), overwrite: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
            }
            lock (_adding)
            {
                for (; written > 0; written--)
                    _waiting.Dequeue();
            }
        }
    }

    /// <summary>The end of the program: says how often each thing came back, and writes all that waits.</summary>
    public void Dispose()
    {
        List<Repeated> untold;
        lock (_adding)
            untold = _seen.Values.Where(s => s.Times > s.Told).ToList();
        foreach (var one in untold)
        {
            Write(string.Create(CultureInfo.InvariantCulture, $"{one.Times} times in all: {one.What}"));
            one.Told = one.Times;
        }
        Flush();
    }
}
