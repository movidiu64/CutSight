using CutSight.Core.Bridge;
using CutSight.Core.GCode;

namespace CutSight.Core.Tests;

public class CodeReferenceTests
{
    [Fact]
    public void Heidenhain_codes_come_from_its_table()
    {
        var table = CodeReference.For(Dialect.HeidenhainIso, wire: false);
        Assert.Contains("Label", table["G98"].English);
        Assert.Contains("Mirror", table["G28"].English);
        Assert.StartsWith("Multipass", table["G231"].English); // from the range G230–G233
        Assert.StartsWith("Rectangular / circular stud", table["G256"].English);
        Assert.Contains("Dwell", table["G4"].English);      // not "touch probe" from the G4xx row
        Assert.DoesNotContain("(p.", table["G2"].English);
    }

    [Fact]
    public void Fanuc_and_haas_programs_get_the_haas_table_and_the_common_codes()
    {
        var table = CodeReference.For(Dialect.Generic, wire: false);
        Assert.Contains("Cycle return level", table["G98"].English);
        Assert.Contains("tool change", table["M6"].English);
        Assert.Contains("Work offsets", table["G154"].English);
    }

    [Fact]
    public void Wire_programs_get_the_sodick_table()
    {
        var table = CodeReference.For(Dialect.Generic, wire: true);
        Assert.Contains("Taper", table["G51"].English);
        Assert.DoesNotContain("not yet checked", table["G51"].English); // confirmed by the training manual
        Assert.DoesNotContain("not yet checked", table["G5"].English); // mirror: confirmed by the Mark 25 manual
        Assert.Contains("not yet checked against the manual", table["G148"].English);
    }

    [Fact]
    public void Codes_only_a_post_confirms_say_so()
    {
        var table = CodeReference.For(Dialect.HeidenhainIso, wire: false);
        Assert.Contains("pecking", table["G83"].English);
        Assert.Contains("as programs have it", table["G83"].English);
    }

    [Fact]
    public void Only_the_codes_of_the_program_are_sent()
    {
        var used = CodeReference.UsedIn(["%P G71 *", "N10 G98 L1 (G28 in a comment)", "N20 G01 X+10 ; M30"],
            Dialect.HeidenhainIso, wire: false);
        Assert.Equal(["G1", "G71", "G98"], used.Keys.Order());
    }

    [Fact]
    public void The_codes_go_over_the_bridge()
    {
        var sent = new DiagnosticsMessage("a.i", [], 3, new Dictionary<string, string> { ["G98"] = "Label \"L\" ț" });
        var back = Assert.IsType<DiagnosticsMessage>(BridgeProtocol.Parse(BridgeProtocol.Serialize(sent)));
        Assert.Equal("Label \"L\" ț", back.Codes!["G98"]);
    }

    [Fact]
    public void On_a_lathe_G90_is_a_cycle_and_not_the_kind_of_positions()
    {
        var fanuc = CodeReference.For(Dialect.FanucLathe, wire: false);
        Assert.StartsWith("Turning cycle", fanuc["G90"].English);
        Assert.Contains("System B", fanuc["G91"].English);
        Assert.StartsWith("Roughing along Z", fanuc["G71"].English);
        var haas = CodeReference.For(Dialect.HaasLathe, wire: false);
        Assert.Contains("D depth", haas["G71"].English);
        Assert.StartsWith("Turning cycle", haas["G90"].English);
        Assert.Contains("Skip", haas["G31"].English); // not in its own table
        Assert.False(haas.ContainsKey("G91"));
    }
}
