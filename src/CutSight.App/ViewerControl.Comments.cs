using System.IO;
using System.Windows;
using System.Windows.Controls;
using CutSight.Core;
using CutSight.Core.Bridge;
using CutSight.Core.Editing;
using CutSight.Core.Machines;
using CutSight.Core.Toolpaths;

namespace CutSight.App;

/// <summary>The settings written into the program itself, in its CUTSIGHT comments: by Apply in the cards, all at once, or from a template.</summary>
public partial class ViewerControl
{
    /// <summary>There is a program to write into: in Notepad++, or in its file.</summary>
    private bool CanWrite => !string.IsNullOrWhiteSpace(_text) && (EditsInEditor || File.Exists(_textPath));

    /// <summary>Apply in the cards changes the comments of the program, not the settings of the viewer.</summary>
    private bool WritesInProgram => _settings.WriteInProgram && CanWrite;

    private CheckBox[] WriteChecks => [StockWriteCheck, SetupCard.WriteCheck, ToolCard.WriteCheck, FixtureCard.WriteCheck, MachineCard.WriteCheck];

    private void SetUpComments()
    {
        foreach (var check in WriteChecks)
        {
            check.Click += (_, _) =>
            {
                _settings.WriteInProgram = check.IsChecked == true;
                SaveSettings();
                UpdateWriteChecks();
            };
        }
        foreach (var popup in new[] { StockPopup, FixturePopup })
            popup.Opened += (_, _) => UpdateWriteChecks();

        TemplateCard.Saved += name =>
        {
            if (_text is not { } text || SettingsComments.Template(text, _toolpath.InchUnits) is not { } template)
                return T("This program has no CUTSIGHT comments yet. \"Write them all\" in the Edit menu puts them in.");
            return SettingsTemplates.Save(name, template);
        };
        TemplateCard.Inserted += template =>
        {
            TemplatePopup.IsOpen = false;
            Write(SettingsComments.Insert(_text!, _toolpath.Dialect, _toolpath.InchUnits, template));
        };
        TemplateCard.Opened += path =>
        {
            TemplatePopup.IsOpen = false;
            OpenFile(path);
        };
    }

    private void UpdateWriteChecks()
    {
        bool writes = WritesInProgram;
        foreach (var check in WriteChecks)
        {
            check.IsChecked = writes;
            check.IsEnabled = CanWrite;
        }
        static Visibility Shown(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;
        // Kept in the viewer, the values of a card do not count while the program has its own.
        StockFromComment.Visibility = Shown(CamStock is not null || (!writes && _toolpath.Settings?.Stock is not null));
        StockFromComment.Text = CamStock is not null
            ? T($"CAM wrote the stock of this program in {Cam!.Name}, and it wins over the settings of the viewer. A block or a round bar applied here goes into the program, as a CUTSIGHT comment.")
            : T("This program sets its stock in a CUTSIGHT comment, which wins over the choice here. Change or remove the comment to use another one.");
        FixtureCard.FromProgramText.Visibility = Shown(CamFixture is not null || (!writes && FixtureFromProgram));
        FixtureCard.FromProgramText.Text = CamFixture is not null
            ? T($"CAM wrote the fixtures of this program in {Cam!.Name}, and they win over the settings of the viewer. A vise or clamps applied here go into the program, as CUTSIGHT comments, and hold instead of them.")
            : T("This program sets its fixture in CUTSIGHT comments, which win over what is chosen here.");
        ToolCard.ShowWrites();
    }

    /// <summary>Gives these settings of the program these texts and no others; false when it has them already.</summary>
    private bool WriteSettings(IReadOnlyList<SettingText> texts, params string[] keys) =>
        Write(SettingsComments.Set(_text ?? "", _toolpath.Dialect,
            keys.ToDictionary(k => k, k => (IReadOnlyList<string>)[.. texts.Where(t => t.Key == k).Select(t => t.Text)])));

    /// <summary>Puts the comments into Notepad++, or into the file without it. True when the changed program is read again.</summary>
    private bool Write(ProgramEdit edit)
    {
        if (edit.Refusal is { } refusal)
        {
            Say(refusal.Local);
            return false;
        }
        if (edit.IsEmpty)
        {
            Say(T("The program has these settings already."));
            return false;
        }
        if (EditsInEditor)
        {
            _ = Send(_editorRevision!.Value);
            return true;
        }
        try
        {
            string path = _textPath!;
            var file = ProgramFile.Read(File.ReadAllBytes(path));
            if (file.Text != edit.Source)
            {
                MessageBox.Show(T("The file was changed outside CutSight. Open it again first."), "CutSight", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            string text = edit.Apply();
            File.WriteAllBytes(path, file.Write(text));
            Load(text, path);
            Say(T($"Written as CUTSIGHT comments in {Path.GetFileName(path)}."));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            MessageBox.Show(T($"The program could not be saved: {ex.Reason()}"), "CutSight", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        async Task Send(long revision)
        {
            bool sent = await _bridge.SendAsync(EditMessage.For(_textPath ?? "", edit, revision));
            Say(sent ? T("Written in the program as CUTSIGHT comments; Undo in Notepad++ takes it back.") : T("Notepad++ is not connected any more. Nothing was changed."));
        }

        void Say(string text)
        {
            SelectionStatus.ToolTip = SelectionStatus.Text = text;
            _shop.Say(text);
        }
    }

    private void WriteAllItem_Click(object sender, RoutedEventArgs e)
    {
        if (!CanWrite)
            return;
        string control = ControlFor(_path);
        string? machine = MachineProfile.Find(MachinesFor(SavedTool.UseOf(_toolpath)), _toolpath.Settings?.Machine ?? MachineInUse(SavedTool.UseOf(_toolpath)))?.Name;
        Write(SettingsComments.Set(_text!, _toolpath.Dialect, SettingsComments.InUse(_toolpath, OptionsFor(_textPath, CancellationToken.None),
            _stock, Clamping, machine, _toolpath.Settings?.Control ?? (control == ControlChoice.Auto ? null : control))));
    }

    private void TemplatesItem_Click(object sender, RoutedEventArgs e) => OpenFromMenu(TemplatePopup);

    private void Templates_Opened(object? sender, EventArgs e) =>
        TemplateCard.Show(CanWrite, _text is { } text ? SettingsComments.Of(text).Count : 0);
}
