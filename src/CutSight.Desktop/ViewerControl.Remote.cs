using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CutSight.Desktop.Rendering;
using CutSight.Core.Analysis;
using CutSight.Core.Bridge;
using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Parts;
using CutSight.Core.Remote;
using OpenTK.Graphics.OpenGL4;
using PixelFormat = OpenTK.Graphics.OpenGL4.PixelFormat;

namespace CutSight.Desktop;

/// <summary>What an AI program on this computer asks of the viewer (see <see cref="ViewerTools"/>), when the settings allow it.</summary>
public partial class ViewerControl
{
    private const int MessagesAtOnce = 200, LinesAtOnce = 500;
    private const long LargestProgram = 64L << 20;
    private const double LargestPicture = 1920;
    private static readonly TimeSpan ReadingTime = TimeSpan.FromSeconds(90), EditorTime = TimeSpan.FromSeconds(3), EditTime = TimeSpan.FromSeconds(8),
        FixtureTime = TimeSpan.FromSeconds(10), FrameTime = TimeSpan.FromSeconds(3);

    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private RemoteServer? _remote;
    private TaskCompletionSource<Bitmap>? _frameWanted;

    /// <summary>Listens or stops, as the settings say.</summary>
    private async Task UpdateRemote()
    {
        if (_settings.AllowTools == (_remote is not null) || _settings.Temporary)
            return;
        if (_settings.AllowTools)
        {
            _remote = new RemoteServer(RemoteServer.PipeName, request => Dispatcher.UIThread.InvokeAsync(() => RunTool(request)));
            return;
        }
        await EndRemote();
    }

    private async Task EndRemote()
    {
        var remote = _remote;
        _remote = null;
        if (remote is not null)
            await remote.DisposeAsync();
    }

    private async void AllowTools_Click(object sender, RoutedEventArgs e)
    {
        _settings.AllowTools = AllowToolsCheck.IsChecked == true;
        SaveSettings();
        AllowToolEditsCheck.IsEnabled = CopyToolsButton.IsEnabled = _settings.AllowTools;
        await UpdateRemote();
    }

    private void AllowToolEdits_Click(object sender, RoutedEventArgs e)
    {
        _settings.AllowToolEdits = AllowToolEditsCheck.IsChecked == true;
        SaveSettings();
    }

    /// <summary>The entry that programs such as Claude Desktop have in their list of MCP servers.</summary>
    private async void CopyTools_Click(object sender, RoutedEventArgs e)
    {
        var entry = new JsonObject
        {
            ["mcpServers"] = new JsonObject
            {
                ["cutsight"] = new JsonObject { ["command"] = Program.Own, ["args"] = new JsonArray(Program.ToolsArgument) },
            },
        };
        CopyToolsText.Text = await Dialogs.Copy(this, entry.ToJsonString(Readable))
            ? T("Copied. Paste it in the MCP settings of the AI program, then start that program again.")
            : T("The clipboard is in use by another program. Try again.");
        CopyToolsText.IsVisible = true;
    }

    private async Task<RemoteAnswer> RunTool(RemoteRequest request)
    {
        if (request.Tool == ViewerTools.Open)
        {
            if (await OpenForTool(request.Text("path")) is { } problem)
                return RemoteAnswer.Fail(problem);
        }
        if (!await WhenReady())
            return RemoteAnswer.Fail("CutSight is still reading the program or cutting its stock. Try again in a moment.");
        return request.Tool switch
        {
            ViewerTools.Status or ViewerTools.Open => Json(await StatusForTool()),
            ViewerTools.Messages => MessagesForTool(request),
            ViewerTools.Lines => LinesForTool(request),
            ViewerTools.Edit => await EditForTool(request),
            ViewerTools.Operations => Json(OperationsForTool()),
            ViewerTools.Simulate => SimulateForTool(request),
            ViewerTools.Show => await ShowForTool(request),
            ViewerTools.MeasureProgram => MeasureProgramForTool(request),
            ViewerTools.Holes => Json(Measurements.Holes(_toolpath, Math.Max(0, request.Whole("skip") ?? 0))),
            ViewerTools.MeasureStock => MeasureStockForTool(request),
            ViewerTools.Compare => await CompareForTool(request),
            ViewerTools.Screenshot => await PictureForTool(view: request.Text("what") == "view"),
            _ => RemoteAnswer.Fail("This version of CutSight does not have the tool."),
        };
    }

    private static RemoteAnswer Json(JsonNode node) => new(node.ToJsonString(Readable));

    /// <summary>The program is read and its stock cut. A hidden stock is not cut, so that is not waited for.</summary>
    private async Task<bool> WhenReady()
    {
        long end = Environment.TickCount64 + (long)ReadingTime.TotalMilliseconds;
        while (_parseCancel is not null || (StockIsPending && StockCheck.IsChecked == true))
        {
            if (Environment.TickCount64 > end)
                return false;
            await Task.Delay(50);
        }
        // Its messages come last. Without them the rest is still worth an answer: the check in status says that it is running.
        end = Math.Min(end, Environment.TickCount64 + (long)FixtureTime.TotalMilliseconds);
        while (_fixture is not null && _fixtureHits is null && Environment.TickCount64 < end)
            await Task.Delay(50);
        return true;
    }

    /// <summary>
    /// Opens a program for a tool; returns why not. Only files that are NC programs by their name: what is opened can be read by the AI
    /// program, which must not reach other files of the user in this way.
    /// </summary>
    private async Task<string?> OpenForTool(string? path)
    {
        if (ReadableByTool(path) is { } problem)
            return problem;
        // Notepad++ sends the text of its tab a moment later, and that one stays: the file may have changed since it was opened there.
        var came = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string file = Path.GetFullPath(path!);
        _documentCame = sent =>
        {
            if (string.Equals(sent, file, StringComparison.OrdinalIgnoreCase))
                came.TrySetResult();
        };
        try
        {
            await NotepadComes(); // just started, for this program
            OpenProgram(path!);
            if (NotepadConnected)
                await Task.WhenAny(came.Task, Task.Delay(EditorTime));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "The file could not be read: " + ex.Message;
        }
        finally
        {
            _documentCame = null;
        }
    }

    /// <summary>Told the path of each document that Notepad++ sends, while a tool waits for one.</summary>
    private Action<string>? _documentCame;

    /// <summary>Told what came of an edit, while a tool waits for it.</summary>
    private Action<EditedMessage>? _editAnswered;

    /// <summary>
    /// Puts lines that an AI program wrote into Notepad++, never into a file: one Undo takes them back, and saving stays with the
    /// person. Refused as an answer, not in a window on the screen.
    /// </summary>
    private async Task<RemoteAnswer> EditForTool(RemoteRequest request)
    {
        if (!_settings.AllowToolEdits)
            return RemoteAnswer.Fail("The person has not allowed changes. They can: CutSight, Settings, AI programs, \"Let them also change the program in Notepad++\". Until then give them the lines as text.");
        if (_text is not { } text)
            return RemoteAnswer.Fail("No program is open.");
        if (!EditsInEditor || _bridge is not { IsConnected: true } link)
            return RemoteAnswer.Fail("The program is not open in Notepad++, with CutSight connected to it. Lines are changed only there. Nothing was changed.");
        if (_editAnswered is not null)
            return RemoteAnswer.Fail("Another edit is under way. Nothing was changed.");
        var (edits, unread) = LineEdit.Read(request);
        if (unread is not null)
            return RemoteAnswer.Fail(unread);
        var (edit, problem) = LineEdit.Combine(text, edits);
        if (edit is null)
            return RemoteAnswer.Fail(problem!);

        var before = AllMessages().Select(Told).ToHashSet();
        long revision = _editorRevision!.Value;
        var answered = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _editAnswered = m =>
        {
            if (m.Revision == revision)
                answered.TrySetResult(m.Problem);
        };
        try
        {
            if (!await link.SendAsync(EditMessage.For(_textPath ?? "", edit, revision) with { Answer = true }))
                return RemoteAnswer.Fail("Notepad++ is not connected any more. Nothing was changed.");
            if (await Task.WhenAny(answered.Task, Task.Delay(EditTime)) != answered.Task)
                return RemoteAnswer.Fail("Notepad++ did not answer, so it is NOT KNOWN whether the lines were changed. It may show a window that waits for the person, "
                    + "or its CutSight plugin is older than the viewer and needs Notepad++ started again. Read program_lines before you try again.");
        }
        finally
        {
            _editAnswered = null;
        }
        if (await answered.Task is { Length: > 0 } refused)
        {
            return RemoteAnswer.Fail("Nothing was changed. " + refused switch
            {
                "front" => "Another tab is in front in Notepad++. open_program brings the program back.",
                "readonly" => "The file is read-only in Notepad++.",
                "characters" => "The file is not Unicode and cannot hold a character of new_text. Write it without accents and special signs.",
                _ => "The person has changed the program meanwhile. Read the lines again.",
            });
        }
        int count = edit.Lines.Count + edit.Removed.Count;
        ToolTip.SetTip(SelectionStatus, SelectionStatus.Text = T($"An AI program changed {count} {count:line|lines}; Undo in Notepad++ takes it back."));
        if (!await WhenReady())
            return new RemoteAnswer("The lines were changed. CutSight is still reading the program: ask for status and messages in a moment.");
        var added = AllMessages().Where(m => !before.Contains(Told(m))).ToList();
        return Json(new JsonObject
        {
            ["changed"] = "in Notepad++, not saved. One Undo there takes it back.",
            ["newMessages"] = MessagesJson(added.OrderByDescending(m => m.Severity).ThenBy(m => m.Line).Take(MessagesAtOnce)),
            ["status"] = await StatusForTool(),
        });

        // Without the line: those under the change have moved.
        static (DiagnosticSeverity, string) Told(Diagnostic m) => (m.Severity, m.Message);
    }

    /// <summary>Whether the file on the disk has the text that the tools speak of; null without a file.</summary>
    private async Task<string?> FileForTool()
    {
        if (_path is not { } path || _text is not { } text || !Path.IsPathFullyQualified(path))
            return null;
        bool fromEditor = _editorRevision is not null && !OwnTextInUse;
        try
        {
            if (await Task.Run(() => ProgramFile.Read(File.ReadAllBytes(path)).Holds(text)))
                return "the same text";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "could not be read: " + ex.Message;
        }
        return fromEditor
            ? "ANOTHER text than the one in Notepad++. The tools speak of the text in Notepad++. Either it has changes that are not saved, or the file was written by another program since; "
              + "then the person has to load it again there (File, Reload from Disk), which drops changes that are not saved."
            : OwnTextInUse && _own!.Unsaved ? "ANOTHER text than the one read here: the person has changes in CutSight that are not saved."
            : "ANOTHER text than the one read here: it was written since. open_program reads it again.";
    }

    /// <summary>Why a tool must not read this file, or null.</summary>
    private static string? ReadableByTool(string? path, bool parts = false)
    {
        if (path is null || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
            return @"Give the full path with the drive, such as C:\NC\O1001.nc. The person can open files of the network in CutSight.";
        string extension = Path.GetExtension(path).ToLowerInvariant();
        bool program = extension.Length == 0 ? NumberedProgram().IsMatch(Path.GetFileName(path))
            : (extension != ".txt" && ProgramExtensions.Contains(extension)) || (parts && ModelFile.IsModel(path));
        if (!program)
            return $"Only files that are NC programs{(parts ? " or parts (STEP, STL)" : "")} by their name can be opened this way. The person can open others in CutSight.";
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists)
                return "There is no such file.";
            if (file.Length > LargestProgram)
                return "The file is too large.";
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "The file could not be read: " + ex.Message;
        }
    }

    /// <summary>A program without an extension, as controls name them: O1001, 1001.</summary>
    [GeneratedRegex(@"^[O%]?\d+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NumberedProgram();

    private async Task<JsonNode> StatusForTool()
    {
        var status = new JsonObject
        {
            ["cutsight"] = Running.Version.ToString(3),
            ["notepadPlusPlus"] = NotepadConnected ? "connected" : _bridge is null ? "not used: this window was opened by itself and has its own text" : "not connected",
            ["program"] = _path is { Length: > 0 } ? _path : _text is null ? null : "not saved",
        };
        if (_text is null)
        {
            status["note"] = _documentTooLarge ? "The document is too large to be read." : "No program is open.";
            return status;
        }
        status["textFrom"] = OwnTextInUse ? "the text beside the 3D view in CutSight" : _editorRevision is not null ? "Notepad++" : "the file";
        status["file"] = await FileForTool();
        var messages = AllMessages().ToList();
        status["control"] = ControlChoice.ReadAs(_toolpath);
        status["kind"] = _toolpath.IsWireEdm ? "wire EDM" : _toolpath.IsTurning ? "lathe" : "mill";
        if (_toolpath.IsTurning)
            status["coordinates"] = "In mm; x is a radius, though the program writes X as a diameter. Z is the axis of the spindle."
                + (_toolpath.Moves.Any(m => m.Driven is not null) ? " What driven tools cut is given on the part, which stands still while the tool goes round it: x along C0, y along C90." : "");
        else if (_toolpath.TurnedTable is not null)
            status["coordinates"] = "In mm, on the part, which stands still while the tool goes round it: at A0 as the program has them, at other angles of the rotary table turned about its axis along X.";
        else if (_toolpath.TurnsAxes)
            status["coordinates"] = "In mm, on the part, which stands still while the tool goes round it: as the program has them where all rotary axes are at 0, and with tool centre point control; else turned about the rotary axes.";
        status["programUnits"] = _toolpath.InchUnits ? "inch" : "mm";
        status["lines"] = _toolpath.LineCount;
        status["moves"] = _toolpath.Moves.Count;
        status["machiningSeconds"] = Round(_timeline.TotalSeconds);
        status["pathMm"] = _toolpath.Bounds.IsEmpty ? null : Box(_toolpath.Bounds.Min, _toolpath.Bounds.Max);
        status["messages"] = new JsonObject
        {
            ["errors"] = messages.Count(m => m.Severity == DiagnosticSeverity.Error),
            ["warnings"] = messages.Count(m => m.Severity == DiagnosticSeverity.Warning),
            ["info"] = messages.Count(m => m.Severity == DiagnosticSeverity.Info),
        };
        // In English, as the messages for the tools.
        status["checks"] = new JsonArray([.. ProgramChecks.Find(_toolpath, ChecksInput()).Select(c => new JsonObject
        {
            ["check"] = c.Name.English,
            ["result"] = c.State switch
            {
                CheckState.InOrder => "in order",
                CheckState.Limited => "nothing found, with something assumed or left out",
                CheckState.Warning => "warnings",
                CheckState.Error => "errors",
                CheckState.Running => "running",
                _ => "not checked",
            },
            ["note"] = c.Note?.English,
            ["lines"] = new JsonArray([.. c.Lines.Take(20).Select(l => JsonValue.Create(l + 1))]),
        })]);
        if (_stock is { } stock)
        {
            var box = Box(stock.Min, stock.Max);
            box["shape"] = stock.Shape.ToString().ToLowerInvariant();
            box["from"] = StockIsManual ? "set by the person" : CamStock is not null ? "the folder of the CAM program" : Core.Machining.StockBox.FromProgram(_toolpath) is null || StockIsFitted ? "estimated from the path" : "the program";
            box["shown"] = StockCheck.IsChecked == true;
            status["stockMm"] = box;
        }
        if (Cam is { } cam)
        {
            status["cam"] = new JsonObject
            {
                ["folder"] = cam.Folder,
                ["part"] = cam.Part is null ? null : "compare without a path compares with it",
                ["fixtures"] = cam.Fixtures,
                ["tools"] = new JsonArray([.. cam.Tools.Keys.Order().Select(t => JsonValue.Create(t))]),
                ["workOffset"] = $"G{cam.WorkCode}",
                ["zeroInModelMm"] = Point(cam.Origin),
            };
        }
        status["simulation"] = SimulationForTool();
        return status;
    }

    private static JsonObject Box(Vec3 min, Vec3 max) => new() { ["min"] = Point(min), ["max"] = Point(max) };

    private static JsonArray Point(Vec3 p) => Measurements.Point(p);

    private static JsonNode? Round(double value) => Measurements.Number(value);

    private JsonObject SimulationForTool()
    {
        if (!_simActive || _timeline.MoveCount == 0)
            return new JsonObject { ["on"] = false };
        var position = _timeline.Locate(_simTime);
        var move = _toolpath.Moves[Math.Max(position.MoveIndex, 0)];
        var operation = _toolpath.Operations.FirstOrDefault(o => position.MoveIndex >= o.FirstMove && position.MoveIndex <= o.LastMove);
        return new JsonObject
        {
            ["on"] = true,
            ["playing"] = _playing,
            ["seconds"] = Round(_simTime),
            ["line"] = move.Line + 1,
            ["text"] = LineText(move.Line),
            ["positionMm"] = Point(position.Position),
            ["operation"] = operation?.Number,
            ["machine"] = _readoutText,
        };
    }

    private IEnumerable<Diagnostic> AllMessages() => _toolpath.Diagnostics.Concat(_camRead?.Messages ?? []).Concat(_stockMessages).Concat(_fixtureMessages);

    private RemoteAnswer MessagesForTool(RemoteRequest request)
    {
        var least = request.Text("least") switch
        {
            "error" => DiagnosticSeverity.Error,
            "warning" => DiagnosticSeverity.Warning,
            _ => DiagnosticSeverity.Info,
        };
        var messages = AllMessages().Where(m => m.Severity >= least).OrderByDescending(m => m.Severity).ThenBy(m => m.Line).ToList();
        int skip = Math.Max(0, request.Whole("skip") ?? 0);
        return Json(new JsonObject
        {
            ["total"] = messages.Count,
            ["messages"] = MessagesJson(messages.Skip(skip).Take(MessagesAtOnce)),
        });
    }

    private static JsonArray MessagesJson(IEnumerable<Diagnostic> messages) => new([.. messages.Select(m => new JsonObject
    {
        ["line"] = m.Line >= 0 ? m.Line + 1 : null,
        ["severity"] = m.Severity.ToString().ToLowerInvariant(),
        ["kind"] = m.Kind == DiagnosticKind.General ? null : m.Kind.ToString(),
        ["text"] = m.Message,
    })]);

    private string[]? _toolLines;
    private string? _toolLinesOf;

    /// <summary>The lines of the program, split once for each text.</summary>
    private string[] ProgramLines()
    {
        if (_toolLines is null || !ReferenceEquals(_toolLinesOf, _text))
            (_toolLinesOf, _toolLines) = (_text, _text?.Split('\n') ?? []);
        return _toolLines;
    }

    private string? LineText(int line) => line >= 0 && line < ProgramLines().Length ? ProgramLines()[line].TrimEnd('\r') : null;

    private RemoteAnswer LinesForTool(RemoteRequest request)
    {
        int count = ProgramLines().Length;
        if (request.Whole("first") is not int first || request.Whole("last") is not int last || first < 1 || last < first)
            return RemoteAnswer.Fail("Give first and last, counted from 1.");
        if (first > count)
            return RemoteAnswer.Fail($"The program has {count} lines.");
        last = (int)Math.Min(Math.Min((long)last, first + LinesAtOnce - 1L), count);
        return new RemoteAnswer(string.Join('\n', Enumerable.Range(first, last - first + 1).Select(n => $"{n}\t{LineText(n - 1)}")));
    }

    private JsonArray OperationsForTool() => new([.. _toolpath.Operations.Select((operation, i) =>
    {
        var (first, last) = Core.Toolpaths.Operation.LinesOf(_toolpath.Operations, i, _toolpath.ProgrammedMoves);
        var tool = _toolpath.Tools.GetValueOrDefault(operation.Tool);
        var (start, end) = _timeline.SpanOf(operation);
        return (JsonNode)new JsonObject
        {
            ["number"] = operation.Number,
            [_toolpath.IsWireEdm ? "offset" : "tool"] = operation.Tool,
            ["shape"] = tool?.ShapeName.English,
            [_toolpath.IsWireEdm ? "cutWidthMm" : "diameterMm"] = tool is null ? null : Round(tool.Diameter),
            ["comment"] = tool?.Description,
            ["side"] = operation.LastMove >= 0 && _toolpath.Moves[operation.LastMove].Second is not null ? "second spindle" : null,
            ["firstLine"] = first + 1,
            ["lastLine"] = last + 1,
            ["seconds"] = Round(end - start),
            ["feedMm"] = Round(operation.FeedLength),
            ["rapidMm"] = Round(operation.RapidLength),
            ["hidden"] = _renderer.HiddenOperations.Contains(operation.Number),
        };
    })]);

    private RemoteAnswer MeasureProgramForTool(RemoteRequest request)
    {
        if (request.Whole("line") is not int line)
            return RemoteAnswer.Fail("Give line, counted from 1.");
        int? other = request.Whole("other_line");
        return Measurements.Program(_toolpath, line, other) is { } measured ? Json(measured)
            : RemoteAnswer.Fail($"Line {(other is int second && Measurements.Program(_toolpath, line) is not null ? second : line)} makes no move.");
    }

    private RemoteAnswer MeasureStockForTool(RemoteRequest request)
    {
        if (_toolpath.IsTurning)
        {
            if (request.Number("z") is not double along)
                return RemoteAnswer.Fail("Give z, in millimetres: a turned part is measured across its axis there.");
            return (_renderer.Turned ?? (_simActive ? null : _turnedRun?.Result)) is { } part ? Json(Measurements.Turned(part, along))
                : RemoteAnswer.Fail(_stock is null ? "There is no stock." : "The stock is hidden: show it with the tool show, or leave the simulation.");
        }
        if (request.Number("x") is not double x || request.Number("y") is not double y)
            return RemoteAnswer.Fail("Give x and y, in millimetres.");
        // Hidden, the stock is only there as the finished part.
        if ((_renderer.StockMap ?? (_simActive ? null : _finalStock)) is not { } map || ProbeFor(map) is not { } probe)
            return RemoteAnswer.Fail(_stock is null ? "There is no stock." : "The stock is hidden: show it with the tool show, or leave the simulation.");
        return Json(Measurements.Stock(probe, map, x, y, request.Number("z")));
    }

    private async Task<RemoteAnswer> CompareForTool(RemoteRequest request)
    {
        bool lathe = _toolpath.IsTurning;
        if (lathe ? _turnedRun is null : _finalStock is null)
            return RemoteAnswer.Fail(_stock is null ? "There is no stock to compare." : "The stock is hidden: show it with the tool show first.");
        if (lathe ? _renderer.Turned is null : _renderer.StockMap is null)
            return RemoteAnswer.Fail("The stock is hidden: show it with the tool show.");
        if (request.Text("path") is { } path)
        {
            if (ReadableByTool(path, parts: true) is { } problem)
                return RemoteAnswer.Fail(problem);
            if (!ModelFile.IsModel(path))
            {
                CompareWithProgram(path);
            }
            else
            {
                string? program = _path;
                try
                {
                    if (await PrepareModel(path) is not { } problems)
                        return RemoteAnswer.Fail("The person stopped reading the part.");
                    if (!SamePath(program, _path))
                        return RemoteAnswer.Fail("Another program was opened while the part was read. Try again.");
                    LoadPart(path, problems);
                }
                catch (Exception ex) when (IsReadError(ex))
                {
                    return RemoteAnswer.Fail("The part could not be read: " + ex.Message);
                }
                StartComparing();
            }
        }
        else if (_part is null && _otherPath is null)
        {
            return RemoteAnswer.Fail("Nothing is being compared. Give the path of a part (.step, .stl) or of another program.");
        }
        else if (CompareButton.IsChecked != true)
        {
            StartComparing();
        }
        long end = Environment.TickCount64 + (long)ReadingTime.TotalMilliseconds;
        while (_part is null && (lathe ? _turnedReference is null : _otherPart is null) && _otherProblem is null && Environment.TickCount64 < end)
            await Task.Delay(50); // the other program is cut in the background
        double tolerance = request.Number("tolerance") is double t and >= 0 ? t : CompareToleranceMm();
        bool ready = await WhenReady();
        JsonObject answer;
        if (ready && lathe && _renderer.Turned is { } turned && TurnedReferenceFor(turned) is { } model)
            answer = Measurements.Comparison(model.Compare(turned, _toolpath, tolerance, LeftOutOf(model)), model, tolerance, turned.Step);
        else if (ready && !lathe && _renderer.StockMap is { } map && ReferenceFor(map) is { } with)
            answer = Measurements.Comparison(with.Compare(map, tolerance), tolerance, map.Cell);
        else
            return RemoteAnswer.Fail(_otherProblem?.English ?? (lathe && _turnedReference is { IsThere: false } ? "The part is not in the bar: it must be in the coordinates of the program, turned about Z."
                : "The comparison is not ready. Try again in a moment."));
        answer.Insert(0, "with", _part is not null ? _partName : _otherVersion?.English ?? Path.GetFileName(_otherPath));
        if (_part is null && _otherProblem is { } note)
            answer["note"] = note.English;
        if (_part is not null && _partProblems.Count > 0)
            answer["note"] = string.Join(" ", _partProblems.Select(p => p.English));
        if (_part is null && _otherToolpath is { } before)
        {
            var (now, fixture, more, stock, held) = (_toolpath, Clamping, FixtureShape, _stock, _fixture is not null);
            answer["changes"] = Measurements.Changes(await Task.Run(() => !held || now.IsTurning ? ProgramChanges.Find(before, now)
                : ProgramChanges.Find(before, now, FixtureClearance.Find(before, fixture, stock, more), FixtureClearance.Find(now, fixture, stock, more))));
        }
        return Json(answer);
    }

    private RemoteAnswer SimulateForTool(RemoteRequest request)
    {
        if (_timeline.MoveCount == 0)
            return RemoteAnswer.Fail("There is no program with moves.");
        Pause();
        if (request.Whole("line") is int line)
        {
            var moves = _toolpath.MovesOnLine(line - 1);
            if (moves.Count == 0)
            {
                int next = _toolpath.Moves.Where(m => m.Line >= line).Select(m => m.Line).DefaultIfEmpty(-1).Min();
                return RemoteAnswer.Fail($"Line {line} makes no move." + (next < 0 ? "" : $" The next one that does is line {next + 1}."));
            }
            int last = moves[0]; // a line of a subprogram or a loop runs more than once: its first time
            foreach (int move in moves.Skip(1).TakeWhile((move, i) => move == moves[i] + 1))
                last = move;
            JumpTo(EndOf(last));
        }
        else if (request.Number("seconds") is double seconds)
        {
            JumpTo(seconds);
        }
        else
        {
            switch (request.Text("to"))
            {
                case "start": JumpTo(0); break;
                case "end": JumpTo(_timeline.TotalSeconds); break;
                case "next": StepForward(); break;
                case "previous": StepBack(); break;
                case "off": StopSimulation(); break;
                default: return RemoteAnswer.Fail("Give line, seconds or to.");
            }
        }
        return Json(SimulationForTool());
    }

    private async Task<RemoteAnswer> ShowForTool(RemoteRequest request)
    {
        const float degree = MathF.PI / 180, level = 0, above = 89.9f * degree;
        if (request.Text("view") is { } view)
        {
            (float Yaw, float Pitch)? from = view switch
            {
                "iso" => (-45 * degree, 35.264f * degree),
                "top" => (-90 * degree, above),
                "bottom" => (-90 * degree, -above),
                "front" => (-90 * degree, level),
                "back" => (90 * degree, level),
                "right" => (0, level),
                "left" => (180 * degree, level),
                _ => null,
            };
            if (from is not { } at)
                return RemoteAnswer.Fail("There is no such view.");
            (_camera.Yaw, _camera.Pitch) = at;
        }
        if (request.Number("turn") is double turn)
            _camera.Yaw = (float)Math.IEEERemainder(turn, 360) * degree;
        if (request.Number("tilt") is double tilt)
            _camera.Pitch = Math.Clamp((float)tilt * degree, -above, above);
        if (request.Flag("stock") is bool stock && stock != (StockCheck.IsChecked == true))
        {
            StockCheck.IsChecked = stock;
            StockCheck_Click(this, new RoutedEventArgs());
            await WhenReady();
        }
        if (SectionForTool(request) is { } problem)
            return RemoteAnswer.Fail(problem);
        if (request.Whole("operation") is int operation)
        {
            if (operation != 0 && _toolpath.Operations.All(o => o.Number != operation))
                return RemoteAnswer.Fail($"There is no operation {operation}. The tool operations lists them.");
            ShowOnlyOperation(operation == 0 ? null : operation);
        }
        if (request.Text("view") is not null)
            Fit();
        View.Draw();
        if (request.Number("zoom") is double zoom && zoom > 0)
        {
            if (await DrawFrame() is null) // the view is fitted when it is drawn
                return NotDrawn;
            _camera.Zoom((float)Math.Clamp(1 / zoom, 1e-3, 1e3), 0, 0, (float)ViewHost.Bounds.Height);
            View.Draw();
        }
        return new RemoteAnswer(string.Create(CultureInfo.InvariantCulture,
            $"Seen from turn {_camera.Yaw / degree:0.#}°, tilt {_camera.Pitch / degree:0.#}°; stock {(StockCheck.IsChecked == true ? "shown" : "hidden")}; section {SectionText()}; ")
            + (_renderer.HiddenOperations.Count == 0 ? "all operations shown." : $"{_renderer.HiddenOperations.Count} of {_toolpath.Operations.Count} operations hidden."));
    }

    /// <summary>Sets the section as a tool asks for it; returns why not.</summary>
    private string? SectionForTool(RemoteRequest request)
    {
        var (section, at, flip) = (request.Text("section"), request.Number("section_at"), request.Flag("section_flip"));
        if (section is null && at is null && flip is null)
            return null;
        if (section == "off")
        {
            SectionButton.IsChecked = false;
            Section_Click(this, new RoutedEventArgs());
            return null;
        }
        if (section is null && SectionButton.IsChecked != true)
            return "There is no section yet: give section too, x, y or z.";
        int axis = section switch { null => _sectionAxis, "x" => 0, "y" => 1, "z" => 2, _ => -1 };
        if (axis < 0)
            return "A section is across x, y or z, or off.";
        if (SectionSpan(axis) is not var (min, max))
            return "There is nothing to cut across that axis.";
        if (at is double level && (level < min || level > max))
            return string.Create(CultureInfo.InvariantCulture, $"The section can be from {"XYZ"[axis]}{min:0.###} to {"XYZ"[axis]}{max:0.###}.");
        SectionButton.IsChecked = true;
        MoveSection(axis, at ?? (section is null ? _sectionAt[axis] : null), flip ?? _sectionOther);
        return null;
    }

    private string SectionText()
    {
        if (SectionButton.IsChecked != true || _toolpath.IsTurning || SectionLevel is not double level)
            return "off";
        return string.Create(CultureInfo.InvariantCulture, $"at {"XYZ"[_sectionAxis]}{level:0.###}{(_sectionOther ? ", flipped" : "")}");
    }

    private RemoteAnswer NotDrawn => RemoteAnswer.Fail(View.Bounds.Width < 1 || View.Bounds.Height < 1
        ? "The 3D view of CutSight has no room in its window, so there is no picture. Make the window or the panel of Notepad++ larger."
        : "The graphics card did not draw the 3D view, so there is no picture. Bring CutSight to the front and try again.");

    private async Task<RemoteAnswer> PictureForTool(bool view)
    {
        if (await DrawFrame() is not { } frame)
            return NotDrawn;
        if (view)
            return new RemoteAnswer("", Png(frame));
        // A picture of a control leaves out what the graphics card draws: the frame stands in its place meanwhile.
        var panel = (Panel)View.Parent!;
        var image = new Image { Source = frame, Stretch = Stretch.Fill };
        panel.Children.Insert(panel.Children.IndexOf(View) + 1, image);
        try
        {
            UpdateLayout();
            return new RemoteAnswer("", Png(PictureOf(this, Math.Min(1, LargestPicture / Math.Max(Bounds.Width, Bounds.Height)))));
        }
        finally
        {
            panel.Children.Remove(image);
        }
    }

    /// <summary>Draws the 3D view and returns it, or null when there is no room for it on the screen.</summary>
    private async Task<Bitmap?> DrawFrame()
    {
        if (View.Bounds.Width < 1 || View.Bounds.Height < 1)
            return null;
        _frameWanted ??= new TaskCompletionSource<Bitmap>();
        var frame = _frameWanted.Task;
        View.Draw();
        return await Task.WhenAny(frame, Task.Delay(FrameTime)) == frame ? await frame : null;
    }

    /// <summary>At the end of a frame, while its context is current: hands over what was drawn.</summary>
    private void GiveFrame()
    {
        if (_frameWanted is not { } wanted)
            return;
        var area = new int[4];
        GL.GetInteger(GetPName.Viewport, area);
        int width = area[2], height = area[3], row = width * 4;
        if (width < 1 || height < 1)
            return;
        var pixels = new byte[row * height];
        GL.PixelStore(PixelStoreParameter.PackAlignment, 4);
        GL.ReadPixels(area[0], area[1], width, height, PixelFormat.Bgra, PixelType.UnsignedByte, pixels);
        var picture = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), Avalonia.Platform.PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using (var locked = picture.Lock())
        {
            for (int y = 0; y < height; y++) // OpenGL starts at the bottom
                Marshal.Copy(pixels, y * row, locked.Address + (height - 1 - y) * locked.RowBytes, row);
        }
        _frameWanted = null;
        wanted.SetResult(picture);
    }
}
