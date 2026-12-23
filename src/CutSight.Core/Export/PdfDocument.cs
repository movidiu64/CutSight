using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace CutSight.Core.Export;

/// <summary>A colour as three parts from 0 to 1.</summary>
public readonly record struct PdfColour(double R, double G, double B)
{
    public static readonly PdfColour Black = new(0, 0, 0), White = new(1, 1, 1);
}

/// <summary>A picture: rows from the top, three bytes (red, green, blue) for each pixel.</summary>
public sealed record PdfImage(int Width, int Height, byte[] Rgb);

/// <summary>
/// A small PDF writer for the setup sheet: text in Helvetica (one of the fonts every PDF reader has, so none is
/// embedded), lines, areas and pictures. Sizes are in points (1/72 inch), y runs down from the top of the page.
/// </summary>
public sealed class PdfDocument
{
    /// <summary>A4 upright.</summary>
    public const double Width = 595.28, Height = 841.89;

    private readonly List<PdfPage> _pages = [];

    public string Title { get; init; } = "";

    public IReadOnlyList<PdfPage> Pages => _pages;

    public PdfPage AddPage()
    {
        var page = new PdfPage();
        _pages.Add(page);
        return page;
    }

    public void Save(Stream stream)
    {
        var offsets = new List<long>();
        long written = 0;
        void Put(ReadOnlySpan<byte> bytes)
        {
            stream.Write(bytes);
            written += bytes.Length;
        }
        void Write(string text) => Put(Encoding.Latin1.GetBytes(text));
        void Begin()
        {
            offsets.Add(written);
            Write($"{offsets.Count} 0 obj\n");
        }
        void Packed(string entries, byte[] data)
        {
            var packed = new MemoryStream();
            using (var zip = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true))
                zip.Write(data);
            Begin();
            Write($"<< {entries}/Filter /FlateDecode /Length {packed.Length} >>\nstream\n");
            Put(packed.GetBuffer().AsSpan(0, (int)packed.Length));
            Write("\nendstream\nendobj\n");
        }

        // 1 catalogue, 2 pages, 3 and 4 fonts, 5 information; then the pictures, and two objects for each page.
        var images = _pages.SelectMany(p => p.Images).Distinct().ToList();
        int firstPage = 6 + images.Count;
        Write("%PDF-1.4\n%\u00e2\u00e3\u00cf\u00d3\n");
        Begin();
        Write("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        Begin();
        Write($"<< /Type /Pages /Count {_pages.Count} /Kids [{string.Join(" ", _pages.Select((_, i) => $"{firstPage + 2 * i} 0 R"))}] >>\nendobj\n");
        foreach (string font in (string[])["Helvetica", "Helvetica-Bold"])
        {
            Begin();
            Write($"<< /Type /Font /Subtype /Type1 /BaseFont /{font} /Encoding /WinAnsiEncoding >>\nendobj\n");
        }
        Begin();
        Write($"<< /Title {PdfText.Literal(Title)} /Producer (CutSight) >>\nendobj\n");
        foreach (var image in images)
        {
            Packed($"/Type /XObject /Subtype /Image /Width {image.Width} /Height {image.Height} /ColorSpace /DeviceRGB /BitsPerComponent 8 ", image.Rgb);
        }
        for (int i = 0; i < _pages.Count; i++)
        {
            Begin();
            Write(FormattableString.Invariant($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {Width} {Height}] /Contents {firstPage + 2 * i + 1} 0 R ")
                + "/Resources << /Font << /F1 3 0 R /F2 4 0 R >> /XObject << "
                + string.Concat(_pages[i].Images.Select(image => $"/I{images.IndexOf(image)} {6 + images.IndexOf(image)} 0 R ")) + ">> >> >>\nendobj\n");
            Packed("", Encoding.Latin1.GetBytes(_pages[i].Content(images)));
        }
        long table = written;
        Write($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (long offset in offsets)
            Write(offset.ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n");
        Write($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R /Info 5 0 R >>\nstartxref\n{table}\n%%EOF\n");
    }
}

/// <summary>One page, drawn from back to front.</summary>
public sealed class PdfPage
{
    private readonly StringBuilder _content = new();
    private readonly List<PdfImage> _images = [];

    internal PdfPage()
    {
    }

    internal IReadOnlyList<PdfImage> Images => _images;

    /// <summary>The drawing commands; a picture is named by its place among those of the whole document.</summary>
    internal string Content(List<PdfImage> all)
    {
        var text = new StringBuilder(_content.ToString());
        for (int i = _images.Count - 1; i >= 0; i--)
            text.Replace($"/picture{i} Do", $"/I{all.IndexOf(_images[i])} Do");
        return text.ToString();
    }

    private static string N(double value) => Math.Round(value, 3).ToString("0.###", CultureInfo.InvariantCulture);

    private static string Y(double y) => N(PdfDocument.Height - y);

    private static string Of(PdfColour c) => $"{N(c.R)} {N(c.G)} {N(c.B)}";

    /// <summary>A line of text with its baseline at <paramref name="y"/>; <paramref name="align"/> 0 starts at x, 0.5 is centred on it, 1 ends there.</summary>
    public void Text(double x, double y, double size, string text, bool bold = false, PdfColour colour = default, double align = 0)
    {
        if (string.IsNullOrEmpty(text))
            return;
        x -= align * PdfText.Width(text, size, bold);
        _content.Append($"BT {Of(colour)} rg /F{(bold ? 2 : 1)} {N(size)} Tf {N(x)} {Y(y)} Td {PdfText.Literal(text)} Tj ET\n");
        for (int i = 0; i < text.Length; i++)
        {
            if (PdfText.MarkOf(text[i]) is var mark and not PdfMark.None)
                Mark(mark, x + PdfText.Width(text[..i], size, bold) + PdfText.Width(text[i].ToString(), size, bold) / 2, y, size, bold, char.IsUpper(text[i]), colour);
        }
    }

    /// <summary>The mark of a Romanian letter that the fonts every reader has do not have: drawn over (ă) or under it (ș, ț).</summary>
    private void Mark(PdfMark mark, double x, double y, double size, bool bold, bool upper, PdfColour colour)
    {
        double thick = size * (bold ? 0.085 : 0.06);
        if (mark == PdfMark.Comma)
        {
            Path([(x + 0.03 * size, y + 0.09 * size), (x + 0.02 * size, y + 0.15 * size), (x - 0.035 * size, y + 0.21 * size)], thick, colour);
            return;
        }
        double wide = 0.13 * size, deep = 0.09 * size, top = y - (upper ? 0.87 : 0.68) * size;
        Path([.. Enumerable.Range(0, 7).Select(k => Math.PI * k / 6).Select(a => (x - wide * Math.Cos(a), top + deep * Math.Sin(a)))], thick, colour);
    }

    public void Line(double x1, double y1, double x2, double y2, double width = 0.5, PdfColour colour = default, bool dashed = false) =>
        Path([(x1, y1), (x2, y2)], width, colour, dashed: dashed);

    /// <summary>Lines through these points; closed joins the last one to the first.</summary>
    public void Path(IReadOnlyList<(double X, double Y)> points, double width, PdfColour colour, bool closed = false, bool dashed = false)
    {
        if (points.Count < 2)
            return;
        _content.Append($"q {Of(colour)} RG {N(width)} w 1 J 1 j {(dashed ? "[3 3] 0 d " : "")}");
        Trace(points);
        _content.Append(closed ? "s Q\n" : "S Q\n");
    }

    public void Area(IReadOnlyList<(double X, double Y)> points, PdfColour colour)
    {
        _content.Append($"q {Of(colour)} rg ");
        Trace(points);
        _content.Append("f Q\n");
    }

    public void Area(double x, double y, double width, double height, PdfColour colour) =>
        Area([(x, y), (x + width, y), (x + width, y + height), (x, y + height)], colour);

    public void Frame(double x, double y, double width, double height, double line, PdfColour colour) =>
        Path([(x, y), (x + width, y), (x + width, y + height), (x, y + height)], line, colour, closed: true);

    public void Picture(PdfImage image, double x, double y, double width, double height)
    {
        _content.Append($"q {N(width)} 0 0 {N(height)} {N(x)} {Y(y + height)} cm /picture{_images.Count} Do Q\n");
        _images.Add(image);
    }

    private void Trace(IReadOnlyList<(double X, double Y)> points)
    {
        for (int i = 0; i < points.Count; i++)
            _content.Append($"{N(points[i].X)} {Y(points[i].Y)} {(i == 0 ? 'm' : 'l')} ");
    }
}

internal enum PdfMark
{
    None,
    Breve,
    Comma,
}

/// <summary>Text as the PDF fonts have it (Windows-1252): widths, wrapping and how it is written.</summary>
public static class PdfText
{
    // The widths of Helvetica's characters from the space on, in thousandths of the size.
    private static readonly short[] RegularWidths =
    [
        278, 278, 355, 556, 556, 889, 667, 191, 333, 333, 389, 584, 278, 333, 278, 278, 556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 278, 278,
        584, 584, 584, 556, 1015, 667, 667, 722, 722, 667, 611, 778, 722, 278, 500, 667, 556, 833, 722, 778, 667, 778, 722, 667, 611, 722, 667, 944,
        667, 667, 611, 278, 278, 278, 469, 556, 333, 556, 556, 500, 556, 556, 278, 556, 556, 222, 222, 500, 222, 833, 556, 556, 556, 556, 333, 500,
        278, 556, 500, 722, 500, 500, 500, 334, 260, 334, 584, 350, 556, 350, 222, 556, 333, 1000, 556, 556, 333, 1000, 667, 333, 1000, 350, 611, 350,
        350, 222, 222, 333, 333, 350, 556, 1000, 333, 1000, 500, 333, 944, 350, 500, 667, 278, 333, 556, 556, 556, 556, 260, 556, 333, 737, 370, 556,
        584, 333, 737, 333, 400, 584, 333, 333, 333, 556, 537, 278, 333, 333, 365, 556, 834, 834, 834, 611, 667, 667, 667, 667, 667, 667, 1000, 722,
        667, 667, 667, 667, 278, 278, 278, 278, 722, 722, 778, 778, 778, 778, 778, 584, 778, 722, 722, 722, 722, 667, 667, 611, 556, 556, 556, 556,
        556, 556, 889, 500, 556, 556, 556, 556, 278, 278, 278, 278, 556, 556, 556, 556, 556, 556, 556, 584, 611, 556, 556, 556, 556, 500, 556, 500,
    ];

    private static readonly short[] BoldWidths =
    [
        278, 333, 474, 556, 556, 889, 722, 238, 333, 333, 389, 584, 278, 333, 278, 278, 556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 333, 333,
        584, 584, 584, 611, 975, 722, 722, 722, 722, 667, 611, 778, 722, 278, 556, 722, 611, 833, 722, 778, 667, 778, 722, 667, 611, 722, 667, 944,
        667, 667, 611, 333, 278, 333, 584, 556, 333, 556, 611, 556, 611, 556, 333, 611, 611, 278, 278, 556, 278, 889, 611, 611, 611, 611, 389, 556,
        333, 611, 556, 778, 556, 556, 500, 389, 280, 389, 584, 350, 556, 350, 278, 556, 500, 1000, 556, 556, 333, 1000, 667, 333, 1000, 350, 611, 350,
        350, 278, 278, 500, 500, 350, 556, 1000, 333, 1000, 556, 333, 944, 350, 500, 667, 278, 333, 556, 556, 556, 556, 280, 556, 333, 737, 370, 556,
        584, 333, 737, 333, 400, 584, 333, 333, 333, 611, 556, 278, 333, 333, 365, 556, 834, 834, 834, 611, 722, 722, 722, 722, 722, 722, 1000, 722,
        667, 667, 667, 667, 278, 278, 278, 278, 722, 722, 778, 778, 778, 778, 778, 584, 778, 722, 722, 722, 722, 667, 667, 611, 556, 556, 556, 556,
        556, 556, 889, 556, 556, 556, 556, 556, 278, 278, 278, 278, 611, 611, 611, 611, 611, 611, 611, 584, 611, 611, 611, 611, 611, 556, 611, 556,
    ];

    // Characters of Windows-1252 that are elsewhere in Unicode.
    private static readonly Dictionary<char, byte> Moved = new()
    {
        ['€'] = 0x80, ['‚'] = 0x82, ['„'] = 0x84, ['…'] = 0x85, ['Š'] = 0x8A, ['Œ'] = 0x8C, ['Ž'] = 0x8E, ['‘'] = 0x91, ['’'] = 0x92,
        ['“'] = 0x93, ['”'] = 0x94, ['•'] = 0x95, ['–'] = 0x96, ['—'] = 0x97, ['™'] = 0x99, ['š'] = 0x9A, ['œ'] = 0x9C, ['ž'] = 0x9E,
        ['Ÿ'] = 0x9F, ['−'] = 0x96, ['→'] = 0xBB,
    };

    /// <summary>What <see cref="PdfPage.Text"/> draws beside a letter that is written without its accent.</summary>
    internal static PdfMark MarkOf(char c) => c switch
    {
        'ă' or 'Ă' => PdfMark.Breve,
        'ș' or 'Ș' or 'ț' or 'Ț' or 'ş' or 'Ş' or 'ţ' or 'Ţ' => PdfMark.Comma,
        _ => PdfMark.None,
    };

    /// <summary>The bytes of a text; a letter the fonts lack is written without its accent (ș as s), anything else as "?".</summary>
    private static List<byte> Bytes(string text)
    {
        var bytes = new List<byte>(text.Length);
        foreach (char c in text)
        {
            if (Known(c) is byte known)
                bytes.Add(known);
            else if (char.IsWhiteSpace(c) || char.IsControl(c))
                bytes.Add((byte)' ');
            else if (!char.IsSurrogate(c) && c.ToString().Normalize(NormalizationForm.FormD) is { Length: > 1 } parts && Known(parts[0]) is byte letter)
                bytes.Add(letter);
            else if (!char.IsLowSurrogate(c))
                bytes.Add((byte)'?');
        }
        return bytes;

        static byte? Known(char c) => c is >= ' ' and <= '~' or >= '\u00a0' and <= '\u00ff' ? (byte)c
            : Moved.TryGetValue(c, out byte moved) ? moved : null;
    }

    public static double Width(string text, double size, bool bold = false) =>
        Bytes(text).Sum(b => (double)(bold ? BoldWidths : RegularWidths)[b - 32]) * size / 1000;

    /// <summary>Breaks a text into lines no wider than <paramref name="width"/>, between words where it can.</summary>
    public static IReadOnlyList<string> Wrap(string text, double width, double size, bool bold = false)
    {
        var lines = new List<string>();
        foreach (string paragraph in text.ReplaceLineEndings("\n").Split('\n'))
        {
            string line = "";
            foreach (string next in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                string word = next;
                if (line.Length > 0 && Width($"{line} {word}", size, bold) <= width)
                {
                    line += " " + word;
                    continue;
                }
                if (line.Length > 0)
                    lines.Add(line);
                while (word.Length > 1 && Width(word, size, bold) > width)
                {
                    int fits = 1;
                    while (fits < word.Length - 1 && Width(word[..(fits + 1)], size, bold) <= width) fits++;
                    lines.Add(word[..fits]);
                    word = word[fits..];
                }
                line = word;
            }
            lines.Add(line);
        }
        return lines;
    }

    /// <summary>The text cut to a width, with "…" where something is missing.</summary>
    public static string Fit(string text, double width, double size, bool bold = false)
    {
        if (Width(text, size, bold) <= width)
            return text;
        int length = text.Length;
        while (length > 0 && Width(text[..length] + "…", size, bold) > width) length--;
        return text[..length].TrimEnd() + "…";
    }

    internal static string Literal(string text)
    {
        var literal = new StringBuilder("(");
        foreach (byte b in Bytes(text))
        {
            if (b is (byte)'(' or (byte)')' or (byte)'\\')
                literal.Append('\\');
            literal.Append((char)b);
        }
        return literal.Append(')').ToString();
    }
}
