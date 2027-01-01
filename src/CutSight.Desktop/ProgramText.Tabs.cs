using AvaloniaEdit.Editing;
using CutSight.Core.Editing;

namespace CutSight.Desktop;

/// <summary>The programs that are open, one tab for each.</summary>
internal sealed partial class ProgramText
{
    private readonly List<CodeTab> _tabs = [];

    public IReadOnlyList<CodeTab> Tabs => _tabs;

    /// <summary>
    /// Shows a program: in its tab when it is open already, else in a new one. A tab with changes keeps them; one without takes the text
    /// of the file as it is now.
    /// </summary>
    public void Open(string? path, ProgramFile file)
    {
        var tab = path is null ? null : TabOf(path);
        if (tab is { Waits: true })
            tab.Fill(file);
        else if (tab is { Unsaved: false } && tab.File.Text != file.Text)
            Retake(tab, file);
        if (tab is null)
        {
            tab = Add(path, path is null ? NextName() : System.IO.Path.GetFileName(path), file);
            // The empty one that was there at the start gives its place.
            if (Tab.IsBlank && _tabs.Count > 1)
                _tabs.Remove(Tab);
        }
        Show(tab);
        Tell();
    }

    /// <summary>
    /// The programs of the last time, before what is open already. One of them comes in front, unless a program is there: that one was asked for.
    /// </summary>
    public void OpenBehind(IReadOnlyList<LastProgram> programs, int front)
    {
        var tabs = programs.Where(p => TabOf(p.Path) is null).Select(p => Watched(new CodeTab(p))).ToList();
        if (tabs.Count == 0)
            return;
        var chosen = tabs.Find(t => ProgramHistory.Same(t.Path, programs[front].Path)) ?? tabs[0];
        _tabs.InsertRange(0, tabs);
        if (Tab.IsBlank)
            Close(Tab, next: chosen);
        else
            ShowHeads();
    }

    /// <summary>The line of the caret in a tab (zero-based).</summary>
    public int LineOf(CodeTab tab) => tab == Tab ? Editor.TextArea.Caret.Line - 1 : tab.Line;

    /// <summary>Reads the file of a tab that waits for it. False when it cannot be read any more.</summary>
    private bool IsRead(CodeTab tab)
    {
        if (!tab.Waits)
            return true;
        try
        {
            tab.Fill(ProgramFile.Read(System.IO.File.ReadAllBytes(tab.Path!)));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Unreadable?.Invoke(tab, ex.Reason());
            return false;
        }
    }

    /// <summary>The tab that shows a file, or null.</summary>
    public CodeTab? TabOf(string path) =>
        _tabs.Find(t => ProgramHistory.Same(t.Path, path));

    /// <summary>Writes a program into a file, which is its own from then on.</summary>
    /// <exception cref="IOException"/>
    /// <exception cref="UnauthorizedAccessException"/>
    public void Save(CodeTab tab, string path)
    {
        bool other = path != tab.Path;
        var (name, hadFile) = (tab.Path ?? tab.Name, tab.Path is not null);
        tab.Save(path);
        if (other)
            Renamed?.Invoke(name, path, hadFile);
        ShowHeads();
        if (tab == Tab && other)
            Tell(); // what belongs to the file, its tools and what CAM wrote beside it, is that of the new one
        ShowMarks();
    }

    private CodeTab NewTab() => Add(null, NextName(), ProgramFile.Read([]));

    private string NextName()
    {
        for (int i = 1; ; i++)
        {
            string name = T($"new {i}");
            if (!_tabs.Exists(t => t.Name == name))
                return name;
        }
    }

    private CodeTab Add(string? path, string name, ProgramFile file)
    {
        var tab = Watched(new CodeTab(path, name, file));
        // Beside the one in front, where it is looked for.
        _tabs.Insert(_tabs.Count == 0 ? 0 : _tabs.IndexOf(Tab) + 1, tab);
        return tab;
    }

    private CodeTab Watched(CodeTab tab)
    {
        tab.UnsavedChanged += () =>
        {
            ShowHeads();
            if (tab != Tab)
                return;
            ShowStatus();
            UnsavedChanged?.Invoke();
        };
        return tab;
    }

    /// <summary>Puts a tab in front and tells the viewer.</summary>
    public void Select(CodeTab tab)
    {
        if (tab == Tab)
            return;
        if (!IsRead(tab))
        {
            Close(tab);
            return;
        }
        Show(tab);
        Tell();
        UnsavedChanged?.Invoke();
    }

    private void Show(CodeTab tab)
    {
        var area = Editor.TextArea;
        CloseTips();
        if (Tab is not null)
            Tab.Place = (Editor.CaretOffset, Editor.SelectionStart, Editor.SelectionLength, area.TextView.ScrollOffset);
        bool other = tab != Tab;
        if (other)
            SetInside(null); // lines of the program before
        _toolLine = null;
        _typed.Stop();
        _quiet = true;
        Tab = tab;
        // The lines that are folded belong to the text: they go before it and come after it.
        _folds.FoldingManager = null;
        Editor.Document = tab.Document;
        tab.FindFolds();
        _folds.FoldingManager = tab.Folds;
        if (other)
        {
            var (caret, start, length, offset) = tab.Place;
            area.Caret.Offset = Math.Min(caret, tab.Document.TextLength);
            area.Selection = Selection.Create(area, Math.Min(start, tab.Document.TextLength), Math.Min(start + length, tab.Document.TextLength));
            // Measured at once: a moment later the top of the text would be seen first.
            Editor.UpdateLayout();
            ((IScrollable)area.TextView).Offset = offset;
            if (offset == default && caret > 0)
                Editor.ScrollToLine(area.Caret.Line);
        }
        _quiet = false;
        (_line, _first, _last) = (-1, -1, -1);
        area.TextView.Redraw();
        _margin.InvalidateMeasure();
        ChooseWord();
        TextWasSearched();
        ShowHeads();
        ShowStatus();
        ShowMarks();
        ShowList();
        GoBar.IsVisible = false;
    }

    /// <summary>Takes a tab away; the last one leaves an empty one. Its changes are given up: ask before.</summary>
    /// <param name="next">What comes in front then; the one beside it when nothing is said.</param>
    public void Close(CodeTab tab, CodeTab? next = null)
    {
        int at = _tabs.IndexOf(tab);
        if (at < 0)
            return;
        _tabs.RemoveAt(at);
        if (tab.Path is null)
            Renamed?.Invoke(tab.Name, null, false);
        if (tab != Tab)
        {
            ShowHeads();
            return;
        }
        // One whose file is gone meanwhile gives way to the one after it.
        for (; _tabs.Count > 0; next = null)
        {
            next ??= _tabs[Math.Min(at, _tabs.Count - 1)];
            if (IsRead(next))
            {
                Select(next);
                return;
            }
            at = _tabs.IndexOf(next);
            _tabs.Remove(next);
        }
        Show(NewTab());
        Tell();
        UnsavedChanged?.Invoke();
    }

    /// <summary>The text of the file again, in place of the one shown.</summary>
    public void Retake(CodeTab tab, ProgramFile file)
    {
        var (line, scrolled) = (Editor.TextArea.Caret.Line, Editor.TextArea.TextView.ScrollOffset);
        var inside = tab == Tab ? InsideLines() : null;
        _quiet = true;
        tab.Take(file);
        if (inside is not null)
            SetInside(inside);
        if (tab == Tab) // the eyes and the caret stay at their line
        {
            Editor.TextArea.ClearSelection();
            Editor.TextArea.Caret.Location = new AvaloniaEdit.Document.TextLocation(Math.Min(line, tab.Document.LineCount), 1);
            Editor.UpdateLayout();
            ((IScrollable)Editor.TextArea.TextView).Offset = scrolled;
        }
        _quiet = false;
        if (tab == Tab)
        {
            TextWasChanged();
            Tell();
        }
    }

    /// <summary>Ctrl+Tab.</summary>
    private void SelectNext(int step) => Select(_tabs[(_tabs.IndexOf(Tab) + step + _tabs.Count) % _tabs.Count]);

    private void ShowHeads()
    {
        Heads.Children.Clear();
        foreach (var tab in _tabs)
            Heads.Children.Add(Head(tab));
        if (Heads.Children.Count > 0 && _tabs.IndexOf(Tab) is >= 0 and var at)
            Dispatcher.UIThread.Post(() => ShowHead(at), DispatcherPriority.Loaded);
        TabsChanged?.Invoke();
    }

    /// <summary>The head of a tab, with a bit of the next one on each side: a click there goes on.</summary>
    private void ShowHead(int at)
    {
        if (Heads.Children.ElementAtOrDefault(at) is not { } head)
            return;
        const double beside = 36;
        double left = head.Bounds.Left - beside, right = head.Bounds.Right + beside, x = TabScroll.Offset.X, room = TabScroll.Viewport.Width;
        ScrollHeads(left < x || right - left > room ? left : right > x + room ? right - room : x);
    }

    private void ScrollHeads(double x) => TabScroll.Offset = new Vector(Math.Clamp(x, 0, Math.Max(TabScroll.Extent.Width - TabScroll.Viewport.Width, 0)), 0);

    /// <summary>More tabs than there is room for: the arrows, the wheel and the list go to all of them.</summary>
    private void SetUpTabs()
    {
        TabsLeftButton.Click += (_, _) => ScrollHeads(TabScroll.Offset.X - Step());
        TabsRightButton.Click += (_, _) => ScrollHeads(TabScroll.Offset.X + Step());
        TabRow.AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            ScrollHeads(TabScroll.Offset.X - (e.Delta.Y != 0 ? e.Delta.Y : e.Delta.X) * 60);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        TabScroll.ScrollChanged += (_, _) => ShowTabButtons();
        TabRow.SizeChanged += (_, _) => ShowTabButtons();

        var list = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight, FlyoutPresenterTheme = PageParts.Style("BarMenuStyle"), OverlayDismissEventPassThrough = true };
        list.Opening += (_, _) => FillTabList(list);
        FillTabList(list); // an empty one would not open
        TabListButton.Flyout = list;
        BarMenu.CloseByButton(TabListButton, () => list.IsOpen);

        double Step() => Math.Max(TabScroll.Viewport.Width * 0.7, 60);
    }

    private void ShowTabButtons()
    {
        // Against the room without the buttons: else they would come and go by themselves.
        bool more = TabScroll.Extent.Width > TabRow.Bounds.Width - NewTabButton.Bounds.Width - NewTabButton.Margin.Left - NewTabButton.Margin.Right + 0.5;
        TabsLeftButton.IsVisible = TabsRightButton.IsVisible = TabListButton.IsVisible = more;
        TabsLeftButton.IsEnabled = TabScroll.Offset.X > 0.5;
        TabsRightButton.IsEnabled = TabScroll.Offset.X < TabScroll.Extent.Width - TabScroll.Viewport.Width - 0.5;
    }

    private void FillTabList(MenuFlyout list)
    {
        list.Items.Clear();
        list.Items.Add(new MenuItem { Theme = PageParts.Style("BarMenuHeader"), Header = T("Open programs") });
        foreach (var tab in _tabs)
        {
            var item = new MenuItem
            {
                Theme = PageParts.Style("BarMenuItem"), Header = new TextBlock { Text = tab.Unsaved ? "* " + tab.Name : tab.Name }, // a name may have a _
                ToggleType = MenuItemToggleType.CheckBox, IsChecked = tab == Tab, [ToolTip.TipProperty] = tab.Path ?? T("Not saved yet"),
            };
            item.Click += (_, _) =>
            {
                Select(tab);
                FocusText();
            };
            list.Items.Add(item);
        }
    }

    private Border Head(CodeTab tab)
    {
        bool front = tab == Tab;
        var name = Painted(new TextBlock { Text = tab.Name, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 190, TextTrimming = TextTrimming.CharacterEllipsis }, TextBlock.ForegroundProperty, front ? "CodeInk" : "CodeTabInk");
        var close = new Button { Theme = (Avalonia.Styling.ControlTheme)Resources["CodeButton"]!, Width = 20, Height = 20, Opacity = front ? 0.8 : 0.5, [ToolTip.TipProperty] = T("Close (Ctrl+W)") };
        BarMenu.SetIcon(close, PageParts.Resource<Geometry>("IconClose"));
        close.RenderTransform = new ScaleTransform(0.8, 0.8);
        close.Click += (_, _) => Wished?.Invoke(new TextWish.Close(tab));
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        if (tab.Unsaved)
            row.Children.Add(new Avalonia.Controls.Shapes.Ellipse { Width = 7, Height = 7, Fill = PageParts.Brush("#FFA033"), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(name);
        row.Children.Add(close);
        var head = Painted(new Border
        {
            CornerRadius = new CornerRadius(7, 7, 0, 0), Padding = new Thickness(10, 3, 4, 3), Cursor = Cursors.Hand, Child = row,
            BorderThickness = new Thickness(0, 2, 0, 0), [ToolTip.TipProperty] = tab.Path ?? T("Not saved yet"),
        }, Border.BackgroundProperty, front ? "CodeBar" : "CodeTabBehind");
        if (front)
            Painted(head, Border.BorderBrushProperty, "CodeTabEdge");
        head.PointerPressed += (_, e) =>
        {
            var press = e.GetCurrentPoint(head).Properties;
            if (press.IsMiddleButtonPressed)
                Wished?.Invoke(new TextWish.Close(tab));
            else if (press.IsLeftButtonPressed)
                Select(tab);
            else
                return;
            e.Handled = true;
        };
        return head;
    }

    private void New_Click(object? sender, RoutedEventArgs e) => New();

    public void New()
    {
        Show(NewTab());
        Tell();
        UnsavedChanged?.Invoke();
        FocusText();
    }

    private void Open_Click(object? sender, RoutedEventArgs e) => Wished?.Invoke(new TextWish.OpenFile());

    private void Save_Click(object? sender, RoutedEventArgs e) => Wished?.Invoke(new TextWish.Save(Tab));

    private void SaveAll_Click(object? sender, RoutedEventArgs e) => Wished?.Invoke(new TextWish.Save(null));
}
