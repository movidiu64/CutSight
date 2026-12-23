using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace CutSight.App;

/// <summary>The saved templates of settings: put into the program, opened, deleted, or a new one saved from the program.</summary>
public partial class TemplateCard : UserControl
{
    private bool _canWrite;

    public TemplateCard() => InitializeComponent();

    /// <summary>The settings of the program are to be saved under this name; the answer is why it did not work, or null.</summary>
    public event Func<string, string?>? Saved;

    /// <summary>The text of a template is to be put into the program.</summary>
    public event Action<string>? Inserted;

    /// <summary>The file of a template is to be opened as a program.</summary>
    public event Action<string>? Opened;

    private string? Chosen => NameList.SelectedItem as string;

    /// <param name="canWrite">There is a program to put a template into.</param>
    /// <param name="settings">How many settings the program has in comments.</param>
    public void Show(bool canWrite, int settings)
    {
        _canWrite = canWrite;
        SaveButton.IsEnabled = settings > 0;
        CountText.Text = settings > 0 ? T($"This program has {settings} {settings:setting|settings} in comments.")
            : T("This program has no CUTSIGHT comments yet. \"Write them all\" in the Edit menu puts them in.");
        ErrorText.Visibility = Visibility.Collapsed;
        ShowNames(Chosen);
    }

    private void ShowNames(string? chosen)
    {
        var names = SettingsTemplates.Names();
        NameList.ItemsSource = names;
        NameList.SelectedItem = names.FirstOrDefault(n => string.Equals(n, chosen, StringComparison.OrdinalIgnoreCase)) ?? names.FirstOrDefault();
        EmptyText.Visibility = names.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        NameList.Visibility = PreviewBorder.Visibility = TemplateButtons.Visibility = names.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        InsertButton.IsEnabled = _canWrite;
        ShowChosen();
    }

    private void ShowChosen() => PreviewText.Text = Chosen is { } name ? SettingsTemplates.Read(name)?.TrimEnd() ?? "" : "";

    private void Name_Chosen(object sender, SelectionChangedEventArgs e) => ShowChosen();

    private void Name_DoubleClick(object sender, MouseButtonEventArgs e) => Insert();

    private void Insert_Click(object sender, RoutedEventArgs e) => Insert();

    private void Insert()
    {
        if (_canWrite && Chosen is { } name && SettingsTemplates.Read(name) is { } text)
            Inserted?.Invoke(text);
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if (Chosen is { } name)
            Opened?.Invoke(SettingsTemplates.PathOf(name));
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (Chosen is not { } name || MessageBox.Show(T($"Delete the template \"{name}\"?"), "CutSight", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        SettingsTemplates.Delete(name);
        ShowNames(null);
    }

    private void NameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        if (SaveButton.IsEnabled)
            Save_Click(sender, e);
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        string name = NameBox.Text.Trim();
        string? wrong = name.Length == 0 ? T("Give the template a name.") : null;
        if (wrong is null && SettingsTemplates.Names().Contains(name, StringComparer.OrdinalIgnoreCase)
            && MessageBox.Show(T($"There is a template \"{name}\" already. Replace it?"), "CutSight", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        wrong ??= Saved?.Invoke(name);
        ErrorText.Text = wrong ?? "";
        ErrorText.Visibility = wrong is null ? Visibility.Collapsed : Visibility.Visible;
        if (wrong is not null)
            return;
        NameBox.Text = "";
        ShowNames(name);
    }
}
