using CutSight.Core.Editing;
using CutSight.Core.GCode;

namespace CutSight.Desktop;

/// <summary>What the templates need to know of the program that is open.</summary>
/// <param name="CanWrite">There is a program to put a template into.</param>
/// <param name="Own">The settings that the program has in comments.</param>
/// <param name="Screen">Those it is shown with, wherever they come from: what a new template can hold.</param>
/// <param name="Chosen">What of them is ticked for a new template at first.</param>
/// <param name="Unapplied">Something was changed on the other parts of the page and not applied.</param>
/// <param name="HasModel">The stock or the fixture is a model, which no comment can hold.</param>
internal sealed record TemplateContext(bool CanWrite, IReadOnlyList<SettingText> Own, IReadOnlyList<SettingText> Screen, IReadOnlySet<SettingsKind> Chosen, bool HasModel, bool Unapplied, Dialect Dialect);

/// <summary>
/// The last part of the setup page: the saved templates. Its first page has three ways, each with a page of its own:
/// one is put into the program, one is changed, or a new one is saved from what is on the screen.
/// </summary>
internal sealed class TemplatePage : SidePage
{
    private enum Task { None, Import, Edit, Save }

    /// <summary>A line of the template that is being changed.</summary>
    private sealed class Line(string text)
    {
        public string Text { get; set; } = text;
    }

    private readonly StackPanel _body;
    private readonly TextBox _name = new() { FontSize = 12 };
    private readonly TextBlock _error = PageParts.Text("", 11.5);
    private readonly HashSet<SettingsKind> _left = [];
    private TemplateContext _context = new(false, [], [], new HashSet<SettingsKind>(), false, false, Dialect.Generic);
    private HashSet<SettingsKind> _saves = [];
    private List<Line> _lines = [];
    private bool _inch, _onlyName, _keepsNamed;
    private Task _task;
    private string? _chosen, _done;

    public TemplatePage()
    {
        _body = Scrolled();
        _error.Foreground = PageParts.Brush(PageParts.Red);
        MainPressed += Do;
        SecondPressed += GoBack;
        _name.WhenTyped(Follow);
        _name.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || !Main.IsEnabled)
                return;
            e.Handled = true;
            Do();
        };
    }

    /// <summary>What the main button waits for on the page that is shown.</summary>
    private event Action? Followed;

    /// <summary>These settings are to be saved under this name, in the units of the program; the answer is why it did not work, or null.</summary>
    public event Func<string, IReadOnlyList<SettingText>, string?>? Saved;

    /// <summary>What was changed on another part and not applied is to be shown.</summary>
    public event Action? UnappliedWanted;

    /// <summary>A template was changed or taken away.</summary>
    public event Action? TemplatesChanged;

    /// <summary>These kinds of settings of a template (its text) are to be put into the program, in the place of the template it names when that is true.</summary>
    public event Action<string, IReadOnlySet<SettingsKind>, bool>? Inserted;

    /// <summary>Only the name of this template is to be written into the program.</summary>
    public event Action<string>? Named;

    /// <summary>The program was read, or changed: what was begun here stays.</summary>
    public void Fill(TemplateContext context)
    {
        _context = context;
        Rebuild();
    }

    /// <summary>Back to the three ways.</summary>
    public void Home()
    {
        (_task, _done) = (Task.None, null);
        Fail(null);
        Rebuild();
    }

    /// <summary>One page back; false when it is the first one.</summary>
    public bool Back()
    {
        if (_task == Task.None)
            return false;
        Home();
        return true;
    }

    public override void GoBack()
    {
        if (!Back())
            Close();
    }

    public void Rebuild()
    {
        Followed = null;
        _body.Children.Clear();
        foreach (var part in new Control[] { _name, _error })
            (part.Parent as Panel)?.Children.Remove(part);
        var names = SettingsTemplates.Names();
        if (names.Count == 0 && _task is Task.Import or Task.Edit)
            _task = Task.None;
        switch (_task)
        {
            case Task.Import: BuildImport(names); break;
            case Task.Edit: BuildEdit(names); break;
            case Task.Save: BuildSave(); break;
            default: BuildHome(names); break;
        }
        _body.Children.Add(_error);
        Follow();
    }

    private void Follow() => Followed?.Invoke();

    private void Add(Control part) => _body.Children.Add(part);

    private void Begin(Task task)
    {
        (_task, _done, _name.Text) = (task, null, "");
        _left.Clear();
        _saves = [.. _context.Chosen];
        Fail(null);
        if (task == Task.Edit)
            Choose(_chosen);
        else
            Rebuild();
    }

    private void Do()
    {
        switch (_task)
        {
            case Task.Import: Import(); break;
            case Task.Edit: _ = SaveChanged(); break;
            case Task.Save: _ = SaveNew(); break;
            case Task.None: UnappliedWanted?.Invoke(); break;
        }
    }

    // ---------------------------------------------------------------- the three ways

    private void BuildHome(IReadOnlyList<string> names)
    {
        Title = null;
        // Closing drops what was set on the other parts and not applied: said here, with the way back to it.
        Buttons(_context.Unapplied ? T("Cancel") : T("Close"), _context.Unapplied ? T("Show it") : null);
        if (_context.Unapplied)
            Add(PageParts.Note(Core.Setup.NoteState.Warning, T("What you changed on the other parts of this page is not applied yet. Cancel drops it.")));
        if (_done is { } done)
            Add(PageParts.Note(Core.Setup.NoteState.Good, done));
        bool none = names.Count == 0;
        string missing = T("No template is saved yet");
        Ask(Task.Import, "TemplateIn", T("Import a template"), none ? missing : T("Puts a saved setup into this program"), !none);
        Ask(Task.Edit, "TemplateEdit", T("Edit a template"), none ? missing : T("Its values, its name, or delete it"), !none);
        Ask(Task.Save, "TemplateNew", T("Save a new template"), _context.Screen.Count == 0 ? T("Nothing is set for this program yet") : T("From the setup of the program that is open"), _context.Screen.Count > 0);
        if (NamedNow is { } named)
            Add(PageParts.Tip(T($"This program takes from the template \"{named}\" what it does not say itself.")));
        else
            Add(PageParts.Tip(T("A template keeps a setup under one name: machine, stock, fixture, zero points and tools.")));

        void Ask(Task task, string picture, string text, string detail, bool can)
        {
            var drawing = PageParts.Picture(picture, 34);
            drawing.Margin = new Thickness(2, 0, 12, 0);
            DockPanel.SetDock(drawing, Dock.Left);
            var row = Row(new DockPanel { Margin = new Thickness(0, 4, 0, 5), Children = { drawing, Lines(text, detail) } }, text, false, () => Begin(task));
            (row.IsEnabled, row.Opacity, row.Margin) = (can, can ? 1 : 0.45, new Thickness(0, 0, 0, 5));
            Add(row);
        }
    }

    /// <summary>The template that the program names already.</summary>
    private string? NamedNow => _context.Own.Where(s => s.Key == SettingsComments.FromTemplate).Select(s => s.Text[SettingsComments.FromTemplate.Length..].Trim(' ', ':', '=')).LastOrDefault();

    // ---------------------------------------------------------------- the list

    private void AddList(IReadOnlyList<string> names, Action<string> chosen)
    {
        _chosen = names.FirstOrDefault(n => string.Equals(n, _chosen, StringComparison.OrdinalIgnoreCase)) ?? names[0];
        foreach (string name in names)
        {
            var kinds = Kinds(name).ToList();
            string? key = Of(name).Select(s => s.Key).FirstOrDefault(k => k is SettingsComments.Clamp or SettingsComments.Vise or SettingsComments.Chuck);
            var picture = PageParts.Picture(key switch { SettingsComments.Clamp => "PartClamp", SettingsComments.Vise => "PartVise", SettingsComments.Chuck => "PartChuck", _ => "PartBlock" }, 26);
            picture.Margin = new Thickness(0, 0, 9, 0);
            DockPanel.SetDock(picture, Dock.Left);
            Add(Row(new DockPanel { Children = { picture, Lines(name, string.Join(", ", kinds.Select(k => NameOf(k.Key, k.Count())))) } }, name, name == _chosen, () => chosen(name)));
        }
    }

    private static IReadOnlyList<SettingText> Of(string name) => SettingsTemplates.Read(name) is { } text ? SettingsComments.Of(text) : [];

    private static IEnumerable<IGrouping<SettingsKind, SettingText>> Kinds(string name) => Of(name).GroupBy(s => SettingsComments.KindOf(s.Key)).OrderBy(g => g.Key);

    // ---------------------------------------------------------------- one into the program

    private void BuildImport(IReadOnlyList<string> names)
    {
        Title = T("Import a template");
        Buttons(T("Cancel"), T("Put into the program"));
        Add(PageParts.Head(T("Which one")));
        AddList(names, name =>
        {
            _chosen = name;
            _left.Clear();
            Rebuild();
        });
        string chosen = _chosen!;
        var line = SettingsComments.ForTemplate(chosen);
        if (line is null)
            _onlyName = false;
        Add(PageParts.Head(T("How it goes in")));
        if (line is not null)
            Add(PageParts.Choice((T("All its values"), !_onlyName, () => How(false)), (T("Only its name"), _onlyName, () => How(true))));
        if (_onlyName)
            BuildName(line!.Value);
        else
            BuildValues(chosen);
        if (_context.Unapplied)
            Add(PageParts.Note(Core.Setup.NoteState.Warning, T("What you changed on the other parts of this page and did not apply is lost.")));
        if (!_context.CanWrite)
            Add(PageParts.Tip(T("There is no program to write into.")));

        void How(bool onlyName)
        {
            _onlyName = onlyName;
            Rebuild();
        }
    }

    private void BuildName(SettingText line)
    {
        string comment = SettingsComments.Comment(line.Text, _context.Dialect);
        Add(PageParts.Tip(T("One comment goes into the program. All that the program does not say itself is taken from the template, and follows it when you edit the template. Your CAM can write this line too: then its programs open with everything set.")));
        Add(PageParts.Code([comment]));
        Add(PageParts.Buttons(PageParts.Button(T("Copy"), () => Copy(comment))));
        // What the program says itself stays, and nobody should wonder why the template does not show.
        var kinds = Kinds(_chosen!).Select(k => k.Key).ToHashSet();
        var stays = _context.Own.Where(s => s.Key != SettingsComments.FromTemplate && kinds.Contains(SettingsComments.KindOf(s.Key))).ToList();
        if (stays.Count > 0)
            Add(PageParts.Note(Core.Setup.NoteState.Warning, T("The program has values of its own, which win over the template:"), Some(stays)));
        Followed += () => Main.IsEnabled = _context.CanWrite;
    }

    private void BuildValues(string name)
    {
        var kinds = Kinds(name).ToList();
        Add(PageParts.Tip(T("Each value goes in as a comment of its own, to be changed in the program afterwards. Untick what you do not want.")));
        foreach (var kind in kinds)
        {
            // Tools and zeros are replaced one by one, a fixture as a whole.
            var had = _context.Own.Where(s => s.Key != SettingsComments.FromTemplate && SettingsComments.KindOf(s.Key) == kind.Key && (kind.Key == SettingsKind.Fixture || kind.Any(k => k.Key == s.Key))).ToList();
            string detail = Some(kind) + (had.Count == 0 ? "" : "\n" + T($"replaces {string.Join(", ", had.Select(h => h.Text))}"));
            Tick(kind.Key, kind.Count(), detail, !_left.Contains(kind.Key), on =>
            {
                if (on)
                    _left.Remove(kind.Key);
                else
                    _left.Add(kind.Key);
            });
        }
        if (NamedNow is { } named)
            Add(PageParts.Check(T($"Take out the line TEMPLATE {named}"), !_keepsNamed, on => _keepsNamed = !on, T("Left in, the program still takes from that template what neither it nor these values say.")));
        Followed += () => Main.IsEnabled = _context.CanWrite && kinds.Exists(k => !_left.Contains(k.Key));
    }

    private void Import()
    {
        if (!_context.CanWrite || _chosen is not { } name)
            return;
        if (_onlyName)
            Named?.Invoke(name);
        else if (SettingsTemplates.Read(name) is { } text)
            Inserted?.Invoke(text, Kinds(name).Select(k => k.Key).Where(k => !_left.Contains(k)).ToHashSet(), !_keepsNamed);
    }

    // ---------------------------------------------------------------- one changed

    private void Choose(string? name)
    {
        var names = SettingsTemplates.Names();
        _chosen = names.FirstOrDefault(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)) ?? names.FirstOrDefault();
        if (_chosen is not null)
        {
            string text = SettingsTemplates.Read(_chosen) ?? "";
            (_name.Text, _inch, _lines) = (_chosen, SettingsComments.IsInch(text), [.. SettingsComments.Of(text).Select(s => new Line(s.Text))]);
        }
        Fail(null);
        Rebuild();
    }

    private void BuildEdit(IReadOnlyList<string> names)
    {
        Title = T("Edit a template");
        Buttons(T("Cancel"), T("Save the changes"));
        Add(PageParts.Head(T("Which one")));
        AddList(names, Choose);
        Add(PageParts.Head(T("Name")));
        ToolTip.SetTip(_name, T("Name of the template"));
        Add(_name);
        var renamed = PageParts.Tip(T("Programs that name the template by its old name will not find it any more."));
        Add(renamed);
        Add(PageParts.Head(T("Its values"), PageParts.Tip(_inch ? T("in inches") : T("in mm"))));
        foreach (var line in _lines)
            AddLine(line);
        Add(PageParts.Buttons(
            PageParts.Button(T("Add a value"), () =>
            {
                _lines.Add(new Line(""));
                Rebuild();
            }, T("Another comment, as it stands in a program after the word CUTSIGHT, e.g. STOCK D60 L40")),
            PageParts.Button(T("Delete the template"), () => Delete(_chosen!))));
        Followed += () =>
        {
            renamed.IsVisible = TemplateName.Find([_chosen!], _name.Written()) is null;
            var said = _lines.Where(l => l.Text.Trim().Length > 0).ToList();
            Main.IsEnabled = NameWritten.Length > 0 && said.Count > 0 && said.TrueForAll(l => SettingsComments.Wrong(l.Text) is null);
        };
    }

    private void AddLine(Line line)
    {
        var why = PageParts.Text("", 11);
        why.Foreground = PageParts.Brush(PageParts.Red);
        var field = new TextBox { Text = line.Text, FontFamily = PageParts.Mono, FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
        var gone = PageParts.Button("✕", () =>
        {
            _lines.Remove(line);
            Rebuild();
        }, T("Take this value out"));
        gone.Margin = new Thickness(5, 0, 0, 0);
        DockPanel.SetDock(gone, Dock.Right);
        field.WhenTyped(() =>
        {
            line.Text = field.Written();
            Check();
            Follow();
        });
        Add(new StackPanel { Margin = new Thickness(0, 0, 0, 5), Children = { new DockPanel { Children = { gone, field } }, why } });
        Check();

        void Check()
        {
            why.Text = line.Text.Trim().Length == 0 ? "" : SettingsComments.Wrong(line.Text)?.Local ?? "";
            why.IsVisible = why.Text.Length != 0;
        }
    }

    private string NameWritten => (_name.Text ?? "").Trim();

    private async System.Threading.Tasks.Task SaveChanged()
    {
        string name = NameWritten, old = _chosen!;
        if (!string.Equals(name, old, StringComparison.OrdinalIgnoreCase) && !await MayReplace(name))
            return;
        var settings = _lines.Select(l => l.Text.Trim()).Where(t => t.Length > 0).Select(t => new SettingText(SettingsComments.KeyOf(t)!, t));
        if (SettingsTemplates.Change(old, name, SettingsComments.AsTemplate(settings, _inch)!) is { } wrong)
        {
            Fail(wrong);
            return;
        }
        Finish(name, T($"The template \"{name}\" is changed."));
        TemplatesChanged?.Invoke();
    }

    private async void Delete(string name)
    {
        if (!await Dialogs.Ask(this, T($"Delete the template \"{name}\"?")))
            return;
        SettingsTemplates.Delete(name);
        Finish(null, T($"The template \"{name}\" is deleted."));
        TemplatesChanged?.Invoke();
    }

    // ---------------------------------------------------------------- a new one

    private void BuildSave()
    {
        Title = T("Save a new template");
        Buttons(T("Cancel"), T("Save"));
        Add(PageParts.Head(T("Name")));
        ToolTip.SetTip(_name, T("Name of the template"));
        Add(_name);
        Add(PageParts.Head(T("What goes into it")));
        Add(PageParts.Tip(T("This is the setup on the screen, also what is not written in the program.")));
        foreach (var kind in _context.Screen.GroupBy(s => SettingsComments.KindOf(s.Key)).OrderBy(g => g.Key))
        {
            Tick(kind.Key, kind.Count(), Some(kind), _saves.Contains(kind.Key), on =>
            {
                if (on)
                    _saves.Add(kind.Key);
                else
                    _saves.Remove(kind.Key);
            });
        }
        if (_context.HasModel)
            Add(PageParts.Tip(T("A model (STEP, STL) cannot be part of a template.")));
        Followed += () => Main.IsEnabled = NameWritten.Length > 0 && Chosen().Count > 0;
    }

    private List<SettingText> Chosen() => [.. _context.Screen.Where(s => _saves.Contains(SettingsComments.KindOf(s.Key)))];

    private async System.Threading.Tasks.Task SaveNew()
    {
        string name = NameWritten;
        if (!await MayReplace(name))
            return;
        if (Saved?.Invoke(name, Chosen()) is { } wrong)
            Fail(wrong);
        else
            Finish(name, T($"The template \"{name}\" is saved."));
    }

    // ---------------------------------------------------------------- parts

    private void Finish(string? name, string done)
    {
        Home();
        (_chosen, _done) = (name, done);
        Rebuild();
    }

    private async Task<bool> MayReplace(string name) => !SettingsTemplates.Names().Contains(name, StringComparer.OrdinalIgnoreCase)
        || await Dialogs.Ask(this, T($"There is a template \"{name}\" already. Replace it?"));

    private void Tick(SettingsKind kind, int count, string detail, bool on, Action<bool> chosen)
    {
        var box = PageParts.Check("", on, now =>
        {
            chosen(now);
            Follow();
        });
        box.Content = Lines(NameOf(kind, count), detail);
        box.Margin = new Thickness(0, 2, 0, 4);
        Add(box);
    }

    private static string Some(IEnumerable<SettingText> kind) => string.Join('\n', kind.Take(4).Select(s => s.Text)) + (kind.Skip(4).Any() ? "\n…" : "");

    private async void Copy(string text)
    {
        if (!await Dialogs.Copy(this, text))
            Fail(T("The clipboard is in use by another program. Try again."));
    }

    private static string NameOf(SettingsKind kind, int count) => kind switch
    {
        SettingsKind.Machine => T("Machine"),
        SettingsKind.Stock => T("Stock"),
        SettingsKind.Fixture => T("Fixture"),
        SettingsKind.Zeros => T($"{count} {count:zero point|zero points}"),
        SettingsKind.Tools => T($"{count} {count:tool|tools}"),
        _ => T("Wire"),
    };

    private void Fail(string? text)
    {
        _error.Text = text ?? "";
        _error.IsVisible = text is not null;
    }

    // ---------------------------------------------------------------- pressed by the test of the page

    internal void OpenImport(string name, bool onlyName)
    {
        (_chosen, _onlyName, _keepsNamed) = (name, onlyName, false);
        Begin(Task.Import);
    }

    internal void OpenEdit(string name)
    {
        _chosen = name;
        Begin(Task.Edit);
    }

    internal void OpenSave(string name)
    {
        Begin(Task.Save);
        _name.Text = name;
    }

    /// <summary>Another text for a line of the template, as typed.</summary>
    internal void Type(string key, string text)
    {
        _lines.First(l => l.Text == key || SettingsComments.KeyOf(l.Text) == key).Text = text;
        Rebuild();
    }

    /// <summary>The main button; false when it cannot be pressed.</summary>
    internal bool Press()
    {
        if (!Main.IsEnabled)
            return false;
        Do();
        return true;
    }
}
