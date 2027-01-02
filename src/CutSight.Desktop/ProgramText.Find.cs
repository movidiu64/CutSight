using System.Globalization;
using System.Text.RegularExpressions;
using AvaloniaEdit.Document;
using CutSight.Core.Editing;
using TextSearch = CutSight.Core.Editing.TextSearch;

namespace CutSight.Desktop;

/// <summary>A line in the list under the text.</summary>
/// <param name="At">Where the caret goes.</param>
public sealed record CodeListRow(int Line, string Text, int At, int Length)
{
    public string Number => Line.ToString(CultureInfo.InvariantCulture);
}

/// <summary>Find and replace, the word that is chosen, going to a line or an operation, and the list under the text.</summary>
internal sealed partial class ProgramText
{
    /// <summary>So many are shown and listed; more than that nobody goes through one by one.</summary>
    private const int MostFound = 20000;

    /// <summary>Up to here a text is searched again with each letter that is typed; a longer one when the typing stops.</summary>
    private const int SearchedAtOnce = 2_000_000;

    private TextSearch? _search;

    /// <summary>The lines to search in, from the start of the first to the end of the last one: they go along when something is written above.</summary>
    private (TextAnchor First, TextAnchor Last)? _inside;
    private bool _listsBookmarks;

    public IReadOnlyList<Found> Found { get; private set; } = [];

    /// <summary>The one that is chosen now, or -1.</summary>
    public int FoundNow { get; private set; } = -1;

    /// <summary>The lines with something found, for the strip.</summary>
    public IReadOnlyList<int> FoundLines { get; private set; } = [];

    /// <summary>Finds the word that is chosen in the text, where it stands again; null when none is.</summary>
    public TextSearch? ChosenWord { get; private set; }

    /// <summary>The first one that ends after a place.</summary>
    public int FirstFoundFrom(int offset)
    {
        int low = 0, high = Found.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (Found[middle].End <= offset)
                low = middle + 1;
            else
                high = middle;
        }
        return low;
    }

    private void SetUpFind()
    {
        FindBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter)
                return;
            FindStep(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : +1);
            e.Handled = true;
        };
        ReplaceBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter)
                return;
            ReplaceOne();
            e.Handled = true;
        };
        GoBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter)
                return;
            GoToWritten();
            e.Handled = true;
        };
        ShowList();
    }

    private void OpenFind(bool replace)
    {
        bool wasOpen = FindBar.IsVisible;
        GoBar.IsVisible = false;
        (FindBar.IsVisible, ReplaceRow.IsVisible) = (true, replace);
        // What is chosen is what is searched; whole lines are where to search.
        if (Editor.TextArea.IsKeyboardFocusWithin && Editor.SelectionLength > 0)
        {
            if (Editor.TextArea.Selection.IsMultiline)
            {
                var (first, last) = ChosenLines();
                SetInside((first.LineNumber, last.LineNumber));
            }
            else
            {
                FindBox.Text = Editor.SelectedText;
            }
        }
        else if (!wasOpen)
        {
            SetInside(null);
        }
        Search();
        (replace && wasOpen && FindBox.IsKeyboardFocusWithin ? ReplaceBox : FindBox).Focus();
        FindBox.SelectAll();
    }

    private void CloseBars()
    {
        FindBar.IsVisible = GoBar.IsVisible = false;
        SetInside(null);
        TextWasSearched();
        ShowMarks();
        FocusText();
    }

    private void SetInside((int First, int Last)? lines)
    {
        _inside = lines is var (first, last) ? (Anchor(Line(first).Offset), Anchor(Line(last).EndOffset)) : null;
        InsideButton.Classes.Set("on", lines is not null);
    }

    private void Find_Click(object? sender, RoutedEventArgs e) => OpenFind(replace: false);
    private void Replace_Click(object? sender, RoutedEventArgs e) => OpenFind(replace: true);
    private void FindBefore_Click(object? sender, RoutedEventArgs e) => FindStep(-1);
    private void FindNext_Click(object? sender, RoutedEventArgs e) => FindStep(+1);
    private void FindClose_Click(object? sender, RoutedEventArgs e) => CloseBars();
    private void ReplaceOne_Click(object? sender, RoutedEventArgs e) => ReplaceOne();
    private void ReplaceAll_Click(object? sender, RoutedEventArgs e) => ReplaceAll();
    private void Find_Typed(object? sender, RoutedEventArgs e) => Search();

    private void FindAll_Click(object? sender, RoutedEventArgs e)
    {
        Search();
        (_listsBookmarks, ListPanel.IsVisible) = (false, true);
        ShowList();
    }

    private void FindOption_Click(object? sender, RoutedEventArgs e)
    {
        if (sender == InsideButton)
        {
            var (first, last) = ChosenLines();
            SetInside(_inside is null && Editor.SelectionLength > 0 ? (first.LineNumber, last.LineNumber) : null);
        }
        else if (sender is Button option)
        {
            option.Classes.Set("on", !option.Classes.Contains("on"));
        }
        Search();
    }

    /// <summary>What is in the field is searched anew, and the first one from the caret on is shown.</summary>
    private void Search()
    {
        var options = new SearchOptions(CaseButton.Classes.Contains("on"), WordButton.Classes.Contains("on"), RegexButton.Classes.Contains("on"));
        (_search, var problem) = TextSearch.For(FindBox.Written(), options);
        Painted(FindCount, TextBlock.ForegroundProperty, problem is null ? "CodeSoft" : "CodeCardError");
        Look();
        if (problem is not null)
        {
            FindCount.Text = T("not readable");
            ToolTip.SetTip(FindCount, problem.Local);
        }
        else
        {
            ToolTip.SetTip(FindCount, null);
        }
        if (Found.Count > 0)
        {
            int from = FirstFoundFrom(Editor.SelectionLength > 0 ? Editor.SelectionStart : Editor.CaretOffset);
            FoundNow = from < Found.Count ? from : 0;
            ShowLine(Editor.Document.GetLineByOffset(Found[FoundNow].Start).LineNumber);
            ShowCount();
        }
        ShowMarks();
    }

    /// <summary>The text is another one: what was found stands in other places.</summary>
    private void TextWasSearched()
    {
        if (!FindBar.IsVisible || (_typed.IsEnabled && Editor.Document.TextLength > SearchedAtOnce))
        {
            (Found, FoundLines, FoundNow) = ([], [], -1);
            return;
        }
        int now = FoundNow;
        Look();
        FoundNow = Math.Min(now, Found.Count - 1);
        ShowCount();
        if (!_listsBookmarks)
            ShowList();
    }

    private (int Start, int End) Inside()
    {
        if (_inside is not var (first, last))
            return (0, int.MaxValue);
        DocumentLine from = Editor.Document.GetLineByOffset(first.Offset), to = Editor.Document.GetLineByOffset(last.Offset);
        // At the start of a line the end stands only when its own line was taken out.
        return last.Offset > to.Offset ? (from.Offset, to.EndOffset) : (Math.Min(from.Offset, last.Offset), last.Offset);
    }

    /// <summary>The lines to search in, by their numbers as they are now.</summary>
    private (int First, int Last)? InsideLines()
    {
        if (_inside is null)
            return null;
        var (start, end) = Inside();
        DocumentLine first = Editor.Document.GetLineByOffset(start), last = Editor.Document.GetLineByOffset(end);
        return (first.LineNumber, last != first && last.Offset == end ? last.LineNumber - 1 : last.LineNumber);
    }

    private DocumentLine Line(int number) => Editor.Document.GetLineByNumber(Math.Clamp(number, 1, Editor.Document.LineCount));

    private TextAnchor Anchor(int offset)
    {
        var anchor = Editor.Document.CreateAnchor(offset);
        (anchor.MovementType, anchor.SurviveDeletion) = (AnchorMovementType.AfterInsertion, true);
        return anchor;
    }

    private void Look()
    {
        (Found, FoundLines, FoundNow) = ([], [], -1);
        if (_search is not null)
        {
            try
            {
                var (start, end) = Inside();
                Found = _search.All(Editor.Document.Text, start, end, MostFound);
                FoundLines = [.. Found.Select(f => Editor.Document.GetLineByOffset(f.Start).LineNumber).Distinct()];
            }
            catch (RegexMatchTimeoutException)
            {
                FindCount.Text = T("takes too long");
                _search = null;
                return;
            }
        }
        ShowCount();
        if (!_listsBookmarks)
            ShowList();
    }

    private void ShowCount() => FindCount.Text = FindBox.Written().Length == 0 ? "" : Found.Count == 0 ? T("none")
        : FoundNow >= 0 ? T($"{FoundNow + 1} of {Found.Count}") : Found.Count.ToString(CultureInfo.InvariantCulture);

    /// <summary>F3, also with the field closed: what was searched last, or the word that is chosen.</summary>
    private void FindStep(int step)
    {
        if (!FindBar.IsVisible)
            OpenFind(replace: false);
        if (Found.Count == 0)
            return;
        // On from the caret when it was put elsewhere meanwhile.
        bool onIt = FoundNow >= 0 && FoundNow < Found.Count && Editor.SelectionStart == Found[FoundNow].Start && Editor.SelectionLength == Found[FoundNow].Length;
        if (onIt)
        {
            FoundNow = (FoundNow + step + Found.Count) % Found.Count;
        }
        else
        {
            int after = FirstFoundFrom(Editor.CaretOffset);
            FoundNow = step > 0 ? after % Found.Count : (after - 1 + Found.Count) % Found.Count;
        }
        ChooseFound();
    }

    private void ChooseFound()
    {
        var place = Found[FoundNow];
        Choose(place.Start, place.End, place.End);
        ShowLine(Editor.TextArea.Caret.Line);
        ShowCount();
        ShowMarks();
    }

    private void ReplaceOne()
    {
        if (_search is null || Found.Count == 0)
            return;
        var place = Found[Math.Max(0, FoundNow)];
        if (_search.Replacement(Editor.Document.Text, place, WithLineEnds(ReplaceBox.Written())) is not { } text)
            return;
        Editor.Document.Replace(place.Start, place.Length, text);
        Editor.TextArea.ClearSelection();
        Editor.CaretOffset = place.Start + text.Length;
        if (Found.Count == 0)
            return;
        FoundNow = FirstFoundFrom(place.Start + text.Length) % Found.Count;
        ChooseFound();
    }

    internal void ReplaceAll()
    {
        if (_search is null)
            return;
        try
        {
            var (start, end) = Inside();
            var all = _search.Replacements(Editor.Document.Text, WithLineEnds(ReplaceBox.Written()), start, end);
            using (Editor.Document.RunUpdate())
            {
                for (int i = all.Count - 1; i >= 0; i--)
                    Editor.Document.Replace(all[i].Place.Start, all[i].Place.Length, all[i].Text);
            }
            FindCount.Text = T($"{all.Count} replaced");
        }
        catch (RegexMatchTimeoutException)
        {
            FindCount.Text = T("takes too long");
        }
    }

    /// <summary>\n in the new text of an expression is a line end as this program has them.</summary>
    private string WithLineEnds(string text) => RegexButton.Classes.Contains("on") && !text.Contains(@"\r") ? text.Replace(@"\n", Tab.LineEnd == "\r\n" ? @"\r\n" : @"\n") : text;

    /// <summary>The word that is chosen with a double click is shown wherever it stands.</summary>
    private void ChooseWord()
    {
        string word = Editor.TextArea.Selection is { IsEmpty: false, IsMultiline: false } && Editor.SelectionLength is > 1 and <= 60 ? Editor.SelectedText : "";
        ChosenWord = word.Length > 1 && word.Trim() == word && word.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '+' or '_' or '#')
            ? TextSearch.For(word, new SearchOptions(WholeWord: true)).Search : null;
    }

    // ---------------------------------------------------------------- go to

    private void GoTo_Click(object? sender, RoutedEventArgs e) => OpenGoTo();
    private void GoClose_Click(object? sender, RoutedEventArgs e) => CloseBars();
    private void Go_Typed(object? sender, RoutedEventArgs e) => ShowGoList();

    private void OpenGoTo()
    {
        FindBar.IsVisible = false;
        GoBar.IsVisible = true;
        GoBox.Text = "";
        ShowGoList();
        GoBox.Focus();
        TextWasSearched();
        ShowMarks();
    }

    /// <summary>The operations, those that have what is written.</summary>
    private void ShowGoList()
    {
        GoList.Children.Clear();
        string written = GoBox.Written().Trim();
        foreach (var (first, last, operation) in Tab.Operations)
        {
            if (first.IsDeleted || last.IsDeleted || (written.Length > 0 && !char.IsDigit(written[0]) && !operation.Title.Contains(written, StringComparison.CurrentCultureIgnoreCase)))
                continue;
            var row = new Border { CornerRadius = new CornerRadius(4), Background = Brushes.Transparent, Padding = new Thickness(4, 3), Cursor = Cursors.Hand };
            var lines = Painted(new TextBlock { Text = T($"lines {first.LineNumber}–{last.LineNumber}"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center }, TextBlock.ForegroundProperty, "CodeSoft");
            DockPanel.SetDock(lines, Dock.Right);
            row.Child = new DockPanel
            {
                Children =
                {
                    new Border { Width = 4, Height = 15, CornerRadius = new CornerRadius(2), Background = operation.Brush, Margin = new Thickness(0, 0, 8, 0) },
                    lines, new TextBlock { Text = operation.Title, TextTrimming = TextTrimming.CharacterEllipsis },
                },
            };
            row.PointerEntered += (_, _) => Painted(row, Border.BackgroundProperty, "CodeHover");
            row.PointerExited += (_, _) => row.Background = Brushes.Transparent;
            row.PointerPressed += (_, e) =>
            {
                e.Handled = true;
                CloseBars();
                GoToLine(first.LineNumber);
            };
            GoList.Children.Add(row);
        }
    }

    private void GoToWritten()
    {
        string written = GoBox.Written().Trim();
        int line = 0;
        if (int.TryParse(written, NumberStyles.None, CultureInfo.InvariantCulture, out int number))
        {
            line = number;
        }
        else if (written.Length > 1 && int.TryParse(written[1..], NumberStyles.None, CultureInfo.InvariantCulture, out number))
        {
            if (written[0] is 'T' or 't')
                line = Tab.Operations.FirstOrDefault(o => o.Operation.Tool == number && !o.First.IsDeleted).First?.LineNumber ?? 0;
            else if (written[0] is 'N' or 'n')
                line = TextSearch.For($@"^\s*/?\d?\s*N\s*0*{number}(?!\d)", new SearchOptions(Regex: true)).Search!.All(Editor.Document.Text, most: 1) is { Count: 1 } found ? Editor.Document.GetLineByOffset(found[0].End).LineNumber : 0;
        }
        if (line < 1)
            return;
        CloseBars();
        GoToLine(line);
    }

    // ---------------------------------------------------------------- the list under the text

    private void ListClose_Click(object? sender, RoutedEventArgs e) => ListPanel.IsVisible = false;

    private void FoundTab_Click(object? sender, RoutedEventArgs e)
    {
        _listsBookmarks = false;
        ShowList();
    }

    private void BookmarksTab_Click(object? sender, RoutedEventArgs e)
    {
        _listsBookmarks = true;
        ShowList();
    }

    private void Bookmarks_Click(object? sender, RoutedEventArgs e)
    {
        (_listsBookmarks, ListPanel.IsVisible) = (true, true);
        ShowList();
    }

    private void ShowList()
    {
        if (!ListPanel.IsVisible || Tab is null)
            return;
        var document = Tab.Document;
        var bookmarks = Tab.BookmarkedLines().ToList();
        (FoundTab.Content, BookmarksTab.Content) = (T($"Found ({Found.Count})"), T($"Bookmarks ({bookmarks.Count})"));
        FoundTab.Classes.Set("on", !_listsBookmarks);
        BookmarksTab.Classes.Set("on", _listsBookmarks);
        LineList.ItemsSource = _listsBookmarks ? bookmarks.Select(line => Row(document.GetLineByNumber(line).Offset, 0)).ToList()
            : Found.Select(f => Row(f.Start, f.Length)).ToList();

        CodeListRow Row(int at, int length)
        {
            var line = document.GetLineByOffset(at);
            return new CodeListRow(line.LineNumber, document.GetText(line.Offset, Math.Min(line.Length, 300)).Trim(), at, length);
        }
    }

    private void LineList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (LineList.SelectedItem is not CodeListRow row || row.At + row.Length > Editor.Document.TextLength)
            return;
        Choose(row.At, row.At + row.Length, row.At + row.Length);
        ShowLine(row.Line);
        FocusText();
    }
}
