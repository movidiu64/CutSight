using System.Text;

namespace CutSight.Core.Editing;

/// <summary>A program as text, with the encoding to write it back in so that nothing else in the file changes.</summary>
public sealed record ProgramFile(string Text, Encoding Encoding, bool HasMark)
{
    /// <summary>The mark of another encoding at the start of a file that is not in it; empty for nearly all files.</summary>
    private byte[] StrayMark { get; init; } = [];

    /// <summary>
    /// UTF-8, or UTF-16 with its mark. Anything else is an 8-bit file of some code page (old comments with
    /// accents): read byte by byte, so every byte comes back as it was. So is one with a mark that does not hold to it.
    /// </summary>
    public static ProgramFile Read(byte[] bytes)
    {
        foreach (Encoding marked in new Encoding[] { new UTF8Encoding(true), Encoding.Unicode, Encoding.BigEndianUnicode })
        {
            var mark = marked.GetPreamble();
            if (!bytes.AsSpan().StartsWith(mark))
                continue;
            try
            {
                var exact = Encoding.GetEncoding(marked.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
                return new ProgramFile(exact.GetString(bytes, mark.Length, bytes.Length - mark.Length), marked, true);
            }
            catch (DecoderFallbackException)
            {
                return new ProgramFile(Encoding.Latin1.GetString(bytes, mark.Length, bytes.Length - mark.Length), Encoding.Latin1, false) { StrayMark = mark };
            }
        }
        try
        {
            var strict = new UTF8Encoding(false, throwOnInvalidBytes: true);
            return new ProgramFile(strict.GetString(bytes), strict, false);
        }
        catch (DecoderFallbackException)
        {
            return new ProgramFile(Encoding.Latin1.GetString(bytes), Encoding.Latin1, false);
        }
    }

    /// <summary>
    /// The file holds this text, as an editor shows it. Line ends do not count, nor how letters with accents came out:
    /// the editor reads an 8-bit file in the code page of Windows.
    /// </summary>
    public bool Holds(string text) => Comparable(Text) == Comparable(text);

    private static string Comparable(string text)
    {
        var plain = new StringBuilder(text.Length);
        foreach (char c in text.ReplaceLineEndings("\n"))
        {
            if (c < 0x80)
                plain.Append(c);
            else if (plain.Length == 0 || plain[^1] != '\uFFFD')
                plain.Append('\uFFFD');
        }
        return plain.ToString();
    }

    /// <summary>The bytes of another text (the program after an edit), written as this file is.</summary>
    public byte[] Write(string text) => [.. HasMark ? Encoding.GetPreamble() : StrayMark, .. Encoding.GetBytes(text)];

    /// <summary>
    /// Writes a file whole or not at all: beside the one that is there, and then in its place. On a full disk, or with a network that goes away
    /// half-way, the old file stays as it is. It keeps its rights, and a link stays a link. Where the folder takes no new file, it is written
    /// where it is.
    /// </summary>
    /// <exception cref="IOException"/>
    /// <exception cref="UnauthorizedAccessException"/>
    public static void WriteWhole(string path, byte[] bytes) => WriteWhole(path, file => file.Write(bytes));

    internal static void WriteWhole(string path, Action<Stream> write)
    {
        bool replaces = File.Exists(path);
        path = (replaces ? File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName : null) ?? Path.GetFullPath(path);
        if (replaces) // one that must not be written, or that another program holds, is not replaced either
            new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read).Dispose();
        // With the name of the program in front: a message about it is understood.
        string beside = Path.Combine(Path.GetDirectoryName(path)!, $"{string.Concat(Path.GetFileName(path).Take(40))}.{Path.GetRandomFileName()}.tmp");
        FileStream file;
        try
        {
            file = new FileStream(beside, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        }
        catch (UnauthorizedAccessException)
        {
            using var there = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
            write(there);
            return;
        }
        try
        {
            using (file)
            {
                write(file);
                file.Flush(flushToDisk: true);
            }
            if (replaces)
                Replace(beside, path);
            else
                File.Move(beside, path);
        }
        catch when (!replaces || File.Exists(path))
        {
            File.Delete(beside);
            throw;
        }
    }

    private static void Replace(string beside, string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.SetUnixFileMode(beside, File.GetUnixFileMode(path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A disk without rights of its own.
            }
            File.Move(beside, path, overwrite: true);
            return;
        }
        try
        {
            File.Replace(beside, path, null, ignoreMetadataErrors: true); // with the rights of the old one
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            File.Move(beside, path, overwrite: true); // not every network drive can do that
        }
    }
}
