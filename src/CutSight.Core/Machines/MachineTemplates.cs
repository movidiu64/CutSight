using CutSight.Core.Toolpaths;
using CutSight.Core.Wire;

namespace CutSight.Core.Machines;

/// <summary>
/// Machines to start from. Every value is one that the maker publishes for the model; what is not there, or depends on an
/// option, is left empty. The list with its sources is in docs/machines.md.
/// </summary>
public static class MachineTemplates
{
    private const string Haas = "https://haas.co.uk/wp-content/uploads/2025/01/Haas-CNC-Guide-Issue-16-1.pdf";
    private const string Dnm = "https://images.machineryhouse.com.au/products/M8415/PDF/DNM Series _4th Gen._ _7__1731027798.pdf";
    private const string Cmx = "https://be.dmgmori.com/products/machines/milling/vertical-milling/cmx-v/";
    private const string Robodrill = "https://www.fanuc.eu/eu-en/product/robodrill/";
    private const string Robocut = "https://www.fanuc.eu/eu-en/product/robocut/";
    private const string CutE = "https://www.agiecharmilles.com/wire-cutting-edm/cut-e-350-600-800";
    private const string Mv = "https://sg.mitsubishielectric.com/fa/en/download_files/mecha/edm/MV-Series.pdf";
    private const string Aq = "Sodick AQ327L / AQ537L brochure, 2008";

    public static IReadOnlyList<MachineProfile> All { get; } =
    [
        Mill("Haas VF-1", 508, 406, 508, Haas, "haas", 8100),
        Mill("Haas VF-2", 762, 406, 508, Haas, "haas", 8100),
        Mill("Haas VF-3", 1016, 508, 635, Haas, "haas", 8100),
        Mill("Haas VF-4", 1270, 508, 635, Haas, "haas", 8100),
        Mill("Haas VF-5/40", 1270, 660, 635, Haas, "haas", 8100),
        Mill("Haas Mini Mill", 406, 356, 381, Haas, "haas", 8000),
        Mill("Haas TM-1", 762, 406, 406, Haas, "haas", 4000),
        Mill("Haas TM-2", 1016, 406, 406, Haas, "haas", 4000),
        Mill("Haas DM-1", 508, 406, 394, Haas, "haas", 10_000, rapid: 61_000),
        Mill("Haas DM-2", 711, 406, 394, Haas, "haas", 10_000, rapid: 61_000),
        Mill("DN Solutions DNM 4500", 800, 450, 510, Dnm, spindle: 8000),
        Mill("DN Solutions DNM 5700", 1050, 570, 510, Dnm, spindle: 8000),
        Mill("DN Solutions DNM 6700", 1300, 670, 625, Dnm, spindle: 8000),
        Mill("DMG MORI CMX 600 V", 600, 560, 510, Cmx + "cmx-600-v"),
        Mill("DMG MORI CMX 800 V", 800, 560, 510, Cmx + "cmx-800-v"),
        Mill("DMG MORI CMX 1100 V", 1100, 560, 510, Cmx + "cmx-1100-v"),
        Mill("Fanuc Robodrill α-D21MiB5 Plus", 500, 400, 330, Robodrill + "robodrill-a-d21mib5-plus", "fanuc", feed: 30_000, rapid: 54_000),
        Mill("Fanuc Robodrill α-D21LiB5 Plus", 700, 400, 330, Robodrill + "robodrill-a-d21lib5-plus", "fanuc", feed: 30_000, rapid: 54_000),

        Edm("Sodick AQ327L", 370, 270, 250, 60, 25, Aq, "sodick-wire"),
        Edm("Sodick AQ537L", 570, 370, 350, 60, 25, Aq, "sodick-wire"),
        Edm("Sodick VN400Q", 400, 300, 230, 45, 15, "https://www.sodick.co.jp/en/product/tool/wedm/item.php?id=vn400q", "sodick-wire"),
        Edm("Sodick VN600Q", 600, 400, 310, 45, 15, "https://www.sodick.co.jp/en/product/tool/wedm/item.php?id=vn600q", "sodick-wire"),
        Edm("Sodick VL400Q", 400, 300, 220, 40, null, "https://sales.sodick.com/products/wire-edm/vl400q", "sodick-wire"),
        Edm("Sodick ALC400G iGE+", 400, 300, 250, 75, null, "https://sodick.com/product/alc400g-ige/", "sodick-wire"),
        Edm("Sodick ALN400G iGE+", 400, 300, 250, 75, null, "https://sodick.com/?p=575", "sodick-wire"),
        Edm("Sodick ALN600G iGE+", 600, 400, 350, 75, null, "https://sodick.com/?p=576", "sodick-wire"),
        Edm("Fanuc Robocut α-C400iC", 400, 300, 255, 60, 30, Robocut + "robocut-a-c400ic", "fanuc-wire"),
        Edm("Fanuc Robocut α-C600iC", 600, 400, 310, 100, 30, Robocut + "robocut-a-c600ic", "fanuc-wire"),
        Edm("AgieCharmilles CUT E 350", 350, 250, 250, 45, 30, CutE),
        Edm("AgieCharmilles CUT E 600", 600, 400, 350, 50, 30, CutE),
        Edm("Mitsubishi MV1200R", 400, 300, 220, 60, 15, Mv),
        Edm("Mitsubishi MV2400R", 600, 400, 310, 75, 15, Mv),
    ];

    private static MachineProfile Mill(string name, double x, double y, double z, string source, string? control = null,
        double? spindle = null, double? feed = null, double? rapid = null) => new()
    {
        Name = name, X = new(x), Y = new(y), Z = new(z), Spindle = spindle, Feed = feed, Rapid = rapid, Control = control, Source = source,
        // Mill operator's manual, G00 (p. 322) and Setting 335 (p. 517): each axis by itself unless the setting says otherwise.
        Rapids = control == "haas" ? RapidShape.EachAxis : null,
    };

    /// <param name="uv">Travel of U and V to each side.</param>
    private static MachineProfile Edm(string name, double x, double y, double z, double uv, double? angle, string source, string? control = null) => new()
    {
        Name = name, Wire = true, X = new(x), Y = new(y), Z = new(z), Guides = new WireMachine(Travel: uv, MaxAngle: angle), Control = control, Source = source,
    };
}
