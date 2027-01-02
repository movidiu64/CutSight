using CutSight.Core.Bridge;
using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Toolpaths;

namespace CutSight.Desktop;

/// <summary>The text of the program: that of Notepad++ while it is connected, else the one beside the 3D view, in a window of its own.</summary>
public partial class ViewerControl
{
    private ProgramText? _own;

    private bool NotepadConnected => _bridge is { IsConnected: true };

    /// <summary>The text beside the view is the program: always, but in a window that was opened from Notepad++, and while that is connected.</summary>
    private bool OwnTextInUse => _own is not null && !NotepadConnected;

    private bool HasEditor => NotepadConnected || _own is not null;

    private string NotSent => OwnTextInUse ? T("The text was changed meanwhile. Nothing was changed by this.") : T("Notepad++ is not connected any more. Nothing was changed.");

    internal bool ShowsText => OwnTextInUse && _settings.ShowText;

    internal double TextWidth
    {
        get => _settings.TextWidth;
        set
        {
            _settings.TextWidth = value;
            _saveTimer.Stop();
            _saveTimer.Start();
        }
    }

    /// <summary>The text beside the view is to be shown, or hidden.</summary>
    internal event Action? ShowsTextChanged;

    private void SetUpText(ProgramText? text)
    {
        SaveItem.IsVisible = SaveAsItem.IsVisible = TextItem.IsVisible = TextLine.IsVisible = text is not null;
        if (text is null)
            return;
        _own = text;
        text.Sent += message =>
        {
            if (OwnTextInUse)
                OnBridgeMessage(message);
        };
        text.UnsavedChanged += () =>
        {
            TellTitle();
            if (text.Unsaved)
                LeaveNotepad();
        };
        text.Renamed += KeepUnder;
        if (_bridge is null) // in Notepad++ a "new 1" is still there the next day, here it is another one
            KeepUnder(text.Tab.Name, null, false);
        text.Use(_settings);
        text.SettingsChanged += () =>
        {
            _saveTimer.Stop();
            _saveTimer.Start();
            ShowSettings();
        };
        text.Wished += TakeWish;
        PutTextBesideView(text);
        ShowTextItems();
    }

    /// <summary>What is kept for a program goes along when it gets another name, and is forgotten with one that has no file.</summary>
    private void KeepUnder(string from, string? to, bool keep)
    {
        _toolTable.Rename(from, to, keep);
        if (!_settings.Rename(from, to, keep))
            return;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    /// <summary>
    /// A window of its own: the text lies on the left as a card, like the panels over the view. The floating bar starts over it, at the left
    /// end of the window, and the bar with the time goes below both.
    /// </summary>
    private void PutTextBesideView(ProgramText text)
    {
        var splitter = new GridSplitter { Width = 6, Background = Brushes.Transparent, ResizeDirection = GridResizeDirection.Columns };
        Grid.SetColumn(splitter, 1);
        Middle.Background = ViewHost.Background; // the same behind the text as behind the part
        Middle.Children.Insert(0, text);
        Middle.Children.Insert(1, splitter);
        Body.Children.Remove(BarPlace);
        Grid.SetColumnSpan(BarPlace, 3);
        Middle.Children.Insert(Middle.Children.IndexOf(Body) + 1, BarPlace);
        var place = Middle.ColumnDefinitions[0];
        Middle.ColumnDefinitions[2].MinWidth = 300;
        splitter.DragCompleted += (_, _) => TextWidth = place.ActualWidth;
        ShowsTextChanged += Show;
        Show();

        void Show()
        {
            bool show = ShowsText;
            splitter.IsVisible = text.IsVisible = show;
            place.MinWidth = show ? 120 : 0;
            place.Width = new GridLength(show ? Math.Clamp(TextWidth, 120, 2000) : 0);
        }
    }

    private async Task<bool> SendToEditor(BridgeMessage message)
    {
        if (!OwnTextInUse)
            return _bridge is { } link && await link.SendAsync(message);
        bool done = _own!.Take(message);
        if (done && message is EditMessage && !_settings.ShowText)
            ShowText(true); // changes that wait to be saved are not left out of sight
        return done;
    }

    private void TakeLink(BridgeServer link)
    {
        link.ConnectionChanged += connected => OfLink(() =>
        {
            ShowBridge(connected ? "Notepad++: connected" : "Notepad++: not connected");
            ChangeEditor(connected);
        });
        link.Faulted += _ => OfLink(() => ShowBridge("Notepad++ link in use by another CutSight window; this one connects when it closes."));
        link.MessageReceived += message => OfLink(() => OnBridgeMessage(message));

        void OfLink(Action action) => Dispatcher.UIThread.Post(() =>
        {
            if (_bridge == link)
                action();
        });
    }

    /// <summary>
    /// A window from Notepad++ that stayed open after that one closed, and is worked in now: from here on it is like one that was opened by
    /// itself. A Notepad++ that starts later opens another one, and does not put its program over what is written here.
    /// </summary>
    private void LeaveNotepad()
    {
        if (_bridge is not { IsConnected: false } link || !OwnTextInUse)
            return;
        _bridge = null;
        _ = link.DisposeAsync().AsTask();
        ShowNoLink();
    }

    /// <summary>Nothing speaks of Notepad++ where it has no part.</summary>
    private void ShowNoLink()
    {
        BridgeStatus.IsVisible = BridgeLine.IsVisible = false;
        OpenItem[!BarMenu.DetailProperty] = TExtension.Bind("A program from this computer");
        TextItem[!BarMenu.DetailProperty] = TExtension.Bind("Beside the 3D view");
        FollowEditor[!ToolTip.TipProperty] = TExtension.Bind("The line of the tool is chosen in the text while it moves");
    }

    /// <summary>Notepad++ came or went away: the program is the one that is in front there, or here again.</summary>
    private void ChangeEditor(bool connected)
    {
        if (_own is null)
            return;
        (_editorRevision, _lastSent, _lastOperation) = (null, null, null);
        ShowTextItems();
        ShowsTextChanged?.Invoke();
        if (connected)
            return;
        if (_text is null || _text == _own.Text)
        {
            _own.Tell();
            return;
        }
        // The program that was seen last stays, from its file: what was not saved in Notepad++ was given up there.
        try
        {
            if (File.Exists(_textPath))
                _own.Open(_textPath, ProgramFile.Read(File.ReadAllBytes(_textPath)));
            else
                _own.Open(null, ProgramFile.Read([]) with { Text = _text });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _own.Open(null, ProgramFile.Read([]) with { Text = _text });
        }
    }

    private void ShowTextItems()
    {
        SaveItem.IsEnabled = SaveAsItem.IsEnabled = TextItem.IsEnabled = OwnTextInUse;
        ShowRecentItem();
        TextItem.IsChecked = ShowsText;
        UpdateOnTopButton();
    }

    private void ShowText(bool show)
    {
        _settings.ShowText = show;
        SaveSettings();
        ShowTextItems();
        ShowsTextChanged?.Invoke();
        if (!show)
            ViewHost.Focus();
    }

    private void TextItem_Click(object? sender, RoutedEventArgs e) => ShowText(!_settings.ShowText);

    private async void SaveItem_Click(object? sender, RoutedEventArgs e) => await SaveText();

    private async void SaveAsItem_Click(object? sender, RoutedEventArgs e) => await SaveText(asNew: true);

    private void TellTitle()
    {
        string name = _path is null ? "CutSight" : $"{Path.GetFileName(_path)} – CutSight";
        TitleChanged?.Invoke(OwnTextInUse && _own!.Unsaved ? "* " + name : name);
    }

    private async void TakeWish(TextWish wish)
    {
        switch (wish)
        {
            case TextWish.OpenFile:
                OpenItem_Click(this, new RoutedEventArgs());
                break;
            case TextWish.Save { Tab: { } tab }:
                await SaveText(tab);
                break;
            case TextWish.Save:
                await SaveAll();
                break;
            case TextWish.Close close:
                if (await MayLeaveText(close.Tab))
                {
                    _own!.Close(close.Tab);
                    Remember(close.Tab.Path);
                    ForgetProgram(close.Tab.Path);
                }
                break;
            case TextWish.OpenClosed:
                OpenLastClosed();
                break;
            case TextWish.Run run:
                await RunFrom(run.Line);
                break;
            case TextWish.NextProblem:
                NextError();
                break;
        }
    }

    /// <summary>The simulation goes on from the first line with a move, from this one (zero-based) on.</summary>
    private async Task RunFrom(int line)
    {
        if (_own is not { } text)
            return;
        text.TellTyped();
        while (_parseCancel is not null)
            await Task.Delay(30);
        for (int i = Math.Max(0, line); i < _toolpath.LineCount; i++)
        {
            if (_toolpath.MovesOnLine(i) is not { Count: > 0 } moves)
                continue;
            Pause();
            JumpTo(_timeline.StartOf(moves[0]));
            Play();
            return;
        }
        SelectionStatus.Text = T("There is no move from this line on.");
        ToolTip.SetTip(SelectionStatus, null);
    }

    internal Task<bool> SaveText(bool asNew = false) => _own is null ? Task.FromResult(false) : SaveText(_own.Tab, asNew);

    private async Task SaveAll()
    {
        foreach (var tab in _own!.Tabs.Where(t => t.Unsaved).ToList())
        {
            if (!await SaveText(tab))
                return;
        }
    }

    /// <summary>Writes a program into its file, or into one that is asked for. False when it was not written.</summary>
    private async Task<bool> SaveText(CodeTab tab, bool asNew = false)
    {
        try
        {
            string? path = asNew ? null : tab.Path;
            if (path is null)
            {
                string name = tab.Path is null ? "program.nc" : Path.GetFileName(tab.Path);
                path = await Dialogs.Save(this, T("Save the program"), ProgramFilter, name, ProgramFolder.Exists(tab.Path) ? Path.GetDirectoryName(tab.Path) : null);
                if (path is null)
                    return false;
                if (_own!.TabOf(path) is { } other && other != tab)
                {
                    Dialogs.Show(this, T($"{other.Name} is open in another tab. Close that one first, or choose another name."));
                    return false;
                }
            }
            else if (!tab.FileIsAsKnown() && !await Dialogs.Ask(this, T($"{Path.GetFileName(path)} was changed by another program meanwhile. Replace it with the text shown here?")))
            {
                return false;
            }
            if (tab.Unwritable() is { } letter)
            {
                if (!await Dialogs.Ask(this, T($"The encoding of this file has no place for the letter {letter}. Save it as UTF-8? A control that does not know UTF-8 shows such letters wrong.")))
                    return false;
                tab.UseUtf8();
            }
            bool elsewhere = path != tab.Path;
            _own!.Save(tab, path);
            if (elsewhere)
                Remember(path);
            SelectionStatus.Text = T($"Saved: {path}");
            ToolTip.SetTip(SelectionStatus, path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Dialogs.Show(this, T($"The program could not be saved: {ex.Reason()}"));
            return false;
        }
    }

    /// <summary>Asks what to do with changes that are not saved, before the window closes. False: it stays.</summary>
    internal async Task<bool> MayLeaveText()
    {
        if (_asksToLeave)
            return false; // the question is there already, and its answer counts for the one who asked first
        _asksToLeave = true;
        try
        {
            foreach (var tab in _own?.Tabs.Where(t => t.Unsaved).ToList() ?? [])
            {
                if (!await MayLeaveText(tab))
                    return false;
            }
            return true;
        }
        finally
        {
            _asksToLeave = false;
        }
    }

    private bool _asksToLeave;

    private async Task<bool> MayLeaveText(CodeTab tab)
    {
        if (!tab.Unsaved)
            return true;
        _own!.Select(tab); // the one that is asked about is seen
        return await Dialogs.Choose(this, T($"{tab.Name} has changes that are not saved."), T("Save"), T("Do not save"), T("Cancel")) switch
        {
            0 => await SaveText(tab),
            1 => true,
            _ => false,
        };
    }

    internal bool TextIsUnsaved => _own?.Tabs.Any(t => t.Unsaved) == true;

    private bool _looksAtFiles;

    /// <summary>
    /// The window is in front again: a program that was written anew meanwhile, by a post-processor or another editor, is read again.
    /// Changes made here are given up only after a yes, and Undo has them still. So is the program in front when a subprogram was written anew.
    /// </summary>
    internal async Task LookAtFiles()
    {
        if (_looksAtFiles)
            return;
        _looksAtFiles = true;
        try
        {
            foreach (var tab in OwnTextInUse ? _own!.Tabs.ToList() : [])
            {
                ProgramFile? file;
                try
                {
                    file = tab.WrittenByOthers();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue; // still being written: next time
                }
                if (file is null || (tab.Unsaved && !await Dialogs.Ask(this, T($"{tab.Name} was changed by another program. Read it again? Your changes here go, and Undo brings them back."))))
                    continue;
                _own.Retake(tab, file);
                SelectionStatus.Text = T($"{tab.Name} was changed by another program and read again.");
                ToolTip.SetTip(SelectionStatus, tab.Path);
            }
        }
        finally
        {
            _looksAtFiles = false;
        }
        await LookAtSubprograms();
    }

    private async Task LookAtSubprograms()
    {
        // Looked for beside the window: the folder may be on a slow drive.
        if (_parseCancel is not null || _subprograms is not { } files || await Task.Run(files.Changed) is not { } name || !ReferenceEquals(files, _subprograms))
            return;
        _subprograms = null; // asked for once; the program that is read now has its own
        Reload();
        while (_parseCancel is not null)
            await Task.Delay(30);
        SelectionStatus.Text = T($"{name} was changed by another program and read again.");
        ToolTip.SetTip(SelectionStatus, null);
    }

    // ---------------------------------------------------------------- what the text shows of the program

    /// <summary>The operations with their colours, and how the program was read.</summary>
    private void ShowInText(IReadOnlyList<OperationRow> rows)
    {
        if (!OwnTextInUse || _parseCancel is not null)
            return;
        var operations = new List<CodeOperation>(rows.Count);
        for (int i = 0; i < rows.Count; i++)
        {
            var operation = rows[i].Operation;
            var (first, last) = operation.LastProgramMove >= 0 ? Operation.LinesOf(_toolpath.Operations, i, _toolpath.ProgrammedMoves) : (operation.StartLine, operation.StartLine);
            operations.Add(new CodeOperation(first, last, operation.Tool, rows[i].Brush, $"{operation.Number}  {rows[i].Title.Replace("  ", " ")}"));
        }
        _own!.Take(new CodeFacts(operations, _toolpath.Dialect, _toolpath.IsWireEdm, ControlChoice.ReadAs(_toolpath)));
    }

    /// <summary>Keys that work in the text and in the 3D view alike.</summary>
    internal void TextKey(KeyEventArgs e)
    {
        if (_own is null || e.Handled)
            return;
        switch (e.Key, e.KeyModifiers)
        {
            case (Key.S, KeyModifiers.Control) when OwnTextInUse: _ = SaveText(); break;
            case (Key.S, KeyModifiers.Control | KeyModifiers.Alt) when OwnTextInUse: _ = SaveText(asNew: true); break;
            case (Key.S, KeyModifiers.Control | KeyModifiers.Shift) when OwnTextInUse: _ = SaveAll(); break;
            case (Key.O, KeyModifiers.Control): OpenItem_Click(this, e); break;
            case (Key.F8, KeyModifiers.None): NextError(); break;
            case (Key.F1, KeyModifiers.None): ToggleHelp(); break;
            default:
                if (!ShowsText || !_own.TakeKey(e.Key, e.KeyModifiers))
                    return;
                break;
        }
        e.Handled = true;
    }

    // ---------------------------------------------------------------- without OpenGL

    private void SetUpGraphics()
    {
        View.GraphicsKnown += () => (NoGraphics.IsVisible, NoGraphics.Text) =
            (View.Graphics == "", T("There is no 3D view: this computer has no OpenGL 3.3 for this window."));
        View.GraphicsEnds += lost =>
        {
            if (lost)
                _renderer.Forget();
            else
                _renderer.Dispose();
        };
        DispatcherTimer.RunOnce(View.GiveUpWithoutGraphics, TimeSpan.FromSeconds(5));
    }
}
