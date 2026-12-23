using System.Text.Json;
using ModelContextProtocol.Protocol;

namespace CutSight.Core.Remote;

/// <summary>What an AI program can ask of the viewer. None of the tools changes a program or writes a file.</summary>
public static class ViewerTools
{
    public const string Status = "status", Open = "open_program", Messages = "messages", Lines = "program_lines",
        Operations = "operations", Simulate = "simulate", Show = "show", Screenshot = "screenshot",
        MeasureProgram = "measure_program", Holes = "holes", MeasureStock = "measure_stock", Compare = "compare",
        SettingsHelp = "settings_help";

    /// <summary>For the AI program: what CutSight is and how the tools go together.</summary>
    public const string Instructions =
        "CutSight simulates G-code for 3-axis mills and wire EDM machines. The tools use the CutSight window that is open on this computer, "
        + "which the person sees change. Lines of a program are counted from 1, lengths are millimetres. "
        + "Usual order: open_program (or status for the one already open), messages, operations, simulate to a line, screenshot. "
        + "For sizes use holes, measure_program and measure_stock, not a picture. "
        + "The person's Notepad++ can hold another text of a program than its file: the tools speak of the one in Notepad++, and status says when the file differs. "
        + "Before you suggest a CUTSIGHT comment (stock, vise, clamp, tool, offset, machine), read settings_help: do not guess its letters. "
        + "The simulation does not know everything of the machine: a program without messages is not proven to be safe.";

    public static IReadOnlyList<Tool> All { get; } =
    [
        Create(Status, "State of CutSight", readOnly: true,
            "The program that is open, where its text is from and whether the file on the disk is the same, how it was read (control, units, sizes, time), how many messages it has, the stock, and where the simulation is.", """
            {"type":"object","properties":{},"additionalProperties":false}
            """),
        Create(Open, "Open a program", readOnly: false,
            "Opens an NC program from this computer and waits until it is read and its stock is cut. When Notepad++ has the file open with another text (not saved, or the file changed since), that text is the one read, and \"file\" says so. Starts CutSight when it is not open. Returns the same as status.", """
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
        Create(SettingsHelp, "Settings in the program", readOnly: true,
            "The comments that tell CutSight what a program does not carry, such as (CUTSIGHT VISE Y Z-12 W150 T40): stock, vise, clamps, tools, work offsets, wire, machine, control. "
            + "Each with its letters, units and an example. Works without an open program.", """
            {"type":"object","properties":{"word":{"type":"string","description":"Only this one: STOCK, VISE, CLAMP, T1, G54, WIRE, GUIDES, RATE, MACHINE or CONTROL; all when left out"}},"additionalProperties":false}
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
            {"type":"object","properties":{"view":{"type":"string","enum":["iso","top","bottom","front","back","left","right"],"description":"Also brings the whole part into view"},"turn":{"type":"number","description":"Direction to look from, around Z, in degrees: -90 is the front, 0 the right"},"tilt":{"type":"number","minimum":-90,"maximum":90,"description":"Height to look from, in degrees: 0 is level, 90 from above"},"zoom":{"type":"number","exclusiveMinimum":0,"description":"2 makes everything twice as large, about the middle of the view"},"stock":{"type":"boolean","description":"Show the stock, or only the path"},"section":{"type":"string","enum":["x","y","z","off"],"description":"Cut the view open across this axis, to look inside; off closes it"},"section_at":{"type":"number","description":"Where the section is on its axis, mm; the middle when left out"},"section_flip":{"type":"boolean","description":"false keeps the side with the smaller coordinates, true the other one; from the front, a section across y is seen with true"},"operation":{"type":"integer","minimum":0,"description":"Show only the path of this operation (its number in the tool operations), 0 for all"}},"additionalProperties":false}
            """),
        Create(Screenshot, "Picture of CutSight", readOnly: true,
            "A picture of the CutSight window as it is now, with its panels, or of the 3D view alone. Nothing else of the screen is in it.", """
            {"type":"object","properties":{"what":{"type":"string","enum":["window","view"],"description":"window when left out"}},"additionalProperties":false}
            """),
        Create(MeasureProgram, "Measure the program", readOnly: true,
            "The lines and arcs that a line of the program describes, as written (before radius compensation): start, end, length, angle, radius, diameter, centre. "
            + "With a second line, the distance or angle between the first elements of the two, seen from above.", """
            {"type":"object","properties":{"line":{"type":"integer","minimum":1},"other_line":{"type":"integer","minimum":1,"description":"Measure from line to this one"}},"required":["line"],"additionalProperties":false}
            """),
        Create(Holes, "Holes of the program", readOnly: true,
            "The places where a tool goes straight down (drilling cycles, plunges), once each: X, Y, the deepest Z, and each tool that goes there with its diameter and depth. A plunge into a pocket is in the list too.", """
            {"type":"object","properties":{"skip":{"type":"integer","minimum":0,"description":"How many to pass over; 200 are returned at a time"}},"additionalProperties":false}
            """),
        Create(MeasureStock, "Measure the stock", readOnly: true,
            "The stock at a point, as it is cut now (the finished part, or up to where the simulation is): the height of the surface, its depth, and the free space "
            + "or material around the point along X and Y; a round hole or boss also with its diameter and centre. Worked out from the tool path, to about 0.005 mm, not from the grid.", """
            {"type":"object","properties":{"x":{"type":"number"},"y":{"type":"number"},"z":{"type":"number","description":"Measure at this height; left out, over the floor (halfway up its walls) and just under the surface"}},"required":["x","y"],"additionalProperties":false}
            """),
        Create(Compare, "Compare the stock", readOnly: false,
            "The stock against a part (STL, in the coordinates of the program) or against the stock that another program leaves: how much is in tolerance, cut too deep "
            + "or left, and the worst places. Seen from above, cell by cell. With another program also what changed for each tool (\"changes\", other -> shown): lowest Z, feeds, speeds, registers, "
            + "distance to the fixture, path. Without a path, against what is being compared in the window.", """
            {"type":"object","properties":{"path":{"type":"string","description":"Full path of an .stl file or of an NC program on this computer"},"tolerance":{"type":"number","minimum":0,"description":"mm; the one in the window when left out"}},"additionalProperties":false}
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
