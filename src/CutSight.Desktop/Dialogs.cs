using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;

namespace CutSight.Desktop;

/// <summary>
/// What stops the user for a moment: a message, a question, a file to choose. Messages are drawn over the window they are about, not in
/// one of their own: docked in Notepad++ that could end up behind it.
/// </summary>
internal static class Dialogs
{
    /// <summary>Shows a message; <paramref name="over"/> is anything in the window it is about.</summary>
    public static void Show(Visual over, string text) => _ = Choose(over, text, T("OK"));

    /// <summary>True for yes.</summary>
    public static async Task<bool> Ask(Visual over, string question) => await Choose(over, question, T("Yes"), T("No")) == 0;

    /// <summary>Which answer was chosen: 0 for the first one, which Enter gives; the last one for Esc.</summary>
    public static async Task<int> Choose(Visual over, string text, params string[] answers)
    {
        if (OverlayLayerOf(over) is not { } layer)
            return answers.Length - 1;
        var answer = new TaskCompletionSource<int>();
        var words = new ScrollViewer { MaxHeight = 320, Content = new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13 } };
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, ItemSpacing = 8, LineSpacing = 6, Margin = new Thickness(0, 14, 0, 0) };
        for (int i = answers.Length - 1; i >= 0; i--)
        {
            int chosen = i;
            var button = new Button { Content = answers[i], MinWidth = 76, HorizontalContentAlignment = HorizontalAlignment.Center };
            button.Click += (_, _) => answer.TrySetResult(chosen);
            buttons.Children.Add(button);
        }
        var good = buttons.Children[^1];
        good.Classes.Add("accent");
        var title = new TextBlock { Text = "CutSight", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(title, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom); // seen in a low window too, where the words scroll
        var card = new Border
        {
            Background = PageParts.Brush("#20252E"), BorderBrush = PageParts.Brush("#3DFFFFFF"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(9),
            Padding = new Thickness(18, 14), Margin = new Thickness(16), MaxWidth = 460,
            Child = new DockPanel { Children = { title, buttons, words } },
        };
        // Dark over all the rest, which takes no click meanwhile.
        var cover = new Border { Background = PageParts.Brush("#99000000") };
        var sized = new LayoutTransformControl { Child = card, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        sized[!LayoutTransformControl.LayoutTransformProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("InterfaceScale"); // the size of the texts in the settings
        cover.Child = sized;
        KeyboardNavigation.SetTabNavigation(cover, KeyboardNavigationMode.Cycle);
        cover.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                answer.TrySetResult(answers.Length - 1);
            e.Handled = true; // the keys of the viewer wait
        };
        void Resize(object? sender, SizeChangedEventArgs e) => (cover.Width, cover.Height) = (e.NewSize.Width, e.NewSize.Height);
        (cover.Width, cover.Height) = (layer.Bounds.Width, layer.Bounds.Height);
        layer.SizeChanged += Resize;
        layer.Children.Add(cover);
        var before = TopLevel.GetTopLevel(over)?.FocusManager?.GetFocusedElement();
        Dispatcher.UIThread.Post(() => good.Focus(NavigationMethod.Tab), DispatcherPriority.Input);
        try
        {
            return await answer.Task;
        }
        finally
        {
            layer.SizeChanged -= Resize;
            layer.Children.Remove(cover);
            before?.Focus();
        }
    }

    private static Avalonia.Controls.Primitives.OverlayLayer? OverlayLayerOf(Visual over) => Avalonia.Controls.Primitives.OverlayLayer.GetOverlayLayer(over);

    /// <summary>A file to open, or null. The filter is written as "Name|*.a;*.b|Name|*.*".</summary>
    public static async Task<string?> Open(Visual over, string title, string filter, string? folder = null)
    {
        if (TopLevel.GetTopLevel(over)?.StorageProvider is not { CanOpen: true } files)
            return null;
        var chosen = await files.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title, FileTypeFilter = Types(filter), SuggestedStartLocation = folder is null ? null : await files.TryGetFolderFromPathAsync(folder),
        });
        return chosen.Count == 0 ? null : chosen[0].TryGetLocalPath();
    }

    /// <summary>Where to save, or null. It asks by itself before a file that is there is replaced.</summary>
    public static async Task<string?> Save(Visual over, string title, string filter, string name, string? folder = null)
    {
        if (TopLevel.GetTopLevel(over)?.StorageProvider is not { CanSave: true } files)
            return null;
        var types = Types(filter);
        string extension = types[0].Patterns![0].TrimStart('*');
        var chosen = await files.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title, FileTypeChoices = types, SuggestedFileName = name, DefaultExtension = extension.TrimStart('.'), ShowOverwritePrompt = true,
            SuggestedStartLocation = folder is null ? null : await files.TryGetFolderFromPathAsync(folder),
        });
        return chosen?.TryGetLocalPath();
    }

    private static List<FilePickerFileType> Types(string filter)
    {
        string[] parts = filter.Split('|');
        var types = new List<FilePickerFileType>();
        for (int i = 0; i + 1 < parts.Length; i += 2)
        {
            // Linux tells capitals apart, and programs come as .NC as often as .nc.
            var patterns = parts[i + 1].Split(';').Select(p => p == "*.*" ? "*" : p);
            types.Add(new FilePickerFileType(parts[i]) { Patterns = [.. OperatingSystem.IsWindows() ? patterns : patterns.SelectMany(p => new[] { p, p.ToUpperInvariant() }).Distinct()] });
        }
        return types;
    }

    /// <summary>False when the clipboard could not be reached.</summary>
    public static async Task<bool> Copy(Visual from, string text)
    {
        if (TopLevel.GetTopLevel(from)?.Clipboard is not { } clipboard)
            return false;
        try
        {
            await clipboard.SetTextAsync(text);
            return true;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or TimeoutException or InvalidOperationException)
        {
            return false; // another program holds it
        }
    }
}
