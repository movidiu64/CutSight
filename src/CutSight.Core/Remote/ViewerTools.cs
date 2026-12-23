using System.Text.Json;
using ModelContextProtocol.Protocol;

namespace CutSight.Core.Remote;

/// <summary>What an AI program can ask of the viewer. None of the tools changes a program or writes a file.</summary>
public static class ViewerTools
{
    public const string Status = "status", Open = "open_program", Messages = "messages", Lines = "program_lines",
        Operations = "operations", Simulate = "simulate", Show = "show", Screenshot = "screenshot";

    /// <summary>For the AI program: what CutSight is and how the tools go together.</summary>
    public const string Instructions =
        "CutSight simulates G-code for 3-axis mills and wire EDM machines. The tools use the CutSight window that is open on this computer, "
        + "which the person sees change. Lines of a program are counted from 1, lengths are millimetres. "
        + "Usual order: open_program (or status for the one already open), messages, operations, simulate to a line, screenshot. "
        + "The simulation does not know everything of the machine: a program without messages is not proven to be safe.";

    public static IReadOnlyList<Tool> All { get; } =
    [
        Create(Status, "State of CutSight", readOnly: true,
            "The program that is open, how it was read (control, units, sizes, time), how many messages it has, the stock, and where the simulation is.", """
            {"type":"object","properties":{},"additionalProperties":false}
            """),
        Create(Open, "Open a program", readOnly: false,
            "Opens an NC program from this computer and waits until it is read and its stock is cut. Starts CutSight when it is not open. Returns the same as status.", """
            {"type":"object","properties":{"path":{"type":"string","description":"Full path with the drive, e.g. C:\\NC\\O1001.nc"}},"required":["path"],"additionalProperties":false}
            """),
        Create(Messages, "Messages about the program", readOnly: true,
            "Errors, warnings, assumptions and codes not simulated, each with its line.", """
            {"type":"object","properties":{"least":{"type":"string","enum":["info","warning","error"],"description":"The least serious ones to return; info (all) when left out"},"skip":{"type":"integer","minimum":0,"description":"How many to pass over; 200 are returned at a time"}},"additionalProperties":false}
            """),
        Create(Lines, "Lines of the program", readOnly: true,
            "The text of the program as CutSight has it, also with edits in Notepad++ that are not saved yet. At most 500 lines at a time.", """
            {"type":"object","properties":{"first":{"type":"integer","minimum":1},"last":{"type":"integer","minimum":1}},"required":["first","last"],"additionalProperties":false}
            """),
        Create(Operations, "Operations", readOnly: true,
            "The operations of the program, one for each tool change (for wire: each offset): tool, lines, time and cut length.", """
            {"type":"object","properties":{},"additionalProperties":false}
            """),
        Create(Simulate, "Move the simulation", readOnly: false,
            "Puts the tool at a place of the program, with the stock cut up to there, and returns the state of the machine at that point. Give one of the three.", """
            {"type":"object","properties":{"line":{"type":"integer","minimum":1,"description":"To the end of the first moves of this line"},"seconds":{"type":"number","minimum":0,"description":"To this machining time from the start"},"to":{"type":"string","enum":["start","end","next","previous","off"],"description":"next and previous go by one move; off leaves the simulation and shows the finished part"}},"additionalProperties":false}
            """),
        Create(Show, "Turn the view", readOnly: false,
            "Changes how the part is looked at. What is left out stays as it is.", """
            {"type":"object","properties":{"view":{"type":"string","enum":["iso","top","bottom","front","back","left","right"],"description":"Also brings the whole part into view"},"turn":{"type":"number","description":"Direction to look from, around Z, in degrees: -90 is the front, 0 the right"},"tilt":{"type":"number","minimum":-90,"maximum":90,"description":"Height to look from, in degrees: 0 is level, 90 from above"},"zoom":{"type":"number","exclusiveMinimum":0,"description":"2 makes everything twice as large, about the middle of the view"},"stock":{"type":"boolean","description":"Show the stock, or only the path"}},"additionalProperties":false}
            """),
        Create(Screenshot, "Picture of CutSight", readOnly: true,
            "A picture of the CutSight window as it is now, with its panels, or of the 3D view alone. Nothing else of the screen is in it.", """
            {"type":"object","properties":{"what":{"type":"string","enum":["window","view"],"description":"window when left out"}},"additionalProperties":false}
            """),
    ];

    private static Tool Create(string name, string title, bool readOnly, string description, string schema)
    {
        using var json = JsonDocument.Parse(schema);
        return new Tool
        {
            Name = name,
            Title = title,
            Description = description,
            InputSchema = json.RootElement.Clone(),
            Annotations = new ToolAnnotations { Title = title, ReadOnlyHint = readOnly, DestructiveHint = false, OpenWorldHint = false },
        };
    }
}
