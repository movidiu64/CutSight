using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using CutSight.Core.Editing;

namespace CutSight.Desktop;

/// <summary>What the keys, the buttons and the menus do with the lines: comments, copies, bookmarks, folds, the size of the letters.</summary>
internal sealed partial class ProgramText
{
    private const KeyModifiers Ctrl = KeyModifiers.Control, Shift = KeyModifiers.Shift, Alt = KeyModifiers.Alt;

    private void SetUpKeys()
    {
        // Before the editor sees them: it has other uses for some (Ctrl+D takes a line away there).
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        Editor.AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (!e.KeyModifiers.HasFlag(Ctrl) || e.Delta.Y == 0)
                return;
            Zoom(Math.Sign(e.Delta.Y));
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        bool inText = Editor.TextArea.IsKeyboardFocusWithin;
        if (inText && (KeyInList(e) || KeyInCard(e) || KeyInNumbers(e)))
        {
            e.Handled = true;
            return;
        }
        switch (e.Key, e.KeyModifiers)
        {
            case (Key.F3, KeyModifiers.None): FindStep(+1); break;
            case (Key.F3, Shift): FindStep(-1); break;
            case (Key.Escape, KeyModifiers.None) when FindBar.IsVisible || GoBar.IsVisible: CloseBars(); break;
            case (Key.OemPlus or Key.Add, Ctrl): Zoom(+1); break;
            case (Key.OemMinus or Key.Subtract, Ctrl): Zoom(-1); break;
            case (Key.D0 or Key.NumPad0, Ctrl): Change(() => _settings.TextSize = 13); break;
            case (Key.F2, KeyModifiers.None): GoToBookmark(+1); break;
            case (Key.F2, Shift): GoToBookmark(-1); break;
            case (Key.F2, Ctrl): ToggleBookmark(Editor.Document.GetLineByOffset(Editor.CaretOffset)); break;
            case (Key.D0, Alt): FoldAll(true); break;
            case (Key.D0, Alt | Shift): FoldAll(false); break;
            case (Key.Q, Ctrl) when inText: ToggleComment(); break;
            case (Key.D, Ctrl) when inText: Duplicate(); break;
            case (Key.L, Ctrl) when inText: DeleteLines(); break;
            case (Key.Up, Ctrl | Shift) when inText: MoveLines(-1); break;
            case (Key.Down, Ctrl | Shift) when inText: MoveLines(+1); break;
            case (Key.U, Ctrl | Shift) when inText: EachLine(LineCommands.Upper); break;
            case (Key.U, Ctrl) when inText: EachLine(LineCommands.Lower); break;
            case (Key.Space, Ctrl) when inText: OfferCodes(asked: true); break;
            default:
                if (!TakeKey(e.Key, e.KeyModifiers))
                    return;
                break;
        }
        e.Handled = true;
    }

    /// <summary>Keys that hold in the whole window, also while the 3D view has the focus.</summary>
    public bool TakeKey(Key key, KeyModifiers modifiers)
    {
        switch (key, modifiers)
        {
            case (Key.N, Ctrl): New(); return true;
            case (Key.T, Ctrl | Shift): Wished?.Invoke(new TextWish.OpenClosed()); return true;
            case (Key.W, Ctrl) or (Key.F4, Ctrl): Wished?.Invoke(new TextWish.Close(Tab)); return true;
            case (Key.Tab, Ctrl) or (Key.PageDown, Ctrl): SelectNext(+1); return true;
            case (Key.Tab, Ctrl | Shift) or (Key.PageUp, Ctrl): SelectNext(-1); return true;
            case (Key.F, Ctrl): OpenFind(replace: false); return true;
            case (Key.H, Ctrl): OpenFind(replace: true); return true;
            case (Key.G, Ctrl): OpenGoTo(); return true;
            default: return false;
        }
    }

    private void SetUpMenus()
    {
        foreach (var button in new[] { ProgramButton, ColoursButton })
        {
            var menu = (MenuFlyout)button.Flyout!;
            menu.OverlayDismissEventPassThrough = true;
            BarMenu.CloseByButton(button, () => menu.IsOpen);
        }
        Editor.TextArea.RightClickMovesCaret = true;
        var context = new MenuFlyout { FlyoutPresenterTheme = PageParts.Style("BarMenuStyle"), OverlayDismissEventPassThrough = true };
        context.Opening += (_, _) => FillMenu(context);
        FillMenu(context); // an empty one would not open
        Editor.ContextFlyout = context;
    }

    private void FillMenu(MenuFlyout menu)
    {
        CloseTips();
        bool chosen = Editor.SelectionLength > 0;
        menu.Items.Clear();
        Item(T("Cut"), "IconCut", "Ctrl+X", Editor.Cut, chosen);
        Item(T("Copy"), "IconCopy", "Ctrl+C", Editor.Copy, chosen);
        Item(T("Paste"), "IconPaste", "Ctrl+V", Editor.Paste);
        Line();
        Item(T("Into comments, or back"), "IconComment", "Ctrl+Q", ToggleComment);
        Item(T("Write twice"), "IconTemplate", "Ctrl+D", Duplicate);
        Item(T("Bookmark"), "IconBookmark", "Ctrl+F2", () => ToggleBookmark(Editor.Document.GetLineByOffset(Editor.CaretOffset)));
        Line();
        Item(T("Run from here"), "IconRun", null, () => Wished?.Invoke(new TextWish.Run(Editor.TextArea.Caret.Line - 1)));
        Item(T("Explain this line"), "IconExplain", null, ExplainLine);

        void Item(string name, string icon, string? keys, Action chosen, bool enabled = true)
        {
            var item = new MenuItem { Theme = PageParts.Style("BarMenuItem"), Header = name, IsEnabled = enabled };
            BarMenu.SetIcon(item, PageParts.Resource<Geometry>(icon));
            BarMenu.SetKeys(item, keys);
            item.Click += (_, _) =>
            {
                chosen();
                FocusText();
            };
            menu.Items.Add(item);
        }

        void Line() => menu.Items.Add(new Separator { Theme = PageParts.Style("BarMenuSeparator") });
    }

    private void Tool_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string tag } && Enum.TryParse<EditTool>(tag, out var tool))
            Wished?.Invoke(new TextWish.Edit(tool));
    }

    private void Undo_Click(object? sender, RoutedEventArgs e) => Editor.Undo();
    private void Redo_Click(object? sender, RoutedEventArgs e) => Editor.Redo();
    private void Larger_Click(object? sender, RoutedEventArgs e) => Zoom(+1);
    private void Smaller_Click(object? sender, RoutedEventArgs e) => Zoom(-1);
    private void Wrap_Click(object? sender, RoutedEventArgs e) => Change(() => _settings.TextWrap = !_settings.TextWrap);
    private void Signs_Click(object? sender, RoutedEventArgs e) => Change(() => _settings.TextSigns = !_settings.TextSigns);
    private void Dark_Click(object? sender, RoutedEventArgs e) => ThemeChosen?.Invoke(false);
    private void White_Click(object? sender, RoutedEventArgs e) => ThemeChosen?.Invoke(true);
    private void Comment_Click(object? sender, RoutedEventArgs e) => ToggleComment();
    private void Duplicate_Click(object? sender, RoutedEventArgs e) => Duplicate();
    private void Upper_Click(object? sender, RoutedEventArgs e) => EachLine(LineCommands.Upper);
    private void FoldAll_Click(object? sender, RoutedEventArgs e) => FoldAll(true);
    private void UnfoldAll_Click(object? sender, RoutedEventArgs e) => FoldAll(false);
    private void NextProblem_Click(object? sender, RoutedEventArgs e) => Wished?.Invoke(new TextWish.NextProblem());

    private void Zoom(int step) => Change(() => _settings.TextSize = Math.Clamp(Math.Round(Editor.FontSize) + step, Smallest, Largest));

    // ---------------------------------------------------------------- lines

    /// <summary>The lines that are chosen, or that of the caret. A choice that ends at the start of a line does not take that line along.</summary>
    private (DocumentLine First, DocumentLine Last) ChosenLines()
    {
        var document = Editor.Document;
        if (Editor.TextArea.Selection is not { IsEmpty: false, SurroundingSegment: { } part })
            return (document.GetLineByOffset(Editor.CaretOffset), document.GetLineByOffset(Editor.CaretOffset));
        var first = document.GetLineByOffset(part.Offset);
        var last = document.GetLineByOffset(part.EndOffset);
        return (first, last != first && last.Offset == part.EndOffset ? last.PreviousLine : last);
    }

    private void Choose(int from, int to, int caret)
    {
        var area = Editor.TextArea;
        area.Caret.Offset = caret;
        area.Selection = Selection.Create(area, from, to);
        area.Caret.BringCaretToView();
    }

    /// <summary>Other lines in the place of those chosen, as one step to undo; only those that differ are written.</summary>
    private void ReplaceLines(Func<string[], string[]> change)
    {
        var (first, last) = ChosenLines();
        var document = Editor.Document;
        bool chosen = Editor.SelectionLength > 0;
        int caret = Editor.CaretOffset - document.GetLineByOffset(Editor.CaretOffset).Offset, caretLine = Editor.TextArea.Caret.Line, from = first.LineNumber, to = last.LineNumber;
        string[] before = [.. Enumerable.Range(from, to - from + 1).Select(i => document.GetText(document.GetLineByNumber(i)))], after = change(before);
        using (document.RunUpdate())
        {
            for (int i = before.Length - 1; i >= 0; i--)
            {
                if (after[i] == before[i])
                    continue;
                var line = document.GetLineByNumber(from + i);
                document.Replace(line.Offset, line.Length, after[i]);
            }
        }
        if (chosen)
        {
            Choose(document.GetLineByNumber(from).Offset, document.GetLineByNumber(to).EndOffset, document.GetLineByNumber(to).EndOffset);
        }
        else
        {
            var line = document.GetLineByNumber(caretLine);
            Editor.TextArea.Caret.Offset = line.Offset + Math.Min(caret, line.Length);
        }
    }

    private void ToggleComment()
    {
        bool semicolon = LineCommands.Semicolon(FirstLines());
        ReplaceLines(lines => LineCommands.ToggleComment(lines, semicolon));
        FocusText();
    }

    /// <summary>Enough of the program to know its kind.</summary>
    private string[] FirstLines() => [.. Enumerable.Range(1, Math.Min(200, Editor.Document.LineCount)).Select(i => Editor.Document.GetText(Editor.Document.GetLineByNumber(i)))];

    private void EachLine(Func<string, string> change)
    {
        // Inside one line only what is chosen, as everywhere.
        if (Editor.TextArea.Selection is { IsEmpty: false, IsMultiline: false } && Editor.SelectionLength > 0 && ChosenLines() is var (first, _) && Editor.SelectionLength < first.Length)
        {
            (int from, int length) = (Editor.SelectionStart, Editor.SelectionLength);
            Editor.Document.Replace(from, length, change(Editor.Document.GetText(from, length)));
            Choose(from, from + length, from + length);
            return;
        }
        ReplaceLines(lines => [.. lines.Select(change)]);
    }

    private string NewLine => TextUtilities.GetNewLineFromDocument(Editor.Document, Math.Max(1, Editor.TextArea.Caret.Line));

    /// <summary>What is chosen inside a line once more after it; otherwise the whole lines once more below.</summary>
    private void Duplicate()
    {
        var document = Editor.Document;
        if (Editor.TextArea.Selection is { IsEmpty: false, IsMultiline: false })
        {
            (int from, int length) = (Editor.SelectionStart, Editor.SelectionLength);
            document.Insert(from + length, document.GetText(from, length));
            Choose(from + length, from + 2 * length, from + 2 * length);
            return;
        }
        var (first, last) = ChosenLines();
        bool chosen = Editor.SelectionLength > 0;
        string text = document.GetText(first.Offset, last.EndOffset - first.Offset), end = NewLine;
        int caret = Editor.CaretOffset, start = last.EndOffset + end.Length;
        document.Insert(last.EndOffset, end + text);
        if (chosen)
            Choose(start, start + text.Length, start + text.Length);
        else
            Editor.TextArea.Caret.Offset = caret + text.Length + end.Length;
        Editor.TextArea.Caret.BringCaretToView();
    }

    private void DeleteLines()
    {
        var (first, last) = ChosenLines();
        var document = Editor.Document;
        if (last.DelimiterLength > 0 || first.PreviousLine is null)
            document.Remove(first.Offset, last.Offset + last.TotalLength - first.Offset);
        else
            document.Remove(first.PreviousLine.EndOffset, last.EndOffset - first.PreviousLine.EndOffset);
        Editor.TextArea.ClearSelection();
    }

    private void MoveLines(int step)
    {
        var (first, last) = ChosenLines();
        if (step < 0 ? first.PreviousLine is null : last.NextLine is null)
            return;
        var document = Editor.Document;
        int caretLine = Editor.TextArea.Caret.Line + step, column = Editor.TextArea.Caret.Column, from = first.LineNumber, to = last.LineNumber;
        bool chosen = Editor.SelectionLength > 0;
        using (document.RunUpdate())
        {
            // The line beside goes to the other side; what ends the lines stays in its place, so the last one needs none.
            var beside = step < 0 ? first.PreviousLine! : last.NextLine!;
            string text = document.GetText(beside), end = document.GetText((step < 0 ? beside : last).EndOffset, (step < 0 ? beside : last).DelimiterLength);
            if (step < 0)
            {
                document.Insert(last.EndOffset, end + text);
                document.Remove(beside.Offset, beside.TotalLength);
            }
            else
            {
                document.Remove(last.EndOffset, last.DelimiterLength + beside.Length);
                document.Insert(first.Offset, text + end);
            }
        }
        if (chosen)
            Choose(document.GetLineByNumber(from + step).Offset, document.GetLineByNumber(to + step).EndOffset, document.GetLineByNumber(to + step).EndOffset);
        else
            Editor.TextArea.Caret.Location = new TextLocation(caretLine, column);
        Editor.TextArea.Caret.BringCaretToView();
    }

    // ---------------------------------------------------------------- bookmarks

    public void ToggleBookmark(DocumentLine line)
    {
        if (!Tab.Bookmarks.Remove(line))
            Tab.Bookmarks.Add(line);
        ShowMarks();
        ShowList();
    }

    /// <summary>The next bookmark or the one before, round the end.</summary>
    private void GoToBookmark(int step)
    {
        var lines = Tab.BookmarkedLines().ToList();
        if (lines.Count == 0)
            return;
        int caret = Editor.TextArea.Caret.Line;
        GoToLine(step > 0 ? lines.Find(l => l > caret) is > 0 and var next ? next : lines[0] : lines.FindLast(l => l < caret) is > 0 and var before ? before : lines[^1]);
    }

    /// <summary>The caret goes to a line (from 1), and the viewer with it.</summary>
    private void GoToLine(int line)
    {
        line = Math.Clamp(line, 1, Editor.Document.LineCount);
        Editor.TextArea.ClearSelection();
        Editor.TextArea.Caret.Location = new TextLocation(line, 1);
        ShowLine(line);
    }

    // ---------------------------------------------------------------- folds

    private void FoldAll(bool folded)
    {
        foreach (var fold in Tab.Folds.AllFoldings.ToList())
            fold.IsFolded = folded;
        TakeCaretOut();
        ShowMarks();
    }

    public void Turn(AvaloniaEdit.Folding.FoldingSection fold)
    {
        fold.IsFolded = !fold.IsFolded;
        TakeCaretOut();
        ShowMarks();
    }

    /// <summary>The caret is not left in lines that are not seen.</summary>
    private void TakeCaretOut()
    {
        int caret = Editor.CaretOffset;
        if (Tab.Folds.GetFoldingsContaining(caret).FirstOrDefault(f => f.IsFolded && f.StartOffset < caret) is { } over)
            Editor.CaretOffset = Editor.Document.GetLineByOffset(over.StartOffset).Offset;
    }

    /// <summary>A block opens when the caret goes into it.</summary>
    private void UnfoldCaret()
    {
        int caret = Editor.CaretOffset;
        foreach (var fold in Tab.Folds.GetFoldingsContaining(caret))
        {
            if (fold.IsFolded && fold.StartOffset < caret && caret < fold.EndOffset)
                fold.IsFolded = false;
        }
    }
}
