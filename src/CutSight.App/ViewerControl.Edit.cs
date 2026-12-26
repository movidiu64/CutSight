using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CutSight.Core.Bridge;
using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Toolpaths;
using Microsoft.Win32;

namespace CutSight.App;

/// <summary>The Edit menu: what a tool would change is worked out in the background and shown; Apply puts it into Notepad++ or a file.</summary>
public partial class ViewerControl
{
    private CancellationTokenSource? _editCancel;

    private bool EditsInEditor => _editorRevision is not null && _bridge.IsConnected;

    private void EditItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string tag } || !Enum.TryParse<EditTool>(tag, out var tool))
            return;
        OpenEdit(tool);
    }

    private readonly EditPage _edit = new();

    private bool EditIsOpen => _side == SidePageKind.Edit;

    private void SetUpEditPage()
    {
        _edit.SettingsChanged += UpdateEdit;
        _edit.LineChosen += line => HighlightLine(line, fromEditor: false);
        _edit.Applied += ApplyEdit;
    }

    private void OpenEdit(EditTool tool)
    {
        StopSimulation();
        _edit.Open(tool);
        OpenSide(SidePageKind.Edit);
        UpdateEdit();
    }

    private void CloseEdit()
    {
        _editCancel?.Cancel();
        _renderer.SetGhost(null);
        ViewHost.Focus();
    }

    /// <summary>The program, how it is read or the tool's settings changed: works the edit out again.</summary>
    private async void UpdateEdit()
    {
        _editCancel?.Cancel();
        if (!EditIsOpen)
            return;
        _edit.SetTarget(EditsInEditor, _toolpath.InchUnits);
        _edit.SetTools([.. _toolpath.Operations.Select(o => o.Tool).Where(t => t > 0).Distinct().Order()]);
        if (_text is not { } text || string.IsNullOrWhiteSpace(text))
        {
            ShowGhost(null);
            _edit.Fail("There is no program to edit.");
            return;
        }
        if (_edit.Job() is not { } job)
        {
            ShowGhost(null);
            return;
        }
        _edit.Working();
        using var cancel = new CancellationTokenSource();
        _editCancel = cancel;
        try
        {
            await Task.Delay(200, cancel.Token); // a number is still being typed
            var options = OptionsFor(_textPath, cancel.Token);
            bool moves = _edit.MovesPath;
            var (edit, rows, path) = await Task.Run(() =>
            {
                var result = job(text, options);
                return (result, EditRow.For(result), moves && result.Refusal is null && result.Lines.Count > 0 ? Interpreter.Run(result.Apply(), options) : null);
            }, cancel.Token);
            if (cancel.IsCancellationRequested)
                return;
            _edit.Show(edit, rows);
            ShowGhost(path);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (!cancel.IsCancellationRequested)
                _edit.Fail($"This could not be worked out: {ex.Reason()}");
        }
        finally
        {
            if (ReferenceEquals(_editCancel, cancel))
                _editCancel = null;
        }
    }

    /// <summary>Where the program would go after the edit, over the path as it is.</summary>
    private void ShowGhost(Toolpath? path)
    {
        _renderer.SetGhost(path);
        View.InvalidateVisual();
    }

    private async void ApplyEdit()
    {
        if (_edit.Edit is not { } edit || edit.Source != _text)
            return;
        if (EditsInEditor)
        {
            // Closed first: the changed program comes back, and a shift must not be worked out on it again.
            long revision = _editorRevision!.Value;
            CloseSide();
            bool sent = await _bridge.SendAsync(EditMessage.For(_textPath ?? "", edit, revision));
            SelectionStatus.Text = sent ? T($"{Lines(edit)} sent to Notepad++; Undo there takes it back.") : T("Notepad++ is not connected any more. Nothing was changed.");
        }
        else if (SaveEdited(edit) is { } path)
        {
            CloseSide();
            OpenFile(path);
            SelectionStatus.Text = T($"{Lines(edit)} changed, saved to {path}");
        }
        SelectionStatus.ToolTip = SelectionStatus.Text;

        static LocalText Lines(ProgramEdit edit) => $"{edit.Lines.Count} {edit.Lines.Count:line|lines}";
    }

    /// <summary>Without Notepad++: the changed program in a file, written as the original is (encoding, line ends).</summary>
    private string? SaveEdited(ProgramEdit edit)
    {
        string? source = _textPath;
        var dialog = new SaveFileDialog
        {
            Title = T("Save the changed program"),
            FileName = source is null ? "program.nc" : $"{Path.GetFileNameWithoutExtension(source)}-edited{Path.GetExtension(source)}",
            InitialDirectory = HasFolder(source) ? Path.GetDirectoryName(source) : null,
            Filter = ProgramFilter,
            OverwritePrompt = true,
        };
        var owner = Window.GetWindow(this);
        if ((owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner)) != true)
            return null;
        try
        {
            var original = source is not null && File.Exists(source) ? ProgramFile.Read(File.ReadAllBytes(source)) : null;
            // The file as it is now, if it is still the program shown; otherwise what is shown.
            var form = original is not null && original.Text == edit.Source ? original : ProgramFile.Read([]);
            File.WriteAllBytes(dialog.FileName, form.Write(edit.Apply()));
            return dialog.FileName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            MessageBox.Show(T($"The program could not be saved: {ex.Reason()}"), "CutSight", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
    }
}
