using CutSight.Core.Toolpaths;

namespace CutSight.Core.GCode;

/// <summary>The controls a program can be read for, by the id used in the viewer's settings and in a CUTSIGHT CONTROL comment.</summary>
public static class ControlCatalog
{
    public const string Auto = "auto";

    /// <summary>Id → (dialect, machine) of each control.</summary>
    public static IReadOnlyDictionary<string, (Dialect Dialect, MachineKind Machine)> All { get; } = new Dictionary<string, (Dialect, MachineKind)>
    {
        [Auto] = (Dialect.Generic, MachineKind.Auto),
        ["fanuc"] = (Dialect.Fanuc, MachineKind.Mill),
        ["fanuc-increments"] = (Dialect.FanucIncrementNumbers, MachineKind.Mill),
        ["haas"] = (Dialect.Haas, MachineKind.Mill),
        ["heidenhain-iso"] = (Dialect.HeidenhainIso, MachineKind.Mill),
        ["philips-432"] = (Dialect.Philips432, MachineKind.Mill),
        ["linuxcnc"] = (Dialect.LinuxCncNgc, MachineKind.Mill),
        ["sodick-wire"] = (Dialect.Generic, MachineKind.WireEdm),
        ["charmilles-wire"] = (Dialect.CharmillesRobofil, MachineKind.WireEdm),
        ["fanuc-wire"] = (Dialect.FanucWireEdm, MachineKind.WireEdm),
        ["fanuc-lathe"] = (Dialect.FanucLathe, MachineKind.Lathe),
        ["haas-lathe"] = (Dialect.HaasLathe, MachineKind.Lathe),
    };

    /// <summary>Shorter names people write for some of them.</summary>
    private static readonly Dictionary<string, string> Aliases = new()
    {
        ["HEIDENHAIN"] = "heidenhain-iso",
        ["PHILIPS"] = "philips-432",
        ["MAHO"] = "philips-432",
        ["SODICK"] = "sodick-wire",
        ["CHARMILLES"] = "charmilles-wire",
        ["ROBOCUT"] = "fanuc-wire",
        ["LATHE"] = "fanuc-lathe",
    };

    /// <summary>The id of a control written by hand ("Fanuc wire", "MAHO", "philips 432"), or null when there is none of that name.</summary>
    public static string? Find(string name)
    {
        static string Plain(string text) => new(text.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
        string plain = Plain(name);
        return Aliases.TryGetValue(plain, out string? id) ? id : All.Keys.FirstOrDefault(k => Plain(k) == plain);
    }
}
