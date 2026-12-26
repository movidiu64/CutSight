namespace CutSight.Desktop;

/// <summary>A small table of texts, each column as wide as it needs. A row can be clicked, or chosen with Enter, when it leads somewhere.</summary>
internal sealed class TextTable : UserControl
{
    private static readonly IBrush Under = PageParts.Brush("#24FFFFFF"), Over = PageParts.Brush("#1FFFFFFF");

    public TextTable() => Focusable = false;

    /// <param name="tip">What a click on a row does; needed with <paramref name="chosen"/>.</param>
    public void Show(IReadOnlyList<string> headers, IReadOnlyList<IReadOnlyList<string>> rows, Action<int>? chosen = null, string? tip = null)
    {
        var grid = new Grid { HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        for (int c = 0; c < headers.Count; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        for (int r = 0; r <= rows.Count; r++)
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

        Put(new Border { BorderBrush = Under, BorderThickness = new Thickness(0, 0, 0, 1) }, 0, 0, headers.Count);
        for (int c = 0; c < headers.Count; c++)
            Put(new TextBlock { Text = headers[c], FontSize = 11, Opacity = 0.7, Margin = new Thickness(4, 2, 12, 4) }, 0, c);
        for (int r = 0; r < rows.Count; r++)
        {
            int row = r;
            if (chosen is not null)
                Put(Behind(() => chosen(row), tip), r + 1, 0, headers.Count);
            for (int c = 0; c < headers.Count; c++)
                Put(new TextBlock { Text = rows[r][c], FontSize = 12, Margin = new Thickness(4, 3, 12, 3), IsHitTestVisible = false }, r + 1, c);
        }
        Content = new ScrollViewer { Content = grid, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };

        void Put(Control control, int row, int column, int span = 1)
        {
            Grid.SetRow(control, row);
            Grid.SetColumn(control, column);
            Grid.SetColumnSpan(control, span);
            grid.Children.Add(control);
        }
    }

    public void Clear() => Content = null;

    /// <summary>What lies behind the texts of a row and takes the click.</summary>
    private static Border Behind(Action chosen, string? tip)
    {
        var row = new Border { Background = Brushes.Transparent, CornerRadius = new CornerRadius(4), Focusable = true, Cursor = Cursors.Hand };
        if (tip is not null)
            ToolTip.SetTip(row, tip);
        row.PointerEntered += (_, _) => row.Background = Over;
        row.PointerExited += (_, _) => row.Background = Brushes.Transparent;
        row.Tapped += (_, _) => chosen();
        row.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter)
                return;
            e.Handled = true;
            chosen();
        };
        return row;
    }
}
