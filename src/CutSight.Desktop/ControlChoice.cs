using CutSight.Core.GCode;
using CutSight.Core.Toolpaths;

namespace CutSight.Desktop;

/// <summary>
/// The control a program is read for: found from the program (Auto), or chosen in the viewer
/// and kept per file.
/// </summary>
internal static class ControlChoice
{
    public const string Auto = ControlCatalog.Auto;
    public const string Wire = "sodick-wire";

    public static bool IsKnown(string? id) => id is not null && ControlCatalog.All.ContainsKey(id);

    public static InterpreterOptions Apply(InterpreterOptions options, string id)
    {
        var (dialect, machine) = ControlCatalog.All.TryGetValue(id, out var choice) ? choice : ControlCatalog.All[Auto];
        return options with { Dialect = dialect, Machine = machine };
    }

    /// <summary>Short name of what a program was read as (shown on the button).</summary>
    public static string ReadAs(Toolpath toolpath)
    {
        var d = toolpath.Dialect;
        if (toolpath.IsWireEdm)
            return d.CharmillesWire ? T("Charmilles wire") : d.FanucWire ? T("Fanuc wire") : T("Sodick wire");
        if (d.Turning) return d.HaasRules == true ? T("Haas lathe") : T("Fanuc lathe");
        if (d.HeidenhainCycles) return "Heidenhain";
        if (d.PhilipsCycles) return "Philips 432";
        if (d.LinuxCnc) return "LinuxCNC";
        if (d.NumbersWithoutPointAreIncrements) return "Fanuc (X1000)";
        return d.HaasRules switch { true => "Haas", false => "Fanuc", _ => "Fanuc / Haas" };
    }

    /// <summary>The key a file's choice is kept under.</summary>
    public static string Key(string path)
    {
        try
        {
            return System.IO.Path.GetFullPath(path).ToUpperInvariant();
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or System.IO.PathTooLongException)
        {
            return path.ToUpperInvariant(); // an unsaved Notepad++ tab ("new 1")
        }
    }
}
