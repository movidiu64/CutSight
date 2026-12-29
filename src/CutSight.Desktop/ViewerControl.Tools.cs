using System.IO;
using CutSight.Core.Editing;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;

namespace CutSight.Desktop;

/// <summary>The tools of the program and those saved by name.</summary>
public partial class ViewerControl
{
    /// <summary>The tool of the program that the card is to show when it is filled.</summary>
    private int? _editedTool;

    private void SetUpTools()
    {
        ToolCard.Used += UseTool;
        ToolCard.Reset += number =>
        {
            (_editedTool, _) = (number, _shopStale.Add(ShopPage.Tools));
            if (_toolpath.IsWireEdm)
            {
                ResetWire();
                return;
            }
            if (InFileTools(number))
            {
                _toolTable.RemoveForFile(_path, number);
                Reload();
                return;
            }
            if (!InToolTable(number))
            {
                WriteSettings([], $"T{number}");
                return;
            }
            _toolTable.Remove(number);
            Reload();
        };
        ToolCard.Saved += tool =>
        {
            if (ToolLibrary.Save(tool) is { } problem)
                ToolCard.Fail(problem);
            else
                ToolCard.ShowSaved(ToolLibrary.Load(), _toolTable.Tools, tool);
        };
        ToolCard.Forgotten += tool =>
        {
            if (ToolLibrary.Remove(tool) is { } problem)
                ToolCard.Fail(problem);
            else
                ToolCard.ShowSaved(ToolLibrary.Load(), _toolTable.Tools, null);
        };
        ToolCard.TableForgotten += number =>
        {
            _toolTable.Remove(number);
            ToolCard.ShowSaved(ToolLibrary.Load(), _toolTable.Tools, null);
            Reload();
        };
        ToolCard.ModelAsked += AskToolModel;
    }

    /// <summary>
    /// The wire is no longer given: the comment loses its diameter and gap, and keeps what it says of the part and the speed. Without them
    /// there, those of the viewer go.
    /// </summary>
    private void ResetWire()
    {
        if (_toolpath.Settings is { WireDiameter: not null } own)
        {
            WriteSettings([.. new[] { SettingsComments.ForWire(null, null, own.PartHeight, own.WireFeed, _toolpath.InchUnits) }.OfType<SettingText>()], SettingsComments.Wire);
            return;
        }
        (_settings.WireDiameter, _settings.WireGap) = (null, 0);
        _settings.Save();
        Reload();
    }

    private async void AskToolModel()
    {
        if (await Dialogs.Open(this, T("Model of the tool"), ModelFilter) is { } file)
            await ReadToolModel(file);
    }

    /// <summary>Makes a tool of a model and shows it in the card. Nothing is kept of the file but the shape.</summary>
    private async Task ReadToolModel(string path)
    {
        string name = Path.GetFileName(path);
        ToolCard.ReadingModel(name);
        try
        {
            if (await PrepareModel(path) is { } problems)
                ToolCard.ShowModel(await Task.Run(() => ToolModel.Load(path)), name, problems);
            else
                ToolCard.ReadingModel(null);
        }
        catch (Exception ex) when (IsReadError(ex))
        {
            ToolCard.ReadingModel(null);
            ToolCard.Fail(T($"No tool could be made of {name}: {ex.Reason()}"));
        }
    }

    private void OperationEdit_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: OperationRow row })
            return;
        OpenShop(ShopPage.Tools, ToolOf(row.Operation));
    }

    /// <summary>The tool of an operation as the card knows it: a wire program has one, whatever its offsets are.</summary>
    private int ToolOf(Operation operation) => _toolpath.IsWireEdm ? 0 : operation.Tool;

    /// <summary>Whether a tool is the one of the tool table: the comments of the program and the folder of its CAM program win over it.</summary>
    private bool InToolTable(int number) => !_toolpath.IsWireEdm && !InFileTools(number) && _toolTable.Contains(number) && !InCam(number) && _toolpath.Settings?.Tools.ContainsKey(number) != true && !_toolpath.SaidTools.ContainsKey(number);

    /// <summary>Whether a tool was set by hand for this program alone, whose comment says something else.</summary>
    private bool InFileTools(int number) => !_toolpath.IsWireEdm && !_toolpath.IsTurning && !InCam(number) && _toolpath.Settings?.Tools.ContainsKey(number) != true
        && _toolTable.OfFile(_path).ContainsKey(number);

    private void ShowTools(int? number) =>
        ToolCard.Show(ToolsOfProgram(), SavedTool.UseOf(_toolpath), !string.IsNullOrWhiteSpace(_text), _toolpath.InchUnits, ToolLibrary.Load(), _toolTable.Tools, number);

    private List<ProgramTool> ToolsOfProgram()
    {
        if (string.IsNullOrWhiteSpace(_text))
            return [];
        var settings = _toolpath.Settings;
        if (_toolpath.IsWireEdm)
        {
            double? own = settings?.WireDiameter, known = own ?? _settings.WireDiameter;
            return
            [
                new(0, new ToolDefinition(0, ToolShape.Wire, known ?? 0.25, Description: known is null ? "assumed" : null) { WireGap = own is null ? known is null ? 0 : _settings.WireGap : settings?.WireGap ?? 0 },
                    own is not null ? T("From the program's CUTSIGHT comment.") : known is not null ? T("Set in the viewer, for every wire program.")
                    : T("The diameter of the wire is not known: it is worked out from the offset of the program."),
                    own is not null ? CanWrite ? T("Remove the comment") : null : known is not null ? T("Work it out from the program") : null,
                    own is not null ? T("Take the diameter and the gap of the wire out of the program's CUTSIGHT comment")
                    : T("Forget this wire: where a program does not say its diameter, it comes from the offset")),
            ];
        }
        return
        [
            .. _toolpath.Operations.DistinctBy(o => o.Tool).OrderBy(o => o.Tool).Select(operation =>
            {
                int number = operation.Tool;
                bool inTable = InToolTable(number) && !_toolpath.IsTurning, set = InFileTools(number), inComment = settings?.Tools.ContainsKey(number) == true;
                var tool = _toolpath.Tools.GetValueOrDefault(number)
                    ?? (operation.FirstMove >= 0 ? _toolpath.ToolFor(_toolpath.Moves[operation.FirstMove]) : ToolDefinition.Default(number, 10));
                string source = number == 0 && !inComment && !inTable ? T("Tool 0 (no tool change before these moves)")
                    : inComment ? T($"From the program's CUTSIGHT comment: {tool.Description}")
                    : InCam(number) ? T($"From {Cam!.Name}, written by CAM: {tool.Description}")
                    : set ? T("Set in the viewer, for this program alone.")
                    : inTable ? T("From the tool table.")
                    : tool.Description is not "assumed" ? T($"From the program comment: {tool.Description}")
                    : _toolpath.IsTurning ? T("Nothing in the program says what this tool is.")
                    : T($"Assumed Ø{tool.Diameter:0.###} mm flat end mill. Set the actual tool here.");
                return new ProgramTool(number, tool, source,
                    inTable || set ? T("Use the program's") : inComment && (CanWrite || _toolpath.IsTurning) ? T("Remove the comment") : null,
                    set ? T("Take the tool as the comment of the program says it") : inTable ? T("Remove this tool from the tool table") : T("Take the CUTSIGHT comment of this tool out of the program"))
                {
                    IsSaid = _toolpath.SaidTools.ContainsKey(number),
                    OnlyInProgram = CanWrite && (inComment || InCam(number)),
                };
            }),
        ];
    }

    /// <summary>
    /// Puts a tool into the program: as its CUTSIGHT comment, or, for a mill and a wire that are not to be written there, into the settings of the
    /// viewer. The tool table is that of the mill, so a lathe tool always goes into the program.
    /// </summary>
    private void UseTool(ToolDefinition tool, int number)
    {
        // The card stays open for the next tool; it shows this one as the program has it then.
        (_editedTool, _) = (number, _shopStale.Add(ShopPage.Tools));
        bool inch = _toolpath.InchUnits;
        if (!_toolpath.IsTurning)
            tool = tool with { Radial = null }; // only a lathe has them stand in two ways
        if (_toolpath.IsWireEdm)
        {
            var own = _toolpath.Settings;
            if (WritesInProgram || (own?.WireDiameter is not null && CanWrite))
            {
                // The height of the part and the speed that the comment has stay.
                WriteSettings([SettingsComments.ForWire(tool.Diameter, tool.WireGap > 0 ? tool.WireGap : null, own?.PartHeight, own?.WireFeed, inch)!.Value], SettingsComments.Wire);
                return;
            }
            (_settings.WireDiameter, _settings.WireGap) = (tool.Diameter, tool.WireGap);
            _settings.Save();
            Reload();
            return;
        }
        // Over a tool that CAM wrote only a comment wins, so another one goes into the program too; and over a comment nothing does.
        if (_toolpath.IsTurning || WritesInProgram || ((InCam(number) || _toolpath.Settings?.Tools.ContainsKey(number) == true) && CanWrite))
        {
            _toolTable.RemoveForFile(_path, number); // or it would come back when the comment is taken out
            var text = SettingsComments.For(tool, inch);
            WriteSettings([text], text.Key);
            return;
        }
        // The table is for programs that do not say what their tools are; one that does keeps its own.
        if (_toolpath.SaidTools.ContainsKey(number) && _path is { } path)
            _toolTable.SetForFile(path, tool);
        else
            _toolTable.Set(tool);
        Reload();
    }

    /// <summary>Runs the current program again, e.g. after a tool changed.</summary>
    private void Reload()
    {
        _settingsAt++; // what the settings give counts for the programs before this one too
        if (_text is not null)
            Load(_text, _textPath);
    }
}
