using Avalonia.Controls.Primitives;

namespace CutSight.Desktop;

internal enum SettingsPage
{
    General,
    View,
    Editor,
    Updates,
    AiPrograms,
    About,
}

/// <summary>
/// The settings of CutSight, in a window with a page for each kind. What is chosen holds at once. The viewer fills the page and does what is
/// chosen on it (ViewerControl.Settings.cs, .Update.cs, .Remote.cs, .Log.cs).
/// </summary>
public partial class SettingsCard : UserControl
{
    public SettingsCard()
    {
        InitializeComponent();
        Pages.SelectionChanged += (_, _) => ShowPage(); // the first one is chosen before the pages are there
        ShowPage();
    }

    internal SettingsPage Page { get; private set; }

    /// <summary>The page of the editor is only there where the program is written in CutSight.</summary>
    internal bool HasEditor
    {
        get => Pages.Items.Contains(EditorItem);
        set
        {
            OpenLastPart.IsVisible = value;
            if (value == HasEditor)
                return;
            if (!value && Page == SettingsPage.Editor)
                Open(SettingsPage.General);
            if (value)
                Pages.Items.Insert(Pages.Items.IndexOf(UpdatesItem), EditorItem);
            else
                Pages.Items.Remove(EditorItem);
        }
    }

    private IEnumerable<(SettingsPage Page, ListBoxItem Item, Control Body)> All =>
    [
        (SettingsPage.General, GeneralItem, GeneralPage), (SettingsPage.View, ViewItem, ViewPage), (SettingsPage.Editor, EditorItem, EditorPage),
        (SettingsPage.Updates, UpdatesItem, UpdatesPage), (SettingsPage.AiPrograms, AiItem, AiPage), (SettingsPage.About, AboutItem, AboutPage),
    ];

    internal void Open(SettingsPage page) => Pages.SelectedItem = All.First(p => p.Page == page).Item;

    private void ShowPage()
    {
        if (Pages.SelectedItem is not ListBoxItem chosen)
            return;
        foreach (var (page, item, body) in All)
        {
            body.IsVisible = item == chosen;
            if (item == chosen)
                Page = page;
        }
        PageScroll.Offset = default;
    }
}

/// <summary>A line of the list of pages: its picture (BarMenu.Icon) and its name.</summary>
public sealed class SettingsPageName : TemplatedControl
{
    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<SettingsPageName, string?>(nameof(Text));

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }
}
