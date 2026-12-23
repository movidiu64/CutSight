using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using CutSight.Core.Editing;
using CutSight.Core.Toolpaths;

namespace CutSight.App;

/// <summary>The tools of the program and those saved by name.</summary>
public partial class ViewerControl
{
    /// <summary>The tool whose pencil opened the card.</summary>
    private int? _editedTool;

    private void SetUpTools()
    {
        ToolPopup.Opened += (_, _) => ShowTools(_editedTool);
        ToolCard.Used += UseTool;
        ToolCard.Reset += number =>
        {
            ToolPopup.IsOpen = false;
            if (_toolpath.IsWireEdm || !InToolTable(number))
            {
                WriteSettings([], _toolpath.IsWireEdm ? SettingsComments.Wire : $"T{number}");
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
    }

    private void ToolsItem_Click(object sender, RoutedEventArgs e)
    {
        _editedTool = null;
        (ToolPopup.PlacementTarget, ToolPopup.Placement, ToolPopup.HorizontalOffset) = (ControlMenuButton, PlacementMode.Bottom, 0);
        OpenFromMenu(ToolPopup);
    }

    private void OperationEdit_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: OperationRow row } button)
            return;
        if (_toolpath.IsWireEdm)
        {
            SetupPopup.IsOpen = true;
            return;
        }
        _editedTool = row.Operation.Tool;
        (ToolPopup.PlacementTarget, ToolPopup.Placement, ToolPopup.HorizontalOffset) = (button, PlacementMode.Right, 6);
        ToolPopup.IsOpen = true;
    }

    /// <summary>Whether a tool is the one of the tool table: a CUTSIGHT comment of the program wins over it.</summary>
    private bool InToolTable(int number) => _toolTable.Contains(number) && _toolpath.Settings?.Tools.ContainsKey(number) != true;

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
                    own is not null ? T("From the program's CUTSIGHT comment.") : known is not null ? T("From Machine setup, for every wire program.")
                    : T("The diameter of the wire is not known: it is worked out from the offset of the program.")),
            ];
        }
        return
        [
            .. _toolpath.Operations.DistinctBy(o => o.Tool).OrderBy(o => o.Tool).Select(operation =>
            {
                int number = operation.Tool;
                bool inTable = InToolTable(number) && !_toolpath.IsTurning, inComment = settings?.Tools.ContainsKey(number) == true;
                var tool = _toolpath.Tools.GetValueOrDefault(number)
                    ?? (operation.FirstMove >= 0 ? _toolpath.ToolFor(_toolpath.Moves[operation.FirstMove]) : ToolDefinition.Default(number, 10));
                string source = number == 0 && !inComment && !inTable ? T("Tool 0 (no tool change before these moves)")
                    : inComment ? T($"From the program's CUTSIGHT comment: {tool.Description}")
                    : inTable ? T("From the tool table.")
                    : tool.Description is not "assumed" ? T($"From the program comment: {tool.Description}")
                    : _toolpath.IsTurning ? T("Nothing in the program says what this tool is.")
                    : T($"Assumed Ø{tool.Diameter:0.###} mm flat end mill. Set the actual tool here.");
                return new ProgramTool(number, tool, source,
                    inTable ? T("Use the program's") : inComment && (WritesInProgram || _toolpath.IsTurning) ? T("Remove the comment") : null,
                    inTable ? T("Remove this tool from the tool table") : T("Take the CUTSIGHT comment of this tool out of the program"));
            }),
        ];
    }

    /// <summary>
    /// Puts a tool into the program: as its CUTSIGHT comment, or, for a mill and a wire that are not to be written there, into the settings of the
    /// viewer. The tool table is that of the mill, so a lathe tool always goes into the program.
    /// </summary>
    private void UseTool(ToolDefinition tool, int number)
    {
        ToolPopup.IsOpen = false;
        bool inch = _toolpath.InchUnits;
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
        if (_toolpath.IsTurning || WritesInProgram)
        {
            var text = SettingsComments.For(tool, inch);
            WriteSettings([text], text.Key);
            return;
        }
        _toolTable.Set(tool);
        Reload();
    }

    /// <summary>Runs the current program again, e.g. after a tool changed.</summary>
    private void Reload()
    {
        if (_text is not null)
            Load(_text, _textPath);
    }
}
