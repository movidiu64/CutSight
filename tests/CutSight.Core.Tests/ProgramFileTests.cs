using System.Text;
using CutSight.Core.Editing;
using CutSight.Core.GCode;

namespace CutSight.Core.Tests;

/// <summary>A file comes back byte by byte, also when it is not what its mark says; a comment with a number that is too large.</summary>
public class ProgramFileTests
{
    public static TheoryData<byte[]> BrokenFiles => new()
    {
        (byte[])[0xEF, 0xBB, 0xBF, .. "(D"u8, 0xD8, .. "10)\r\nG0 X1\r\n"u8],
        (byte[])[0xFF, 0xFE, 0x47, 0x00, 0x31],
        (byte[])[0xFE, 0xFF, 0xD8, 0x00, 0x00, 0x31],
    };

    [Theory]
    [MemberData(nameof(BrokenFiles))]
    public void A_file_whose_mark_does_not_hold_keeps_its_bytes(byte[] bytes)
    {
        var file = ProgramFile.Read(bytes);
        Assert.Equal(bytes, file.Write(file.Text));
        Assert.DoesNotContain('\uFFFD', file.Text);
    }

    [Fact]
    public void The_text_behind_a_mark_that_does_not_hold_starts_with_the_program()
    {
        Assert.Equal("(D\u00D810)\r\nG0 X1\r\n", ProgramFile.Read([0xEF, 0xBB, 0xBF, .. "(D"u8, 0xD8, .. "10)\r\nG0 X1\r\n"u8]).Text);
        var good = ProgramFile.Read([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("(Ø10)")]);
        Assert.Equal(("(Ø10)", true), (good.Text, good.HasMark));
    }

    [Fact]
    public void A_work_offset_with_an_endless_number_is_no_reason_to_stop()
    {
        const string program = "(CUTSIGHT G54.1 P99999999999 X1)\n(CUTSIGHT G54.1 P2 X1)\nG21 G90\nG0 X0\nM30\n";
        Assert.NotNull(SettingsComments.Template(program, inch: false));
        Assert.Contains("(CUTSIGHT T1 D10)", SettingsComments.Set(program, Dialect.Generic, [new SettingText("T1", "T1 D10"), new SettingText("G54.1 P99999999999", "G54.1 P99999999999 X2")]).Apply());
    }
}
