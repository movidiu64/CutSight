using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CutSight.Core.Editing;
using CutSight.Core.GCode;

namespace CutSight.App;

/// <summary>The saved templates of settings: what is in each, what of it goes into the program, and a new one saved from the program.</summary>
internal sealed class TemplatePage : SidePage
{
    private readonly StackPanel _body;
    private readonly TextBox _name = new() { FontSize = 12 };
    private readonly TextBlock _error = PageParts.Text("", 11.5);
    private readonly HashSet<SettingsKind> _left = [];
    private string? _chosen;
    private bool _canWrite;
    private IReadOnlyList<SettingText> _own = [], _screen = [];
    private HashSet<SettingsKind> _saves = [];
    private bool _hasModel;

    public TemplatePage()
    {
        _body = Scrolled();
        _error.Foreground = PageParts.Brush("#FF6B6B");
        MainPressed += Insert;
        SecondPressed += Close;
        _name.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter)
                return;
            e.Handled = true;
            Save();
        };
    }

    /// <summary>These settings are to be saved under this name; the answer is why it did not work, or null.</summary>
    public event Func<string, IReadOnlyList<SettingText>, string?>? Saved;

    /// <summary>A template is gone.</summary>
    public event Action? Deleted;

    /// <summary>Only the name of this template is to be written into the program.</summary>
    public event Action<string>? Named;

    /// <summary>These kinds of settings of a template (its text) are to be put into the program.</summary>
    public event Action<string, IReadOnlySet<SettingsKind>>? Inserted;

    /// <summary>The file of a template is to be opened as a program.</summary>
    public event Action<string>? Opened;

    /// <param name="canWrite">There is a program to put a template into.</param>
    /// <param name="own">The settings that the program has in comments.</param>
    /// <param name="screen">Those it is shown with, wherever they come from: what a new template can hold.</param>
    /// <param name="saves">What of them is chosen for a new template at first.</param>
    /// <param name="hasModel">The stock or the fixture is a model, which no comment can hold.</param>
    public void Show(bool canWrite, IReadOnlyList<SettingText> own, IReadOnlyList<SettingText> screen, HashSet<SettingsKind> saves, bool hasModel)
    {
        (_canWrite, _own, _screen, _saves, _hasModel) = (canWrite, own, screen, saves, hasModel);
        Fail(null);
        Rebuild();
    }

    public void Rebuild()
    {
        Title = T("Templates of settings");
        Buttons(T("Cancel"), T("Put into the program"));
        _body.Children.Clear();
        var names = SettingsTemplates.Names();
        _chosen = names.FirstOrDefault(n => string.Equals(n, _chosen, StringComparison.OrdinalIgnoreCase)) ?? names.FirstOrDefault();
        if (names.Count == 0)
            _body.Children.Add(PageParts.Tip(T("No template is saved yet. A template keeps a setup under one name: machine, stock, vise, clamps, tools… to be used for other programs.")));
        foreach (string name in names)
        {
            var kinds = Of(name).Select(s => s.Key == SettingsComments.Clamp ? "PartClamp" : s.Key == SettingsComments.Vise ? "PartVise" : s.Key == SettingsComments.Chuck ? "PartChuck" : null).OfType<string>();
            var picture = PageParts.Picture(kinds.FirstOrDefault() ?? "PartBlock", 26);
            picture.Margin = new Thickness(0, 0, 9, 0);
            DockPanel.SetDock(picture, Dock.Left);
            _body.Children.Add(Row(new DockPanel { Children = { picture, Lines(name, string.Join(", ", Kinds(name).Select(k => NameOf(k.Key, k.Count())))) } }, name, name == _chosen, () =>
            {
                (_chosen, _) = (name, _left.RemoveWhere(_ => true));
                Rebuild();
            }));
        }
        if (_chosen is { } chosen)
            ShowWhat(chosen);
        else
            Main.IsEnabled = false;

        _body.Children.Add(PageParts.Head(T("Save the setup on the screen")));
        if (_screen.Count == 0)
        {
            _body.Children.Add(PageParts.Tip(T("Nothing is set for this program yet.")));
        }
        else
        {
            var save = PageParts.Button(T("Save"), Save);
            save.Margin = new Thickness(6, 0, 0, 0);
            DockPanel.SetDock(save, Dock.Right);
            if (_name.Parent is Panel old)
                old.Children.Remove(_name);
            _name.ToolTip = T("Name of the template");
            foreach (var kind in _screen.GroupBy(s => SettingsComments.KindOf(s.Key)).OrderBy(g => g.Key))
            {
                var box = PageParts.Check("", _saves.Contains(kind.Key), on =>
                {
                    if (on)
                        _saves.Add(kind.Key);
                    else
                        _saves.Remove(kind.Key);
                    save.IsEnabled = _saves.Count > 0;
                });
                box.Content = Lines(NameOf(kind.Key, kind.Count()), Some(kind));
                box.Margin = new Thickness(0, 2, 0, 4);
                _body.Children.Add(box);
            }
            save.IsEnabled = _saves.Count > 0;
            _body.Children.Add(new DockPanel { Margin = new Thickness(0, 4, 0, 0), Children = { save, _name } });
            if (_hasModel)
                _body.Children.Add(PageParts.Tip(T("A model (STEP, STL) cannot be part of a template.")));
        }
        if (_error.Parent is Panel before)
            before.Children.Remove(_error);
        _body.Children.Add(_error);
    }

    private static IReadOnlyList<SettingText> Of(string name) => SettingsTemplates.Read(name) is { } text ? SettingsComments.Of(text) : [];

    private static IEnumerable<IGrouping<SettingsKind, SettingText>> Kinds(string name) => Of(name).GroupBy(s => SettingsComments.KindOf(s.Key)).OrderBy(g => g.Key);

    private void ShowWhat(string name)
    {
        var kinds = Kinds(name).ToList();
        _body.Children.Add(PageParts.Head(T("What goes into the program")));
        foreach (var kind in kinds)
        {
            var had = _own.Where(s => SettingsComments.KindOf(s.Key) == kind.Key).ToList();
            // Tools and zeros are replaced one by one, a fixture as a whole.
            int replaced = kind.Key == SettingsKind.Fixture ? had.Count : had.Count(h => kind.Any(s => s.Key == h.Key));
            string instead = replaced == 0 ? T("the program has none") : T($"replaces {string.Join(", ", had.Where(h => kind.Key == SettingsKind.Fixture || kind.Any(s => s.Key == h.Key)).Select(h => h.Text))}");
            var box = PageParts.Check("", !_left.Contains(kind.Key), on =>
            {
                if (on)
                    _left.Remove(kind.Key);
                else
                    _left.Add(kind.Key);
                Follow();
            });
            box.Content = Lines(NameOf(kind.Key, kind.Count()), Some(kind) + "\n" + instead);
            box.Margin = new Thickness(0, 2, 0, 4);
            _body.Children.Add(box);
        }
        _body.Children.Add(PageParts.Buttons(
            PageParts.Button(T("Open…"), () => Opened?.Invoke(SettingsTemplates.PathOf(name)), T("Opens the template as a program, to change its numbers")),
            PageParts.Button(T("Delete"), () => Delete(name))));
        if (SettingsComments.ForTemplate(name) is { } line)
        {
            string comment = SettingsComments.Comment(line.Text, Dialect.Generic);
            _body.Children.Add(PageParts.Head(T("Or only its name")));
            _body.Children.Add(PageParts.Tip(T("With this comment a program takes from the template all that it does not say itself. When your CAM writes it into its programs, they open with everything set.")));
            _body.Children.Add(PageParts.Code([comment]));
            var put = PageParts.Button(T("Put this line in"), () => Named?.Invoke(name));
            put.IsEnabled = _canWrite;
            _body.Children.Add(PageParts.Buttons(PageParts.Button(T("Copy"), () => Copy(comment)), put));
        }
        Follow();

        void Follow() => Main.IsEnabled = _canWrite && kinds.Exists(k => !_left.Contains(k.Key));
    }

    private static string Some(IEnumerable<SettingText> kind) => string.Join('\n', kind.Take(4).Select(s => s.Text)) + (kind.Skip(4).Any() ? "\n…" : "");

    private void Copy(string text)
    {
        try
        {
            Clipboard.SetText(text);
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            Fail(T("The clipboard is in use by another program. Try again."));
        }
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

    private void Insert()
    {
        if (_canWrite && _chosen is { } name && SettingsTemplates.Read(name) is { } text)
            Inserted?.Invoke(text, Kinds(name).Select(k => k.Key).Where(k => !_left.Contains(k)).ToHashSet());
    }

    private void Delete(string name)
    {
        if (MessageBox.Show(T($"Delete the template \"{name}\"?"), "CutSight", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        SettingsTemplates.Delete(name);
        Deleted?.Invoke();
        Rebuild();
    }

    /// <summary>As typed and saved by hand, for the test of the page.</summary>
    internal void SaveAs(string name)
    {
        _name.Text = name;
        Save();
    }

    private void Save()
    {
        string name = _name.Text.Trim();
        string? wrong = name.Length == 0 ? T("Give the template a name.") : null;
        if (wrong is null && SettingsTemplates.Names().Contains(name, StringComparer.OrdinalIgnoreCase)
            && MessageBox.Show(T($"There is a template \"{name}\" already. Replace it?"), "CutSight", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        wrong ??= Saved?.Invoke(name, [.. _screen.Where(s => _saves.Contains(SettingsComments.KindOf(s.Key)))]);
        Fail(wrong);
        if (wrong is not null)
            return;
        (_name.Text, _chosen) = ("", name);
        Rebuild();
    }

    private void Fail(string? text)
    {
        _error.Text = text ?? "";
        _error.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }
}
