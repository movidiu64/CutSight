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
    private const string HaasSt20 = "https://www.haas.co.uk/lathes/st-20/";
    private const string HaasSt25 = "https://www.haascnc.com/content/dam/haascnc/assets/seriesflyers/20.12_st2025-4_pager_39-20021b.pdf";
    private const string Dnt = "https://images.machineryhouse.com.au/products/L7102/PDF/PUMA DNT2100_2600_1692329547.pdf";
    private const string Clx = "https://be.dmgmori.com/products/machines/turning/universal-turning/clx/";
    private const string Mazak = "https://www.mazak.com/uk-en/detail/";
    private const string Aq = "Sodick AQ327L / AQ537L brochure, 2008";

    /// <summary>The maker in the name of a template, to list the templates by maker: the first word, or two for the names of two words.</summary>
    public static string MakerOf(string name)
    {
        foreach (string two in new[] { "DN Solutions", "DMG MORI" })
        {
            if (name.StartsWith(two, StringComparison.Ordinal))
                return two;
        }
        int space = name.IndexOf(' ', StringComparison.Ordinal);
        return space < 0 ? name : name[..space];
    }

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

        Turn("Haas ST-10", null, null, 305, 6000, Haas, "haas-lathe"),
        Turn("Haas ST-15", null, null, 305, 4000, Haas, "haas-lathe"),
        Turn("Haas ST-20", 213, 572, 330, 4000, HaasSt20, "haas-lathe", 24_000, 24_000),
        Turn("Haas ST-25", 213, 572, 330, 3400, HaasSt25, "haas-lathe"),
        Turn("Haas ST-30", null, null, 381, 3400, Haas, "haas-lathe"),
        Turn("Haas ST-35", null, null, 381, 3200, Haas, "haas-lathe"),
        Turn("Haas TL-1", null, null, 406, 1800, Haas, "haas-lathe", 11_400, 11_400),
        Turn("Haas TL-2", null, null, 406, 1800, Haas, "haas-lathe", 11_400, 11_400),
        Turn("DN Solutions PUMA DNT 2100", 230, 580, 400, 4500, Dnt, rapid: 24_000, rapidZ: 30_000),
        Turn("DN Solutions PUMA DNT 2600", 260, 680, 460, 3500, Dnt, rapid: 24_000, rapidZ: 30_000),
        Turn("DN Solutions PUMA DNT 2600L", 260, 1100, 460, 3500, Dnt, rapid: 24_000, rapidZ: 30_000),
        Turn("DMG MORI CLX 350", 242, 540, 320, 5000, Clx + "clx-350"),
        Turn("DMG MORI CLX 450", 276, 830, 400, 4000, Clx + "clx-450"),
        Turn("Mazak QUICK TURN 200 L 500U", 195, 560, 350, 5000, Mazak + "china/turning/cl-qt200el-all0/", rapid: 30_000, rapidZ: 33_000),
        Turn("Mazak QUICK TURN 200 L 1000U", 195, 1105, 350, 5000, Mazak + "china/turning/cl-qt200el-all0/", rapid: 30_000, rapidZ: 33_000),
        Turn("Mazak QUICK TURN 250 L 500U", 210, 560, 380, 4000, Mazak + "china/turning/cl-qt250el-all0/", rapid: 30_000, rapidZ: 33_000),
        Turn("Mazak QUICK TURN 250 L 1000U", 210, 1105, 380, 4000, Mazak + "china/turning/cl-qt250el-all0/", rapid: 30_000, rapidZ: 33_000),
        Turn("Mazak QUICK TURN 300 650U", 240, 710, 420, 4000, Mazak + "japan/turning/qt30em-all0/", rapid: 30_000, rapidZ: 33_000),
        Turn("Mazak QUICK TURN 300 1250U", 240, 1314, 420, 4000, Mazak + "japan/turning/qt30em-all0/", rapid: 30_000, rapidZ: 33_000),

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

    private static MachineProfile Turn(string name, double? x, double? z, double diameter, double spindle, string source, string? control = null,
        double? rapid = null, double? rapidZ = null) => new()
    {
        Name = name, Lathe = true, X = x is double wayX ? new(wayX) : null, Z = z is double wayZ ? new(wayZ) : null, MaxDiameter = diameter, Spindle = spindle,
        Rapid = rapid, RapidZ = rapidZ, Control = control, Source = source,
        // Lathe operator's manual, G00 (p. 321) and Setting 335 (p. 504): the same as on their mills.
        Rapids = control == "haas-lathe" ? RapidShape.EachAxis : null,
    };

    /// <param name="uv">Travel of U and V to each side.</param>
    private static MachineProfile Edm(string name, double x, double y, double z, double uv, double? angle, string source, string? control = null) => new()
    {
        Name = name, Wire = true, X = new(x), Y = new(y), Z = new(z), Guides = new WireMachine(Travel: uv, MaxAngle: angle), Control = control, Source = source,
    };
}
