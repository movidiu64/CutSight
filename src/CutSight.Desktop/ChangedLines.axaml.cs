namespace CutSight.Desktop;

/// <summary>The lines that an edit would change, and those it leaves with the reason.</summary>
public partial class ChangedLines : UserControl
{
    public ChangedLines() => InitializeComponent();

    /// <summary>A row was clicked: its zero-based line.</summary>
    public event Action<int>? LineChosen;

    private void Line_Click(object sender, TappedEventArgs e)
    {
        if (sender is ListBoxItem { DataContext: EditRow row })
            LineChosen?.Invoke(row.Line);
    }
}
