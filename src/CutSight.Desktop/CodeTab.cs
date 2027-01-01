using System.Text;
using AvaloniaEdit.Document;
using AvaloniaEdit.Folding;
using CutSight.Core.Editing;
using CutSight.Core.GCode;

namespace CutSight.Desktop;

/// <summary>The lines of one operation in the text, with its colour in the 3D view.</summary>
internal sealed record CodeOperation(int First, int Last, int Tool, IBrush Brush, string Title);

/// <summary>What the viewer knows of the program that is shown, for the text to show it too.</summary>
internal sealed record CodeFacts(IReadOnlyList<CodeOperation> Operations, Dialect Dialect, bool Wire, string Control);

/// <summary>
/// One program that is open in the text: its file, its changes, and what is marked in it. The marks belong to lines, not to numbers of
/// lines, so they go along when something is written above them.
/// </summary>
internal sealed class CodeTab
{
    private readonly Dictionary<DocumentLine, bool> _changes = [];
    private (DateTime Time, long Size)? _stamp;

    public CodeTab(string? path, string name, ProgramFile file)
    {
        (Path, Name, File, Document) = (path, name, file, new TextDocument(file.Text));
        Folds = new FoldingManager(Document);
        Document.Changed += (_, e) => MarkChange(e);
        Document.UndoStack.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(UndoStack.IsOriginalFile))
                return;
            // All taken back: only what was saved before is still another text than at first.
            if (!Unsaved)
            {
                foreach (var line in _changes.Where(c => !c.Value).Select(c => c.Key).ToList())
                    _changes.Remove(line);
            }
            UnsavedChanged?.Invoke();
        };
        KeepStamp();
    }

    /// <summary>A program of the last time: its file is read when the tab is chosen, and costs nothing until then.</summary>
    public CodeTab(LastProgram last) : this(last.Path, System.IO.Path.GetFileName(last.Path), ProgramFile.Read([])) => (Waits, _line) = (true, last.Line);

    private readonly int _line;

    /// <summary>The file was not read yet.</summary>
    public bool Waits { get; private set; }

    /// <summary>The line of the caret when the tab is not in front (zero-based).</summary>
    public int Line => Waits ? _line : Document.GetLineByOffset(Math.Min(Place.Caret, Document.TextLength)).LineNumber - 1;

    /// <summary>The text of a tab that waited for it, as if it was opened now.</summary>
    public void Fill(ProgramFile file)
    {
        Take(file);
        Document.UndoStack.ClearAll();
        int caret = Document.GetLineByNumber(Math.Clamp(_line + 1, 1, Document.LineCount)).Offset;
        (Waits, Place) = (false, (caret, caret, 0, default));
    }

    public event Action? UnsavedChanged;

    /// <summary>The file it came from, or null.</summary>
    public string? Path { get; private set; }

    /// <summary>The name of the file, or "new 1".</summary>
    public string Name { get; private set; }

    public void Rename(string name) => Name = name;

    /// <summary>As it was read or written last, with its encoding.</summary>
    public ProgramFile File { get; private set; }

    public TextDocument Document { get; }

    public FoldingManager Folds { get; }

    /// <summary>There are changes that are not in the file.</summary>
    public bool Unsaved => !Document.UndoStack.IsOriginalFile;

    /// <summary>Nothing was ever written in it: another program can take its place.</summary>
    public bool IsBlank => Path is null && Document.TextLength == 0 && !Unsaved;

    public HashSet<DocumentLine> Bookmarks { get; } = [];

    public Dictionary<DocumentLine, IReadOnlyList<Diagnostic>> Problems { get; private set; } = [];

    public IReadOnlyList<(DocumentLine First, DocumentLine Last, CodeOperation Operation)> Operations { get; private set; } = [];

    public CodeFacts? Facts { get; private set; }

    /// <summary>Where the text was left when another tab came in front.</summary>
    public (int Caret, int Start, int Length, Vector Offset) Place { get; set; }

    /// <summary>The line was changed: true when that is saved, false when not yet; null for a line as it was opened.</summary>
    public bool? ChangeOf(DocumentLine line) => _changes.TryGetValue(line, out bool saved) ? saved : null;

    public void Take(CodeFacts facts)
    {
        Facts = facts;
        Operations = [.. facts.Operations.Where(o => o.First >= 0 && o.First < Document.LineCount)
            .Select(o => (Document.GetLineByNumber(o.First + 1), Document.GetLineByNumber(Math.Min(Math.Max(o.First, o.Last) + 1, Document.LineCount)), o))];
    }

    public void Take(IEnumerable<Diagnostic> problems) =>
        Problems = problems.Where(p => p.Line >= 0 && p.Line < Document.LineCount).GroupBy(p => p.Line)
            .ToDictionary(g => Document.GetLineByNumber(g.Key + 1), g => (IReadOnlyList<Diagnostic>)[.. g.DistinctBy(p => p.Text).OrderByDescending(p => p.Severity)]);

    public CodeOperation? OperationAt(int line)
    {
        foreach (var (first, last, operation) in Operations)
        {
            if (!first.IsDeleted && !last.IsDeleted && line >= first.LineNumber && line <= last.LineNumber)
                return operation;
        }
        return null;
    }

    /// <summary>Lines whose marks can still be shown, by their number (from 1).</summary>
    public IEnumerable<int> BookmarkedLines() => Bookmarks.Where(l => !l.IsDeleted).Select(l => l.LineNumber).Order();

    /// <summary>One block for each tool, from its change to the last line before what introduces the next one.</summary>
    public void FindFolds()
    {
        var folds = new List<NewFolding>();
        DocumentLine? start = null;
        for (var line = Document.GetLineByNumber(1); line is not null; line = line.NextLine)
        {
            string text = Document.GetText(line.Offset, Math.Min(line.Length, 200));
            bool change = CodeStyler.IsToolChange(text);
            if (start is not null && (change || CodeStyler.IsProgramEnd(text)))
            {
                Close(line.PreviousLine);
                start = null;
            }
            if (change)
                start = line;
        }
        Close(Document.GetLineByNumber(Document.LineCount));
        Folds.UpdateFoldings(folds, -1);

        void Close(DocumentLine? last)
        {
            // Empty lines and the comment over the next tool belong to the next one.
            while (last is not null && start is not null && last != start && IsNote(last))
                last = last.PreviousLine;
            if (start is null || last is null || last == start || last.LineNumber <= start.LineNumber)
                return;
            int lines = last.LineNumber - start.LineNumber;
            folds.Add(new NewFolding(start.EndOffset, last.EndOffset) { Name = T($" … {lines} {lines:line|lines} ") });
        }

        bool IsNote(DocumentLine line)
        {
            string text = Document.GetText(line).Trim();
            return text.Length == 0 || text[0] == ';' || (text[0] == '(' && text.IndexOf(')') == text.Length - 1);
        }
    }

    /// <summary>Writes the program into its file, as that file is written (encoding, line ends).</summary>
    /// <exception cref="IOException"/>
    /// <exception cref="UnauthorizedAccessException"/>
    public void Save(string path)
    {
        string text = Document.Text;
        ProgramFile.WriteWhole(path, File.Write(text));
        (Path, Name, File) = (path, System.IO.Path.GetFileName(path), File with { Text = text });
        foreach (var line in _changes.Keys.ToList())
        {
            if (line.IsDeleted)
                _changes.Remove(line);
            else
                _changes[line] = true;
        }
        Document.UndoStack.MarkAsOriginalFile();
        KeepStamp();
        UnsavedChanged?.Invoke();
    }

    /// <summary>The file still has what was read from it or written to it.</summary>
    public bool FileIsAsKnown() => Path is null || !System.IO.File.Exists(Path) || ProgramFile.Read(System.IO.File.ReadAllBytes(Path)).Text == File.Text;

    /// <summary>
    /// What another program wrote into the file since, or null. Asked for often, so the file is read only when its time or its size is
    /// another one; and what was found is told once.
    /// </summary>
    public ProgramFile? WrittenByOthers()
    {
        if (Path is null || Waits || StampOf(Path) is not { } now || now == _stamp)
            return null;
        var file = ProgramFile.Read(System.IO.File.ReadAllBytes(Path));
        _stamp = now; // not when it could not be read: then it is looked at again
        return file.Text == File.Text ? null : file;
    }

    /// <summary>Takes the text of the file again, as one step that can be undone.</summary>
    public void Take(ProgramFile file)
    {
        File = file;
        Document.Text = file.Text;
        _changes.Clear();
        Document.UndoStack.MarkAsOriginalFile();
        KeepStamp();
        UnsavedChanged?.Invoke();
    }

    /// <summary>The first letter that the encoding of the file has no place for, or null.</summary>
    public char? Unwritable()
    {
        if (File.Encoding.CodePage != Encoding.Latin1.CodePage)
            return null;
        foreach (char c in Document.Text)
        {
            if (c > 0xFF)
                return c;
        }
        return null;
    }

    /// <summary>From here on the file is written in UTF-8.</summary>
    public void UseUtf8() => File = ProgramFile.Read([]) with { Text = File.Text };

    /// <summary>The encoding, for the line under the text.</summary>
    public string EncodingName => File.Encoding.CodePage == Encoding.Latin1.CodePage ? "ANSI" : File.Encoding.CodePage == Encoding.UTF8.CodePage ? File.HasMark ? "UTF-8 BOM" : "UTF-8"
        : File.Encoding.CodePage == Encoding.BigEndianUnicode.CodePage ? "UTF-16 BE" : "UTF-16 LE";

    /// <summary>How the lines of the program end; a new file gets the ends of Windows.</summary>
    public string LineEnd => Document.LineCount < 2 ? "\r\n" : Document.GetText(Document.GetLineByNumber(1).EndOffset, Document.GetLineByNumber(1).DelimiterLength);

    private void KeepStamp() => _stamp = Path is null ? null : StampOf(Path);

    private static (DateTime, long)? StampOf(string path)
    {
        try
        {
            var file = new FileInfo(path);
            return file.Exists ? (file.LastWriteTimeUtc, file.Length) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void MarkChange(DocumentChangeEventArgs e)
    {
        // Whole lines taken away leave the line after them as it was.
        if (e.InsertionLength == 0 && e.RemovedText.Text.EndsWith('\n') && Document.GetLineByOffset(e.Offset).Offset == e.Offset)
            return;
        var first = Document.GetLineByOffset(e.Offset);
        int end = e.Offset + e.InsertionLength;
        bool added = e.RemovalLength == 0 && e.InsertionLength > 0;
        string text = added ? e.InsertedText.Text : "";
        // Lines written below this one, or above it, leave it as it was.
        bool below = added && (text[0] is '\r' or '\n') && first.EndOffset == e.Offset && first.Length > 0, above = added && text[^1] == '\n' && first.Offset == e.Offset;
        for (var line = below ? first.NextLine : first; line is not null && line.Offset <= end; line = line.NextLine)
        {
            if (above && line.Offset == end)
                break;
            _changes[line] = false;
        }
    }
}
