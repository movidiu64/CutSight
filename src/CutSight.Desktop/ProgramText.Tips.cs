using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using Avalonia.Controls.Documents;
using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Help;
using CutSight.Core.Languages;

namespace CutSight.Desktop;

/// <summary>What comes up at the text by itself: the codes that fit what is typed, and under the mouse what a code does or what is wrong.</summary>
internal sealed partial class ProgramText
{
    private CompletionList? _offered;
    private bool _wentIntoList, _asked, _writing;
    private DocumentLine? _numbersOf;
    private Rect _cardFor;
    private readonly DispatcherTimer _leaving = new() { Interval = TimeSpan.FromMilliseconds(300) };

    private Dialect DialectOfTab => Tab.Facts?.Dialect ?? Dialect.Fanuc;

    private void SetUpTips()
    {
        var area = Editor.TextArea;
        area.TextEntered += (_, e) => OfferCodes(asked: _asked && CodesPopup.IsOpen, typed: e.Text);
        area.LostFocus += (_, _) => CloseCodes();
        area.TextView.PointerHover += (_, e) => ShowCardAt(e.GetPosition(area.TextView));
        area.TextView.PointerMoved += (_, e) => MouseMoved(e.GetPosition(area.TextView));
        area.TextView.PointerExited += (_, _) => LeaveCard();
        area.TextView.PointerPressed += (_, _) => CloseTips();
        _leaving.Tick += (_, _) =>
        {
            _leaving.Stop();
            if (CardPopup.Child is not { IsPointerOver: true })
                CloseCard();
        };
        CardPopup.Child!.PointerExited += (_, _) => LeaveCard();
    }

    private void CloseTips()
    {
        CloseCodes();
        CloseCard();
    }

    // ---------------------------------------------------------------- the codes while one writes

    /// <summary>Shows what fits at the caret, or closes the list.</summary>
    private void OfferCodes(bool asked, string? typed = null)
    {
        if (_writing || NumbersOf is not null) // the numbers of a comment are being written: Tab goes to the next one
            return;
        var line = Editor.Document.GetLineByOffset(Editor.CaretOffset);
        // Only what a hand types: a number after it, a letter, a point or the space of a setting.
        if (line.Length > 1000 || (typed is not null && (typed.Length != 1 || typed[0] < ' ')) || Editor.TextArea.OverstrikeMode)
        {
            CloseCodes();
            return;
        }
        var list = CodeCompletion.At(Editor.Document.GetText(line), Editor.CaretOffset - line.Offset, DialectOfTab, Tab.Facts?.Wire == true, asked, HelpBook.In(Language.Current));
        if (list is null)
        {
            CloseCodes();
            return;
        }
        Offer(line, list, asked);
    }

    private void Offer(DocumentLine line, CompletionList list, bool asked)
    {
        (_offered, _asked, _wentIntoList) = (list, asked, false);
        CodesHint.Text = list.Settings ? T("Tab writes it, then goes from number to number") : T("Tab writes it, arrows choose, Esc closes");
        CodesList.ItemsSource = list.Items;
        CodesList.SelectedIndex = 0;
        CodesList.ScrollIntoView(0);
        Place(CodesPopup, RectOf(line.Offset + list.Start, Math.Max(1, list.Length)));
        CloseCard();
        CodesPopup.IsOpen = true;
    }

    private void CloseCodes()
    {
        CodesPopup.IsOpen = false;
        _offered = null;
    }

    /// <summary>The caret went elsewhere than one letter on or back.</summary>
    private void CaretLeftTheList()
    {
        if (_offered is null || _writing)
            return;
        var line = Editor.Document.GetLineByOffset(Editor.CaretOffset);
        int at = Editor.CaretOffset - line.Offset;
        if (at < _offered.Start || at > _offered.Start + _offered.Length + 1)
            CloseCodes();
        else if (at < _offered.Start + _offered.Length) // a letter taken back
            Dispatcher.UIThread.Post(() =>
            {
                if (_offered is not null)
                    OfferCodes(_asked);
            });
    }

    /// <summary>
    /// The keys of the list. Enter takes from it only once an arrow went into it: who writes G1 and goes to the next line must not
    /// find G10 there.
    /// </summary>
    private bool KeyInList(KeyEventArgs e)
    {
        if (!CodesPopup.IsOpen || _offered is not { } list)
            return false;
        switch (e.Key)
        {
            case Key.Down or Key.Up or Key.PageDown or Key.PageUp when e.KeyModifiers == KeyModifiers.None:
                int step = e.Key switch { Key.Down => _wentIntoList || list.Items.Count == 1 ? 1 : 0, Key.Up => -1, Key.PageDown => 8, _ => -8 };
                // The first press of the arrow takes the one that is lit already.
                CodesList.SelectedIndex = Math.Clamp(CodesList.SelectedIndex + step, 0, list.Items.Count - 1);
                CodesList.ScrollIntoView(CodesList.SelectedIndex);
                _wentIntoList = true;
                return true;
            case Key.Tab when e.KeyModifiers == KeyModifiers.None:
                WriteChosenCode();
                return true;
            case Key.Enter when e.KeyModifiers == KeyModifiers.None && _wentIntoList:
                WriteChosenCode();
                return true;
            case Key.Escape:
                CloseCodes();
                return true;
            default:
                return false;
        }
    }

    private void Codes_Tapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null)
            WriteChosenCode();
        FocusText();
    }

    private void WriteChosenCode()
    {
        if (_offered is not { } list || CodesList.SelectedItem is not Completion choice)
            return;
        _writing = true;
        var line = Editor.Document.GetLineByOffset(Editor.CaretOffset);
        int start = line.Offset + list.Start;
        string there = Editor.Document.GetText(start, Editor.CaretOffset - start);
        Editor.Document.Replace(start, Editor.CaretOffset - start, choice.Word);
        Editor.CaretOffset = start + choice.Word.Length;
        _writing = false;
        CloseCodes();
        if (choice.Word.Contains("CUTSIGHT", StringComparison.Ordinal) || list.Settings)
        {
            // An example: its numbers are gone through, from the first one that was not there.
            int kept = there.Zip(choice.Word).TakeWhile(c => char.ToUpperInvariant(c.First) == char.ToUpperInvariant(c.Second)).Count();
            _numbersOf = line;
            GoToNumber(n => n.Start + n.Length > list.Start + kept);
        }
    }

    // ---------------------------------------------------------------- the numbers of a comment that was written from the list

    private void Setting_Click(object? sender, RoutedEventArgs e) => WriteSetting();

    /// <summary>The list of the CUTSIGHT comments, for a line of its own.</summary>
    private void WriteSetting()
    {
        CloseTips();
        _numbersOf = null;
        var line = Editor.Document.GetLineByOffset(Editor.CaretOffset);
        if (Editor.Document.GetText(line).Trim().Length > 0)
        {
            Editor.Document.Insert(line.EndOffset, Tab.LineEnd);
            line = line.NextLine;
        }
        Editor.Select(line.EndOffset, 0);
        Editor.CaretOffset = line.EndOffset;
        Editor.TextArea.Caret.BringCaretToView();
        var list = new CompletionList(line.Length, 0, CodeCompletion.Settings(DialectOfTab, Tab.Facts?.Wire == true, HelpBook.In(Language.Current)), Settings: true);
        // Once the menu is gone, which would take it along.
        Dispatcher.UIThread.Post(() =>
        {
            FocusText();
            Offer(line, list, asked: false);
            _wentIntoList = true; // it was asked for by name: Enter takes from it
        }, DispatcherPriority.Background);
    }

    /// <summary>The line whose numbers are being written; null once the caret has left it.</summary>
    private DocumentLine? NumbersOf
    {
        get
        {
            if (_numbersOf is not null && Editor.Document.GetLineByOffset(Editor.CaretOffset) != _numbersOf)
                _numbersOf = null;
            return _numbersOf;
        }
    }

    /// <summary>Tab and Shift+Tab, from number to number; after the last one the caret stands behind the comment.</summary>
    private bool KeyInNumbers(KeyEventArgs e)
    {
        if (NumbersOf is not { } line)
            return false;
        if (e.Key is not Key.Tab)
        {
            if (e.Key is Key.Escape or Key.Enter)
                _numbersOf = null;
            return false;
        }
        int at = (Editor.SelectionLength > 0 ? Editor.SelectionStart : Editor.CaretOffset) - line.Offset;
        if (e.KeyModifiers == KeyModifiers.None)
            GoToNumber(n => n.Start > at || (n.Start == at && Editor.SelectionLength == 0));
        else if (e.KeyModifiers == KeyModifiers.Shift)
            GoToNumber(n => n.Start + n.Length < at, last: true);
        else
            return false;
        return true;
    }

    private void GoToNumber(Func<(int Start, int Length), bool> which, bool last = false)
    {
        if (NumbersOf is not { } line)
            return;
        var numbers = CodeCompletion.NumbersOf(Editor.Document.GetText(line)).Where(which).ToList();
        if (numbers.Count > 0)
        {
            var (start, length) = last ? numbers[^1] : numbers[0];
            Editor.Select(line.Offset + start, length);
        }
        else if (!last)
        {
            _numbersOf = null;
            Editor.Select(line.EndOffset, 0);
        }
    }

    // ---------------------------------------------------------------- what is under the mouse

    private void MouseMoved(Point at)
    {
        if (CardPopup.IsOpen && !_cardFor.Inflate(6).Contains(at))
            LeaveCard();
        else
            _leaving.Stop();
    }

    /// <summary>Time to go over to the card, where a button may be.</summary>
    private void LeaveCard()
    {
        if (CardPopup.IsOpen && !_leaving.IsEnabled)
            _leaving.Start();
    }

    private void CloseCard()
    {
        _leaving.Stop();
        CardPopup.IsOpen = false;
    }

    private bool KeyInCard(KeyEventArgs e)
    {
        if (!CardPopup.IsOpen)
            return false;
        CloseCard();
        return e.Key == Key.Escape;
    }

    /// <summary>What is wrong with the line, and what the code or the setting under the mouse does.</summary>
    internal void ShowCardAt(Point at)
    {
        var view = Editor.TextArea.TextView;
        if (CodesPopup.IsOpen || view.GetPositionFloor(at + view.ScrollOffset) is not { } position)
            return;
        var line = Editor.Document.GetLineByNumber(position.Line);
        string text = Editor.Document.GetText(line);
        int column = position.Column - 1;
        // Beside the end of the line the mouse is on nothing, but on a line that has a problem.
        bool onText = column < text.Length;
        Card.Children.Clear();
        (int Start, int Length) word = (0, Math.Max(1, text.Length));
        if (Tab.Problems.TryGetValue(line, out var problems))
            AddProblems(line.LineNumber - 1, problems);
        if (onText && CodeStyler.CodeAt(text, column) is var (code, start, length) && Explained(code) is { } does)
        {
            if (Card.Children.Count == 0)
                word = (start, length);
            AddCode(code, does, NameOf(code));
        }
        else if (onText && CodeCompletion.SettingAt(text, column, HelpBook.In(Language.Current)) is { } setting)
        {
            AddCode(setting.Word, setting.Text);
        }
        if (Card.Children.Count == 0)
            return;
        OpenCard(line.Offset + word.Start, Math.Min(word.Length, Math.Max(1, text.Length - word.Start)));
    }

    private void OpenCard(int offset, int length)
    {
        var place = RectOf(offset, length);
        _cardFor = place;
        Place(CardPopup, place);
        CardPopup.IsOpen = true;
    }

    private string? Explained(string code) => CodeReference.For(DialectOfTab, Tab.Facts?.Wire == true).TryGetValue(code, out var text) ? text.Local : null;

    private string? NameOf(string code) => CodeReference.Names(DialectOfTab, Tab.Facts?.Wire == true).TryGetValue(code, out var name) ? name.Local : null;

    private void AddProblems(int line, IReadOnlyList<Diagnostic> problems)
    {
        string[]? lines = null;
        foreach (var problem in problems)
        {
            bool error = problem.Severity == DiagnosticSeverity.Error;
            Card.Children.Add(Painted(new TextBlock { Text = problem.Text.Local, TextWrapping = TextWrapping.Wrap, FontSize = 12.5 }, TextBlock.ForegroundProperty, error ? "CodeCardError" : "CodeCardWarning"));
            lines ??= ProgramEditLines();
            if (LineFix.For(lines, line, problem.Message) is not { } fix)
                continue;
            var button = new Button { Theme = (Avalonia.Styling.ControlTheme)Resources["CodeFramed"]!, Content = fix.Name.Local, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 3, 0, 3) };
            button.Click += (_, _) => Do(fix);
            Card.Children.Add(button);
        }

        string[] ProgramEditLines() => Editor.Document.Text.Split(["\r\n", "\n", "\r"], StringSplitOptions.None);
    }

    private void Do(LineFix fix)
    {
        CloseCard();
        if (fix.Line >= Editor.Document.LineCount)
            return;
        var line = Editor.Document.GetLineByNumber(fix.Line + 1);
        Editor.Document.Replace(line.Offset, line.Length, fix.Text.Replace("\n", TextUtilities.GetNewLineFromDocument(Editor.Document, fix.Line + 1)));
        GoToLine(fix.Line + 1);
        FocusText();
    }

    private void AddCode(string code, string does, string? name = null)
    {
        // The table has several codes in one row: the name says which of them it is. Where it says the same, once is enough.
        if (name is not null && does.StartsWith(name, StringComparison.Ordinal))
            name = null;
        var word = new Run(code) { FontFamily = PageParts.Mono, [!TextElement.ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("CodeCardCode") };
        Card.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, FontSize = 12.5, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, Card.Children.Count > 0 ? 6 : 0, 0, 0),
            Inlines = [word, new Run(name is null ? "" : "  " + name)],
        });
        Card.Children.Add(Painted(new TextBlock { Text = does, TextWrapping = TextWrapping.Wrap, FontSize = 12 }, TextBlock.ForegroundProperty, "CodeCardText"));
    }

    /// <summary>All codes of the line of the caret, from its menu.</summary>
    private void ExplainLine()
    {
        var line = Editor.Document.GetLineByOffset(Editor.CaretOffset);
        string text = Editor.Document.GetText(line);
        Card.Children.Clear();
        if (Tab.Problems.TryGetValue(line, out var problems))
            AddProblems(line.LineNumber - 1, problems);
        var told = new HashSet<string>();
        for (int i = 0; i < text.Length; i++)
        {
            if (CodeStyler.CodeAt(text, i) is not var (code, start, length))
                continue;
            if (told.Add(code))
                AddCode(code, Explained(code) ?? T("not in the table of this control"), NameOf(code));
            i = start + length - 1;
        }
        if (Card.Children.Count == 0 && CodeCompletion.SettingAt(text, Math.Max(0, text.IndexOf("CUTSIGHT", StringComparison.OrdinalIgnoreCase)), HelpBook.In(Language.Current)) is { } setting)
            AddCode(setting.Word, setting.Text);
        if (Card.Children.Count == 0)
            Card.Children.Add(PageParts.Text(T("There is no G or M code in this line; what was set before holds on.")));
        // Once the menu is gone, which would take it along.
        Dispatcher.UIThread.Post(() => OpenCard(line.Offset, Math.Max(1, Math.Min(line.Length, 12))), DispatcherPriority.Background);
    }

    /// <summary>Where a part of a line is drawn, in the view of the text.</summary>
    private Rect RectOf(int offset, int length)
    {
        var view = Editor.TextArea.TextView;
        view.EnsureVisualLines();
        var line = Editor.Document.GetLineByOffset(offset);
        Point from = view.GetVisualPosition(new AvaloniaEdit.TextViewPosition(line.LineNumber, offset - line.Offset + 1), VisualYPosition.LineTop) - view.ScrollOffset;
        Point to = view.GetVisualPosition(new AvaloniaEdit.TextViewPosition(line.LineNumber, Math.Min(line.Length, offset - line.Offset + length) + 1), VisualYPosition.LineBottom) - view.ScrollOffset;
        return new Rect(from, new Point(Math.Max(to.X, from.X + 4), Math.Max(to.Y, from.Y + 4)));
    }

    /// <summary>Under these letters, or over them where there is no room.</summary>
    private void Place(Popup popup, Rect at)
    {
        var view = Editor.TextArea.TextView;
        popup.PlacementRect = new Rect(view.TranslatePoint(at.TopLeft, Editor) ?? default, at.Size);
    }
}
