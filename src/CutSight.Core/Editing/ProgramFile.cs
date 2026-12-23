using System.Text;

namespace CutSight.Core.Editing;

/// <summary>A program as text, with the encoding to write it back in so that nothing else in the file changes.</summary>
public sealed record ProgramFile(string Text, Encoding Encoding, bool HasMark)
{
    /// <summary>
    /// UTF-8, or UTF-16 with its mark. Anything else is an 8-bit file of some code page (old comments with
    /// accents): read byte by byte, so every byte comes back as it was.
    /// </summary>
    public static ProgramFile Read(byte[] bytes)
    {
        foreach (Encoding marked in new Encoding[] { new UTF8Encoding(true), Encoding.Unicode, Encoding.BigEndianUnicode })
        {
            var mark = marked.GetPreamble();
            if (bytes.AsSpan().StartsWith(mark))
                return new ProgramFile(marked.GetString(bytes, mark.Length, bytes.Length - mark.Length), marked, true);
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
    public byte[] Write(string text) => HasMark ? [.. Encoding.GetPreamble(), .. Encoding.GetBytes(text)] : Encoding.GetBytes(text);
}
