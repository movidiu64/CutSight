namespace CutSight.Desktop;

/// <summary>A text of the XAML in the language chosen: <c>Text="{l:T 'Stock'}"</c>.</summary>
public sealed class TExtension(string text)
{
    public string ProvideValue() => ((LocalText)text).Local;
}
