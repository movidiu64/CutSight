using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CutSight.Core.Editing;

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
    private IReadOnlyList<SettingText> _own = [];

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

    /// <summary>The settings of the program are to be saved under this name; the answer is why it did not work, or null.</summary>
    public event Func<string, string?>? Saved;

    /// <summary>These kinds of settings of a template (its text) are to be put into the program.</summary>
    public event Action<string, IReadOnlySet<SettingsKind>>? Inserted;

    /// <summary>The file of a template is to be opened as a program.</summary>
    public event Action<string>? Opened;

    /// <param name="canWrite">There is a program to put a template into.</param>
    /// <param name="own">The settings that the program has in comments.</param>
    public void Show(bool canWrite, IReadOnlyList<SettingText> own)
    {
        (_canWrite, _own) = (canWrite, own);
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
            _body.Children.Add(PageParts.Tip(T("No template is saved yet. A template keeps the CUTSIGHT comments of a program under one name: vise, clamps, tools, machine… to be put into others.")));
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

        _body.Children.Add(PageParts.Head(T("Save those of this program")));
        if (_own.Count == 0)
        {
            _body.Children.Add(PageParts.Tip(T("This program has no CUTSIGHT comments yet. \"Write them all\" in the Edit menu puts them in.")));
        }
        else
        {
            var save = PageParts.Button(T("Save"), Save);
            save.Margin = new Thickness(6, 0, 0, 0);
            DockPanel.SetDock(save, Dock.Right);
            if (_name.Parent is Panel old)
                old.Children.Remove(_name);
            _name.ToolTip = T("Name of the template");
            _body.Children.Add(new DockPanel { Children = { save, _name } });
            _body.Children.Add(PageParts.Tip(T($"This program has {_own.Count} {_own.Count:setting|settings} in comments.")));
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
            box.Content = Lines(NameOf(kind.Key, kind.Count()), string.Join('\n', kind.Take(4).Select(s => s.Text)) + (kind.Count() > 4 ? "\n…" : "") + "\n" + instead);
            box.Margin = new Thickness(0, 2, 0, 4);
            _body.Children.Add(box);
        }
        _body.Children.Add(PageParts.Buttons(
            PageParts.Button(T("Open…"), () => Opened?.Invoke(SettingsTemplates.PathOf(name)), T("Opens the template as a program, to change its numbers")),
            PageParts.Button(T("Delete"), () => Delete(name))));
        Follow();

        void Follow() => Main.IsEnabled = _canWrite && kinds.Exists(k => !_left.Contains(k.Key));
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
        Rebuild();
    }

    private void Save()
    {
        string name = _name.Text.Trim();
        string? wrong = name.Length == 0 ? T("Give the template a name.") : null;
        if (wrong is null && SettingsTemplates.Names().Contains(name, StringComparer.OrdinalIgnoreCase)
            && MessageBox.Show(T($"There is a template \"{name}\" already. Replace it?"), "CutSight", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        wrong ??= Saved?.Invoke(name);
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
