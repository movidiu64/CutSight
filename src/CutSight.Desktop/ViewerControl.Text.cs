using CutSight.Core.Bridge;
using CutSight.Core.Editing;

namespace CutSight.Desktop;

/// <summary>The text of the program: that of Notepad++ while it is connected, else the one beside the 3D view, in a window of its own.</summary>
public partial class ViewerControl
{
    private ProgramText? _own;

    /// <summary>The text beside the view is the program. Notepad++ comes before it.</summary>
    private bool OwnTextInUse => _own is not null && !_bridge.IsConnected;

    private bool HasEditor => _bridge.IsConnected || _own is not null;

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
        text.UnsavedChanged += TellTitle;
        DragDrop.SetAllowDrop(text, true);
        text.AddHandler(DragDrop.DragOverEvent, OnDragOver, RoutingStrategies.Tunnel);
        text.AddHandler(DragDrop.DropEvent, OnDrop, RoutingStrategies.Tunnel);
        ShowTextItems();
    }

    private async Task<bool> SendToEditor(BridgeMessage message)
    {
        if (!OwnTextInUse)
            return await _bridge.SendAsync(message);
        bool done = _own!.Take(message);
        if (done && message is EditMessage && !_settings.ShowText)
            ShowText(true); // changes that wait to be saved are not left out of sight
        return done;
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
        if (_own.Unsaved || _text is null)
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
        TextItem.IsChecked = ShowsText;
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

    /// <summary>Writes the text beside the view into its file, or into one that is asked for. False when it was not written.</summary>
    internal async Task<bool> SaveText(bool asNew = false)
    {
        if (_own is not { } text)
            return false;
        try
        {
            string? path = asNew ? null : text.Path;
            if (path is null)
            {
                string name = text.Path is null ? "program.nc" : Path.GetFileName(text.Path);
                path = await Dialogs.Save(this, T("Save the program"), ProgramFilter, name, HasFolder(text.Path) ? Path.GetDirectoryName(text.Path) : null);
                if (path is null)
                    return false;
            }
            else if (!text.FileIsAsKnown() && !await Dialogs.Ask(this, T($"{Path.GetFileName(path)} was changed by another program meanwhile. Replace it with the text shown here?")))
            {
                return false;
            }
            if (text.Unwritable() is { } letter)
            {
                if (!await Dialogs.Ask(this, T($"The encoding of this file has no place for the letter {letter}. Save it as UTF-8? A control that does not know UTF-8 shows such letters wrong.")))
                    return false;
                text.UseUtf8();
            }
            text.Save(path);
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

    /// <summary>Asks what to do with changes that are not saved, before the text goes. False: it stays.</summary>
    internal async Task<bool> MayLeaveText()
    {
        if (_own is not { Unsaved: true } text)
            return true;
        string name = text.Path is null ? T("The program") : Path.GetFileName(text.Path);
        return await Dialogs.Choose(this, T($"{name} has changes that are not saved."), T("Save"), T("Do not save"), T("Cancel")) switch
        {
            0 => await SaveText(),
            1 => true,
            _ => false,
        };
    }

    internal bool TextIsUnsaved => _own is { Unsaved: true };

    /// <summary>Ctrl+S and Ctrl+O work in the text too.</summary>
    internal void TextKey(KeyEventArgs e)
    {
        if (_own is null || e.Handled)
            return;
        switch (e.Key, e.KeyModifiers)
        {
            case (Key.S, KeyModifiers.Control) when OwnTextInUse: _ = SaveText(); break;
            case (Key.S, KeyModifiers.Control | KeyModifiers.Shift) when OwnTextInUse: _ = SaveText(asNew: true); break;
            case (Key.O, KeyModifiers.Control): OpenItem_Click(this, e); break;
            default: return;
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
