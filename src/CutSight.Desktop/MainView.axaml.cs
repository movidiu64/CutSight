using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit.Document;
using CutSight.App.Rendering;
using CutSight.Core.Bridge;
using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Desktop;

/// <summary>
/// The whole new window: 3D view, operations, messages, simulation, the text of the program and the link with Notepad++. In a window of its
/// own (<see cref="MainWindow"/>) or in the panel of Notepad++ (<see cref="DockedWindow"/>), where the text is that of Notepad++.
/// A trial: it has the main things only, and saves nothing.
/// </summary>
public partial class MainView : UserControl, IAsyncDisposable
{
    private static readonly double[] Speeds = [0.5, 1, 2, 5, 10, 25, 50, 100, 250, 500];
    private static readonly Geometry PlayShape = Geometry.Parse("M2,1 L12,7 L2,13 Z"), PauseShape = Geometry.Parse("M2,1 L5,1 L5,13 L2,13 Z M9,1 L12,1 L12,13 L9,13 Z");
    private readonly (string Id, string Name)[] _controls =
    [
        (ControlCatalog.Auto, T("Auto")), ("fanuc", "Fanuc"), ("haas", "Haas"), ("heidenhain-iso", "Heidenhain"), ("philips-432", "MAHO Philips 432"), ("linuxcnc", "LinuxCNC"),
        ("fanuc-lathe", T("Fanuc lathe")), ("haas-lathe", T("Haas lathe")), ("sodick-wire", "Sodick"), ("charmilles-wire", "Charmilles Robofil, ISO"), ("fanuc-wire", "Fanuc ROBOCUT"),
    ];

    private readonly BridgeServer _bridge = BridgeServer.ForCurrentSession();
    private readonly DispatcherTimer _typed = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly Stopwatch _clock = new();
    private LoadedProgram _program = LoadedProgram.Empty;
    private CancellationTokenSource? _reading;
    private CutStock? _finished, _cutting;
    private StockBox? _ownStock;
    private long? _revision; // of the document that Notepad++ sent; null: the text here is the program
    private bool _setting, _playing, _simulating, _docked, _panelChosen;
    private double _time, _stockCost;
    private long _stockDone;
    private TimeSpan _lastPicture;
    private int _line = -1, _lastLine = -1;

    public MainView()
    {
        InitializeComponent();
        Editor.TextArea.TextView.LineTransformers.Add(new GCodeColours());
        ControlBox.ItemsSource = _controls.Select(c => c.Name).ToArray();
        ControlBox.SelectedIndex = 0;
        SpeedBox.ItemsSource = Speeds.Select(s => FormattableString.Invariant($"{s:0.#}×")).ToArray();
        SpeedBox.SelectedIndex = Array.IndexOf(Speeds, 10);
        ShowLink("Notepad++: not connected");
        ShowReadout();
        ShowClock();

        OpenItem.Click += async (_, _) => await Ask();
        FitItem.Click += (_, _) => Scene.Fit();
        StockItem.PropertyChanged += (_, e) =>
        {
            if (e.Property == MenuItem.IsCheckedProperty)
                ShowStock();
        };
        PanelItem.Click += (_, _) => _panelChosen = true;
        PanelItem.PropertyChanged += (_, e) =>
        {
            if (e.Property == MenuItem.IsCheckedProperty)
                ShowPanel();
        };
        Body.SizeChanged += (_, _) =>
        {
            // A narrow panel in Notepad++ is for the 3D view, and the time bar gets a row of its own.
            bool narrow = Body.Bounds.Width < 520;
            if (!_panelChosen)
                PanelItem.IsChecked = !narrow;
            int place = narrow ? 0 : TimeBar.Children.Count - 1;
            if (TimeBar.Children.IndexOf(TimeSlider) == place)
                return;
            TimeBar.Children.Remove(TimeSlider);
            DockPanel.SetDock(TimeSlider, narrow ? Dock.Top : Dock.Left);
            TimeBar.Children.Insert(place, TimeSlider);
        };
        ColourItem.Click += (_, _) => NextColours();
        ControlBox.SelectionChanged += (_, _) => Reload();
        StockButton.Flyout!.Opened += (_, _) => FillStock();
        StockApply.Click += (_, _) => TakeStock();
        StockAutomatic.Click += (_, _) => UseStock(null);
        LineBox.KeyDown += LineBox_KeyDown;
        PlayButton.Click += (_, _) => PlayOrPause();
        StopButton.Click += (_, _) => Stop();
        BackButton.Click += (_, _) => Step(-1);
        NextButton.Click += (_, _) => Step(+1);
        TimeSlider.ValueChanged += (_, e) =>
        {
            if (!_setting)
                JumpTo(e.NewValue);
        };
        Operations.SelectionChanged += (_, _) =>
        {
            if (!_setting && Operations.SelectedItem is OperationRow row)
                GoTo(row.Operation.StartLine, row.Operation.FirstMove);
        };
        Messages.SelectionChanged += (_, _) =>
        {
            if (Messages.SelectedItem is MessageRow row)
                GoTo(row.Line, -1);
        };
        Scene.LinePicked += (move, line) => GoTo(line, move, atEnd: true);
        Scene.GraphicsKnown += () => (NoGraphics.IsVisible, NoGraphics.Text) =
            (Scene.Graphics == "", T("There is no 3D view: this computer has no OpenGL 3.3 for this window."));
        Editor.TextChanged += (_, _) =>
        {
            if (_setting)
                return;
            _typed.Stop();
            _typed.Start();
        };
        Editor.TextArea.Caret.PositionChanged += (_, _) =>
        {
            if (!_setting && _revision is null)
                Highlight(Editor.TextArea.Caret.Line - 1);
        };
        _typed.Tick += (_, _) =>
        {
            _typed.Stop();
            Load(Editor.Text, _program.Path);
        };
        AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            if (e.DataTransfer.TryGetFiles()?.FirstOrDefault()?.TryGetLocalPath() is { } path)
                Open(path);
        });
        DragDrop.SetAllowDrop(this, true);
    }

    /// <summary>"file.nc – CutSight", for the title of the window.</summary>
    public event Action<string>? TitleChanged;

    internal LoadedProgram Program => _program;

    internal double Time => _time;

    /// <summary>Opens the program given at the start and waits for Notepad++.</summary>
    public void Start(string? file, bool docked)
    {
        _docked = docked;
        ShowEditor();
        _bridge.ConnectionChanged += connected => Dispatcher.UIThread.Post(() => ShowLink(connected ? "Notepad++: connected" : "Notepad++: not connected"));
        _bridge.Faulted += _ => Dispatcher.UIThread.Post(() => ShowLink("Notepad++ link in use by another CutSight window; this one connects when it closes."));
        _bridge.MessageReceived += message => Dispatcher.UIThread.Post(() => Take(message));
        _bridge.Start();
        DispatcherTimer.RunOnce(Scene.GiveUpWithoutGraphics, TimeSpan.FromSeconds(5));
        if (file is not null)
            Open(Path.GetFullPath(file));
    }

    public async ValueTask DisposeAsync()
    {
        Pause();
        _reading?.Cancel();
        await _bridge.DisposeAsync();
    }

    // ---------------------------------------------------------------- program

    private async Task Ask()
    {
        if (TopLevel.GetTopLevel(this) is not { } window)
            return;
        string[] kinds = ["*.nc", "*.ngc", "*.tap", "*.cnc", "*.gcode", "*.mpf", "*.spf", "*.eia", "*.iso", "*.i", "*.pm", "*.prg", "*.ptp", "*.h", "*.txt"];
        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = T("Open a G-code program"),
            FileTypeFilter = [new FilePickerFileType("G-code") { Patterns = kinds }, new FilePickerFileType(T("All files")) { Patterns = ["*"] }],
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path)
            Open(path);
    }

    private void Open(string path)
    {
        string text;
        try
        {
            text = ProgramFile.Read(File.ReadAllBytes(path)).Text;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Readout.Text = ex.Message;
            return;
        }
        if (_bridge.IsConnected)
        {
            _ = _bridge.SendAsync(new OpenMessage(path)); // Notepad++ sends it back as its document
            return;
        }
        _revision = null;
        _setting = true;
        Editor.Document = new TextDocument(text);
        _setting = false;
        ShowEditor();
        Load(text, path);
    }

    private void Reload()
    {
        if (_program != LoadedProgram.Empty)
            Load(_program.Text, _program.Path);
    }

    /// <summary>Reads a program without holding up the window; a newer one takes the place of one that is still being read.</summary>
    private async void Load(string text, string? path)
    {
        _reading?.Cancel();
        using var reading = _reading = new CancellationTokenSource();
        var cancel = reading.Token;
        if (path != _program.Path)
            _ownStock = null;
        var (control, stock) = (_controls[Math.Max(0, ControlBox.SelectedIndex)].Id, _ownStock);
        try
        {
            var program = await Task.Run(() => LoadedProgram.Read(text, path, control, stock, cancel), cancel);
            if (cancel.IsCancellationRequested)
                return;
            Show(program);
            var finished = await Task.Run(() => CutStock.Finished(program, cancel), cancel);
            if (cancel.IsCancellationRequested)
                return;
            _finished = finished;
            ShowStock();
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(_reading, reading))
                _reading = null;
        }
    }

    private void Show(LoadedProgram program)
    {
        bool other = program.Path != _program.Path || _program.Toolpath.Moves.Count == 0;
        _program = program;
        (_finished, _cutting, _stockCost) = (null, null, 0);
        if (other)
            Stop();
        Scene.Show(program, fit: other);

        _setting = true;
        double total = program.Timeline.TotalSeconds;
        TimeSlider.Maximum = double.IsFinite(total) ? Math.Max(total, 1e-6) : 1e9;
        _setting = false;
        ShowOperations();
        var messages = program.Toolpath.Diagnostics.OrderBy(m => m.Severity switch { DiagnosticSeverity.Error => 0, DiagnosticSeverity.Warning => 1, _ => 2 }).ToList();
        Messages.ItemsSource = messages.Select(m => new MessageRow(m)).ToList();
        MessagesHead.Text = T("Messages") + (messages.Count == 0 ? "" : $" ({messages.Count})");
        string name = program.Path is { } path ? Path.GetFileName(path) : T("Untitled");
        FileTitle.Text = name;
        TitleChanged?.Invoke($"{name} – CutSight");
        TellEditor(program);
        Highlight(_line, _lastLine);
        if (_simulating)
            JumpTo(Math.Min(_time, total));
        else
            ShowClock();
    }

    private void ShowOperations()
    {
        _setting = true;
        Operations.ItemsSource = _program.Toolpath.Operations.Select(o => new OperationRow(o, _program, Scene.ToolColour(o.Tool))).ToList();
        _setting = false;
    }

    private void NextColours()
    {
        Scene.Colouring = (ColourMode)(((int)Scene.Colouring + 1) % 3);
        ShowOperations();
        SelectOperation();
    }

    // ---------------------------------------------------------------- lines

    /// <summary>Shows a line in the 3D view; from a click also in the text, and a simulation goes to its move.</summary>
    private void Highlight(int line, int last = -1)
    {
        (_line, _lastLine) = (line, last);
        Scene.Highlight(line, last);
        SelectOperation();
        ShowReadout();
    }

    private void GoTo(int line, int move, bool atEnd = false)
    {
        if (line < 0)
            return;
        Pause();
        if (_simulating && move >= 0)
            JumpTo(atEnd ? EndOf(move) : _program.Timeline.StartOf(move));
        Highlight(line);
        ShowInText(line, follow: false);
    }

    private void ShowInText(int line, bool follow)
    {
        if (_revision is not null)
        {
            _ = _bridge.SendAsync(new GotoMessage(line, follow));
            return;
        }
        if (line >= Editor.Document.LineCount)
            return;
        _setting = true;
        Editor.TextArea.Caret.Line = line + 1;
        Editor.TextArea.Caret.Column = 1;
        Editor.ScrollToLine(line + 1);
        _setting = false;
    }

    private void SelectOperation()
    {
        var path = _program.Toolpath;
        int index = Operation.AtLine(path.Operations, _line, path.ProgrammedMoves);
        _setting = true;
        Operations.SelectedIndex = index;
        _setting = false;
        if (index >= 0)
            Operations.ScrollIntoView(index);
    }

    private void ShowReadout()
    {
        if (_line < 0)
        {
            Readout.Text = T("Click a move or a cut surface to find its line.");
            return;
        }
        var path = _program.Toolpath;
        if (path.ProgrammedMovesOnLine(_line) is not { Count: > 0 } moves)
        {
            Readout.Text = T($"Line {_line + 1}: no motion");
            return;
        }
        var move = path.ProgrammedMoves[moves[0]];
        double k = path.InchUnits ? 1 / 25.4 : 1;
        string Point(Vec3 p) => FormattableString.Invariant($"({(path.IsTurning ? 2 : 1) * p.X * k:0.###}, {p.Y * k:0.###}, {p.Z * k:0.###})");
        LocalText kind = move.Kind switch
        {
            MoveKind.Rapid => "Rapid",
            MoveKind.Linear => "Linear",
            MoveKind.ArcClockwise => "Arc, clockwise",
            _ => "Arc, counter-clockwise",
        };
        Readout.Text = $"{T($"Line {_line + 1}")}: {kind.Local} {Point(move.Start)} → {Point(move.End)}" + (move.IsRapid ? "" : FormattableString.Invariant($"  F{move.Feed * k:0.###}"));
    }

    private void LineBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || !int.TryParse(LineBox.Text, CultureInfo.InvariantCulture, out int line))
            return;
        line = Math.Clamp(line - 1, 0, Math.Max(0, _program.Toolpath.LineCount - 1));
        GoTo(line, _program.Toolpath.MovesOnLine(line) is { Count: > 0 } moves ? moves[^1] : -1, atEnd: true);
        e.Handled = true;
    }

    // ---------------------------------------------------------------- stock

    private void FillStock()
    {
        var (min, max) = _program.Stock is { } stock ? (stock.Min, stock.Max) : default;
        (FromX.Text, FromY.Text, FromZ.Text) = (Number(min.X), Number(min.Y), Number(min.Z));
        (ToX.Text, ToY.Text, ToZ.Text) = (Number(max.X), Number(max.Y), Number(max.Z));
        FromX.Focus();
        FromX.SelectAll();

        static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
    }

    private void TakeStock()
    {
        var values = new double[6];
        TextBox[] fields = [FromX, FromY, FromZ, ToX, ToY, ToZ];
        for (int i = 0; i < fields.Length; i++)
        {
            if (!double.TryParse(fields[i].Text?.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]) || !double.IsFinite(values[i]))
            {
                fields[i].Focus();
                return;
            }
        }
        var stock = new StockBox(new Vec3(values[0], values[1], values[2]), new Vec3(values[3], values[4], values[5]));
        if (stock.IsValid)
            UseStock(stock);
    }

    private void UseStock(StockBox? stock)
    {
        StockButton.Flyout!.Hide();
        _ownStock = stock;
        Reload();
    }

    /// <summary>The stock cut up to the tool while simulating, otherwise the finished part.</summary>
    private void ShowStock()
    {
        if (!StockItem.IsChecked)
        {
            Scene.Show((CutStock?)null);
            return;
        }
        if (_simulating && _program.Timeline.MoveCount > 0)
        {
            _cutting ??= new CutStock(_program);
            _cutting.AdvanceTo(_program.Timeline.Locate(_time));
            Scene.Show(_cutting);
            return;
        }
        Scene.Show(_finished);
    }

    // ---------------------------------------------------------------- simulation

    private void PlayOrPause()
    {
        if (_playing)
            Pause();
        else
            Play();
    }

    private void Play()
    {
        if (_program.Timeline.MoveCount == 0 || TopLevel.GetTopLevel(this) is not { } window)
            return;
        if (!_simulating || _time >= _program.Timeline.TotalSeconds - 1e-9)
            _time = 0;
        _playing = true;
        PlayIcon.Data = PauseShape;
        _clock.Restart();
        _lastPicture = default;
        window.RequestAnimationFrame(NextPicture);
    }

    private void NextPicture(TimeSpan _)
    {
        if (!_playing)
            return;
        var now = _clock.Elapsed;
        double passed = Math.Min((now - _lastPicture).TotalSeconds, 0.1);
        _lastPicture = now;
        double to = _time + passed * Speeds[Math.Max(0, SpeedBox.SelectedIndex)];
        if (to >= _program.Timeline.TotalSeconds)
        {
            Pause();
            JumpTo(_program.Timeline.TotalSeconds);
            return;
        }
        JumpTo(to);
        TopLevel.GetTopLevel(this)?.RequestAnimationFrame(NextPicture);
    }

    private void Pause()
    {
        if (!_playing)
            return;
        _playing = false;
        PlayIcon.Data = PlayShape;
        ShowStock(); // it may have stayed a moment behind
    }

    private void Stop()
    {
        Pause();
        (_simulating, _time) = (false, 0);
        ShowTime();
        Scene.Show((TimelinePosition?)null);
        ShowStock();
    }

    private void Step(int direction)
    {
        var timeline = _program.Timeline;
        if (timeline.MoveCount == 0 || (direction < 0 && !_simulating))
            return;
        Pause();
        var at = timeline.Locate(_simulating ? _time : 0);
        int move = direction < 0 ? at.MoveIndex - 1 : _simulating && at is { Fraction: >= 1 - 1e-6, Swing: >= 1 - 1e-6 } ? at.MoveIndex + 1 : at.MoveIndex;
        JumpTo(move < 0 ? 0 : EndOf(Math.Min(move, timeline.MoveCount - 1)));
    }

    /// <summary>Just before the next move begins: the tool is still on this one.</summary>
    private double EndOf(int move) => Math.Max(_program.Timeline.StartOf(move), _program.Timeline.StartOf(move + 1) - 1e-9);

    private void JumpTo(double seconds)
    {
        if (_program.Timeline.MoveCount == 0)
            return;
        _simulating = true;
        _time = Math.Clamp(seconds, 0, _program.Timeline.TotalSeconds);
        var at = _program.Timeline.Locate(_time);
        Scene.Show(at);
        // While it plays, a stock that takes long to cut stays a moment behind, so that the mouse and the buttons have their turn.
        if (!_playing || _stockCost <= 8 || Stopwatch.GetElapsedTime(_stockDone).TotalMilliseconds >= _stockCost)
        {
            long before = Stopwatch.GetTimestamp();
            ShowStock();
            _stockCost = Stopwatch.GetElapsedTime(before).TotalMilliseconds + Scene.PictureTime;
            _stockDone = Stopwatch.GetTimestamp();
        }
        ShowTime();
        int line = at.MoveIndex >= 0 ? _program.Toolpath.Moves[at.MoveIndex].Line : -1;
        if (line == _line)
            return;
        Highlight(line);
        if (line >= 0)
            ShowInText(line, follow: true);
    }

    private void ShowTime()
    {
        _setting = true;
        TimeSlider.Value = _time;
        _setting = false;
        ShowClock();
    }

    private void ShowClock() => Clock.Text = $"{ClockText.Of(_time)} / {ClockText.Of(_program.Timeline.TotalSeconds)}";

    // ---------------------------------------------------------------- keys

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled)
            return;
        if (e is { Key: Key.O, KeyModifiers: KeyModifiers.Control })
        {
            _ = Ask();
            e.Handled = true;
            return;
        }
        // While something is written, the keys are its own; those with Ctrl or Alt belong to the system and to Notepad++.
        if (e.Source is TextBox or AvaloniaEdit.Editing.TextArea || (e.KeyModifiers & ~KeyModifiers.Shift) != 0)
            return;
        switch (e.Key)
        {
            case Key.F: Scene.Fit(); break;
            case Key.Space: PlayOrPause(); break;
            case Key.Right: Step(+1); break;
            case Key.Left: Step(-1); break;
            case Key.Home: Pause(); JumpTo(0); break;
            case Key.End: Pause(); JumpTo(_program.Timeline.TotalSeconds); break;
            case Key.Escape: Stop(); break;
            case Key.M: StockItem.IsChecked = !StockItem.IsChecked; break;
            case Key.O: (_panelChosen, PanelItem.IsChecked) = (true, !PanelItem.IsChecked); break;
            case Key.C: NextColours(); break;
            case Key.D1 or Key.NumPad1: Scene.Turn(StandardView.Isometric); break;
            case Key.D2 or Key.NumPad2: Scene.Turn(StandardView.Top); break;
            case Key.D3 or Key.NumPad3: Scene.Turn(StandardView.Front); break;
            case Key.D4 or Key.NumPad4: Scene.Turn(StandardView.Right); break;
            default: return;
        }
        e.Handled = true;
    }

    // ---------------------------------------------------------------- Notepad++

    private void ShowLink(LocalText text) => LinkText.Text = text.Local;

    /// <summary>The text beside the 3D view is for a program without Notepad++: with it, there would be two.</summary>
    private void ShowEditor()
    {
        bool shown = !_docked && _revision is null;
        if (shown == Editor.IsVisible)
            return;
        Editor.IsVisible = EditorSplitter.IsVisible = shown;
        (Body.ColumnDefinitions[3].Width, Body.ColumnDefinitions[4].Width) = shown ? (new GridLength(4), new GridLength(360)) : (new GridLength(0), new GridLength(0));
    }

    /// <summary>Operations and messages.</summary>
    private void ShowPanel()
    {
        bool shown = PanelItem.IsChecked;
        SidePanel.IsVisible = PanelSplitter.IsVisible = shown;
        (Body.ColumnDefinitions[0].Width, Body.ColumnDefinitions[1].Width) = shown ? (new GridLength(220), new GridLength(4)) : (new GridLength(0), new GridLength(0));
    }

    private void Take(BridgeMessage message)
    {
        switch (message)
        {
            case HelloMessage hello:
                ShowLink($"Notepad++: connected ({hello.Client})");
                break;
            case DocumentMessage document:
                _revision = document.Revision;
                ShowEditor();
                Load(document.Text, document.Path == "" ? null : document.Path);
                break;
            case SelectionMessage selection:
                Highlight(selection.First, selection.Last);
                break;
            case CaretMessage caret when caret.Line != _line || _lastLine >= 0:
                if (_simulating && !_playing && _program.Toolpath.MovesOnLine(caret.Line) is { Count: > 0 } moves)
                {
                    _line = caret.Line; // it came from there: it is not sent back
                    JumpTo(EndOf(moves[^1]));
                }
                Highlight(caret.Line);
                break;
        }
    }

    /// <summary>Errors and warnings for the margin of Notepad++, and what the codes of this control do, for its tips.</summary>
    private void TellEditor(LoadedProgram program)
    {
        if (_revision is not long revision)
            return;
        var items = program.Toolpath.Diagnostics.Where(d => d.Line >= 0 && d.Severity != DiagnosticSeverity.Info)
            .Select(d => new EditorDiagnostic(d.Line, d.Severity == DiagnosticSeverity.Error ? "error" : "warning", d.Text.Local)).ToArray();
        var codes = CodeReference.UsedIn(program.Text.Split('\n'), program.Toolpath.Dialect, program.Toolpath.IsWireEdm);
        _ = _bridge.SendAsync(new DiagnosticsMessage(program.Path ?? "", items, revision, codes.ToDictionary(c => c.Key, c => c.Value.Local)));
    }
}
