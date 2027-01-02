using System.IO;
using CutSight.Core;
using CutSight.Core.Bridge;
using CutSight.Core.Editing;
using CutSight.Core.Machines;
using CutSight.Core.Machining;
using CutSight.Core.Setup;
using CutSight.Core.Toolpaths;

namespace CutSight.Desktop;

/// <summary>The settings written into the program itself, in its CUTSIGHT comments: by Apply in the cards, all at once, or from a template.</summary>
public partial class ViewerControl
{
    /// <summary>There is a program to write into: in Notepad++, or in its file.</summary>
    private bool CanWrite => !string.IsNullOrWhiteSpace(_text) && (EditsInEditor || File.Exists(_textPath));

    /// <summary>Apply in the cards changes the comments of the program, not the settings of the viewer.</summary>
    private bool WritesInProgram => _settings.WriteInProgram && CanWrite;

    private CheckBox[] WriteChecks => [_setup.WriteCheck, SetupCard.WriteCheck, ToolCard.WriteCheck, MachineCard.WriteCheck];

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

        _templates.Saved += (name, settings) =>
        {
            if (SettingsComments.AsTemplate(settings, _toolpath.InchUnits) is not { } template)
                return T("Nothing is chosen for the template.");
            if (SettingsTemplates.Save(name, template) is { } wrong)
                return wrong;
            FollowTemplate();
            return null;
        };
        _templates.TemplatesChanged += FollowTemplate;
        _templates.UnappliedWanted += () =>
        {
            var (stock, fixture, _) = SetupChanges();
            _setup.Show(stock ? SetupStep.Stock : fixture ? SetupStep.Fixture : SetupStep.Zero);
        };
        _templates.Named += name =>
        {
            CloseSide();
            if (SettingsComments.ForTemplate(name) is { } setting)
                WriteSettings([setting], SettingsComments.FromTemplate);
        };
        _templates.Inserted += (template, kinds, insteadOfNamed) =>
        {
            var edit = SettingsComments.Insert(_text!, _toolpath.Dialect, _toolpath.InchUnits, template, kinds, insteadOfNamed);
            CloseSide();
            Write(edit);
        };
    }

    /// <summary>The templates have changed: a program that names one is read again.</summary>
    private void FollowTemplate()
    {
        if (_text is { } text && SettingsComments.Of(text).Any(s => s.Key == SettingsComments.FromTemplate))
            Reload();
    }

    private void UpdateWriteChecks()
    {
        bool writes = WritesInProgram;
        foreach (var check in WriteChecks)
        {
            check.IsChecked = writes;
            check.IsEnabled = CanWrite;
        }
        _setup.ShowLines();
        ToolCard.ShowWrites();
    }

    /// <summary>The comments of the program win over what is kept in the viewer, so what they hold is changed there, or not at all.</summary>
    private string? HeldByProgram(SetupStep step) => CanWrite || HoldsInProgram(step) ? null : step switch
    {
        SetupStep.Stock when OwnInProgram(step) => T("This program has its own stock in a CUTSIGHT comment, which wins over what is kept in the viewer, and it cannot be written into now."),
        SetupStep.Fixture when OwnInProgram(step) => T("This program has its own fixture in CUTSIGHT comments, which win over what is kept in the viewer, and it cannot be written into now."),
        _ => null,
    };

    /// <summary>The program sets this itself. Kept in the viewer, another value would not count: Apply changes the comment, also when nothing else is written.</summary>
    private bool OwnInProgram(SetupStep step) => step switch
    {
        SetupStep.Stock => _toolpath.Settings?.SetsStock == true,
        SetupStep.Fixture => FixtureFromProgram,
        SetupStep.Zero => _toolpath.Settings?.WorkOffsets is { Count: > 0 },
        _ => false,
    };

    /// <summary>
    /// CAM wrote this beside the program, or a template that the program names has it. Both win over the settings of the viewer: what differs
    /// from them can only stand in the program.
    /// </summary>
    private bool HoldsInProgram(SetupStep step) => step switch
    {
        SetupStep.Stock => Cam?.Stock is not null || _toolpath.Settings?.StockFromTemplate == true,
        SetupStep.Fixture => Cam?.Fixture is not null || _toolpath.Settings?.FixtureFromTemplate == true,
        _ => false,
    };

    /// <summary>Where it stands then: the name of the template, or of the CAM folder.</summary>
    private string HolderOf(SetupStep step) =>
        (step == SetupStep.Stock ? _toolpath.Settings?.StockFromTemplate : _toolpath.Settings?.FixtureFromTemplate) == true ? T($"the template \"{_toolpath.Settings!.Template}\"") : Cam?.Name ?? T("the CUTSIGHT comment of the program");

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
                Dialogs.Show(this, T("The file was changed outside CutSight. Open it again first."));
                return false;
            }
            string text = edit.Apply();
            ProgramFile.WriteWhole(path, file.Write(text));
            Load(text, path);
            Say(T($"Written as CUTSIGHT comments in {Path.GetFileName(path)}."));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Dialogs.Show(this, T($"The program could not be saved: {ex.Reason()}"));
            return false;
        }

        async Task Send(long revision)
        {
            bool sent = await SendToEditor(EditMessage.For(_textPath ?? "", edit, revision));
            Say(!sent ? NotSent : OwnTextInUse ? T("Written in the program as CUTSIGHT comments; Undo in the text takes it back.")
                : T("Written in the program as CUTSIGHT comments; Undo in Notepad++ takes it back."));
        }

        void Say(string text)
        {
            ToolTip.SetTip(SelectionStatus, SelectionStatus.Text = text);
            _shop.Say(text);
        }
    }

    private void WriteAllItem_Click(object sender, RoutedEventArgs e)
    {
        if (CanWrite)
            Write(SettingsComments.Set(_text!, _toolpath.Dialect, SettingsInUse(_stock, Clamping)));
    }

    /// <summary>All that the program is shown with, as comments.</summary>
    private IReadOnlyList<SettingText> SettingsInUse(StockBox? stock, SimpleFixture fixture)
    {
        string control = ControlFor(_path);
        string? machine = MachineProfile.Find(MachinesFor(SavedTool.UseOf(_toolpath)), _toolpath.Settings?.Machine ?? MachineInUse(SavedTool.UseOf(_toolpath)))?.Name;
        return SettingsComments.InUse(_toolpath, OptionsFor(_textPath, CancellationToken.None),
            stock, fixture, machine, _toolpath.Settings?.Control ?? (control == ControlChoice.Auto ? null : control));
    }

    /// <summary>The last part of the setup page.</summary>
    private TemplatePage _templates => _setup.Templates;

    private void ShowTemplates()
    {
        // What the part comes from is for this program alone, and no template.
        IReadOnlyList<SettingText> own = _text is { } text ? [.. SettingsComments.Of(text).Where(s => !SettingsComments.NamesEarlier(s))] : [];
        // The view shows what was changed on the other parts of the page, also before Apply.
        var draft = _setup.Draft;
        var (stock, fixture, offsets) = SetupChanges();
        var screen = SettingsComments.OnScreen(SettingsInUse(stock ? draft!.Stock : _stock, fixture ? draft!.Fixture : Clamping), own).Where(s => !SettingsComments.NamesEarlier(s)).ToList();
        foreach (int code in offsets)
        {
            screen.RemoveAll(s => s.Key == SettingsComments.OffsetKey(code));
            if (_setup.Offsets.TryGetValue(code, out var at))
                screen.Add(SettingsComments.For(code, at, _toolpath.InchUnits, _toolpath.IsTurning));
        }
        // An estimated stock, the zeros and the tools are mostly those of one program: they are only chosen when it says them itself.
        var chosen = screen.Select(s => SettingsComments.KindOf(s.Key)).Where(k => k switch
        {
            SettingsKind.Stock => StockIsManual || _toolpath.Settings?.SetsStock == true || (stock && draft!.Source != StockSource.Automatic) || own.Any(s => s.Key == SettingsComments.Stock),
            SettingsKind.Zeros when offsets.Count > 0 => true,
            SettingsKind.Zeros or SettingsKind.Tools => own.Any(s => SettingsComments.KindOf(s.Key) == k),
            _ => true,
        });
        _templates.Fill(new(CanWrite, own, screen, chosen.ToHashSet(), KeptStock?.Model is not null || FixtureStlPath is not null, stock || fixture || offsets.Count > 0, _toolpath.Dialect));
    }
}
