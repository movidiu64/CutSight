using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Help;
using CutSight.Core.Languages;

namespace CutSight.Core.Tests;

/// <summary>What the editor of programs works with: colours, search, comments, percent of feeds, the list of codes, what puts a line right.</summary>
public class CodeEditorTests
{
    // ------------------------------------------------------------ colours

    // The lines of StylerTests.cpp of the plugin, with its letters for the styles.
    [Theory]
    [InlineData("N10 G00 X10. Y-2.5", "nnn-RRR-xxxx-xxxxx")]
    [InlineData("g01x5f300", "LLLxxffff")]
    [InlineData("G2 X0 Y10 I-10 J0", "AA-xx-xxx-iiii-ii")]
    [InlineData("G3 X1 R-5.", "AA-xx-iiii")]
    [InlineData("G40 G41 D1 G42 G43 H1 G49", "ggg-ggg-TT-ggg-ggg-TT-ggg")]
    [InlineData("G90 G54 G17 G90.1", "ooo-ooo-ooo-ooooo")]
    [InlineData("M3 S8000 M08 T1 M6", "MM-fffff-MMM-TT-MM")]
    [InlineData("G1 X5 (FINISH PASS) Y2", "LL-xx-ccccccccccccc-xx")]
    [InlineData("G0 X1 ; rapid", "RR-xx-ccccccc")]
    [InlineData("(OPEN COMMENT", "ccccccccccccc")]
    [InlineData("%", "p")]
    [InlineData("O1001 (MAIN)", "ppppp-cccccc")]
    [InlineData("11 Q1 = (Q2 + 3)", "---PP-m-mPP----m")]
    [InlineData("QC10 = ( QC1 | QC2 ) ; a", "mm---m-m-mm----mm--m-ccc")]
    [InlineData("/N20 G1 X1", "nnnn-LL-xx")]
    [InlineData("G4 P500", "oo-PPPP")]
    [InlineData("#100=5", "mmmmmm")]
    [InlineData("#1 = #2 * 2 (HALF)", "mmmmmmmmmmm-cccccc")]
    [InlineData("G1 X#100 Y[#1+2]", "LL-xmmmm-xmmmmmm")]
    [InlineData("IF [#1 GT 5] GOTO 10", "mm-mmmmmmmmm-mmmm---")]
    [InlineData("G 1 X 5", "LLL-xxx")]
    [InlineData("U1.5 V-2 A90 C45", "xxxx-xxx-xxx-xxx")]
    [InlineData("G91 G28 Z0 G53 G30", "HHH-HHH-xx-HHH-HHH")]
    [InlineData("M30 M00 M1 M99 M98 M30.1", "EEE-EEE-EE-EEE-MMM-MMMMM")]
    [InlineData("", "")]
    public void Colours_are_those_of_the_plugin(string line, string styles) =>
        Assert.Equal(styles, string.Concat(CodeStyler.Style(line).Select(s => "-cRLAgoMxifTnpPmHE"[(int)s])));

    [Fact]
    public void Tool_changes_and_ends_are_found()
    {
        Assert.All(["N20 T1 M6 (D10)", "m06 t2", "N20 T1 G17 S1000", "5 TOOL CALL 3 Z S2000"], l => Assert.True(CodeStyler.IsToolChange(l), l));
        Assert.All(["(T1 M6)", "M61", "G17 X1", "M6.1", "; T1 M6"], l => Assert.False(CodeStyler.IsToolChange(l), l));
        Assert.True(CodeStyler.IsProgramEnd("N100 M30") && CodeStyler.IsProgramEnd("M02"));
        Assert.False(CodeStyler.IsProgramEnd("M300") || CodeStyler.IsProgramEnd("; M30"));
    }

    [Theory]
    [InlineData("N10 G01 X5", 5, "G1")]
    [InlineData("N10 G01 X5", 7, null)]
    [InlineData("G54.1 P1", 4, "G54.1")]
    [InlineData("(G1) M06", 1, null)]
    [InlineData("(G1) M06", 7, "M6")]
    [InlineData("GOTO 10", 0, null)]
    public void The_code_under_the_mouse(string line, int at, string? code) => Assert.Equal(code, CodeStyler.CodeAt(line, at)?.Code);

    // ------------------------------------------------------------ search

    private static List<string> Find(string text, string what, SearchOptions options) =>
        [.. TextSearch.For(what, options).Search!.All(text).Select(f => text.Substring(f.Start, f.Length))];

    [Fact]
    public void Finds_words_letters_and_expressions()
    {
        const string program = "G1 X10 F100\r\nG10 L2\r\nx1.5 g1\r\n";
        Assert.Equal(["G1", "G1", "g1"], Find(program, "G1", new()));
        Assert.Equal(["G1", "g1"], Find(program, "g1", new(WholeWord: true)));
        Assert.Equal(["G1", "G1"], Find(program, "G1", new(MatchCase: true)));
        Assert.Empty(Find(program, "X1", new(WholeWord: true))); // neither X10 nor X1.5
        Assert.Equal(["X10", "x1.5"], Find(program, @"X[\d.]+", new(Regex: true)));
        Assert.Equal(["F100", "L2", "g1"], Find(program, @"\w+$", new(Regex: true))); // the end of a line with \r\n
        Assert.Equal(["G1 X10 F100", "G10 L2"], Find(program, "^G.*", new(Regex: true)));
        Assert.Equal(["G1 "], Find("G1 X", "G1 ", new(WholeWord: true)));
    }

    [Fact]
    public void An_expression_that_cannot_be_read_is_told()
    {
        var (search, problem) = TextSearch.For("X(", new(Regex: true));
        Assert.Null(search);
        Assert.NotNull(problem);
        Assert.Equal((null, null), TextSearch.For("", new()));
    }

    [Fact]
    public void Replaces_with_what_was_found()
    {
        const string text = "X10 Y20\nX30 Y40";
        string Replace(string what, string with, SearchOptions options, int start = 0, int end = int.MaxValue)
        {
            string result = text;
            foreach (var (place, instead) in TextSearch.For(what, options).Search!.Replacements(text, with, start, end).Reverse())
                result = result[..place.Start] + instead + result[place.End..];
            return result;
        }
        Assert.Equal("Y10 X20\nY30 X40", Replace(@"X(\d+) Y(\d+)", "Y$1 X$2", new(Regex: true)));
        Assert.Equal("Y10 X20\nY30 X40", Replace(@"X(\d+) Y(\d+)", @"Y\1 X\2", new(Regex: true)));
        Assert.Equal("A$1 Y20\nX30 Y40", Replace("X10", "A$1", new())); // no expression: as it is written
        Assert.Equal("X10 Y20\nX5 Y40", Replace(@"X\d+", "X5", new(Regex: true), start: 8));
        Assert.Equal("X5 Y20\nX30 Y40", Replace(@"X\d+", "X5", new(Regex: true), end: 7));
        var search = TextSearch.For("X30", new()).Search!;
        Assert.Equal("Z", search.Replacement(text, new Found(8, 3), "Z"));
        Assert.Null(search.Replacement(text, new Found(0, 3), "Z"));
    }

    // ------------------------------------------------------------ comments

    [Fact]
    public void Lines_go_into_comments_and_come_back()
    {
        string[] lines = ["%", "N10 G1 X5 (SIDE)", "  G0 Z50.", "", "(CUTSIGHT STOCK D60 L40)", "M30"];
        string[] off = LineCommands.ToggleComment(lines, semicolon: false);
        Assert.Equal(["%", "(N10 G1 X5 <SIDE>)", "  (G0 Z50.)", "", "(CUTSIGHT STOCK D60 L40)", "(M30)"], off);
        Assert.Equal(lines, LineCommands.ToggleComment(off, semicolon: false));
        string[] klartext = ["5 L X+10 FMAX", "6 L Y+5 ; SIDE"];
        off = LineCommands.ToggleComment(klartext, semicolon: true);
        Assert.Equal(["; 5 L X+10 FMAX", "; 6 L Y+5 ; SIDE"], off);
        Assert.Equal(klartext, LineCommands.ToggleComment(off, semicolon: true));
    }

    [Fact]
    public void Notes_among_lines_switched_off_stay_notes()
    {
        string[] lines = ["(ROUGHING)", "G1 X5"];
        string[] off = LineCommands.ToggleComment(lines, semicolon: false);
        Assert.Equal(["(ROUGHING)", "(G1 X5)"], off);
        Assert.Equal(lines, LineCommands.ToggleComment(off, semicolon: false));
        Assert.Equal(["ONLY A NOTE"], LineCommands.ToggleComment(["(ONLY A NOTE)"], semicolon: false)); // asked for this very line
        Assert.Equal(["(G1) X5 (END)"], LineCommands.ToggleComment(["(<G1> X5 <END>)"], semicolon: false));
    }

    [Fact]
    public void Case_of_letters()
    {
        Assert.Equal("G1 X5 (SIDE)", LineCommands.Upper("g1 x5 (Side)"));
        Assert.Equal("g1 x5 (Side)", LineCommands.Lower("G1 X5 (Side)"));
    }

    // ------------------------------------------------------------ percent of feeds and speeds

    private const string TwoTools = "G21 G90 G54\r\nT1 M6\r\nS8000 M3\r\nG0 X0 Y0 Z5.\r\nG1 Z-1. F250\r\nX10. F1000.\r\nG4 P1.\r\nG0 Z50.\r\nT2 M6\r\nS500 M3\r\nG0 X5. Y5. Z5.\r\n"
        + "G84 Z-8. R2. F400.\r\nG80\r\nG0 Z50.\r\nM30\r\n";

    [Fact]
    public void Feeds_and_speeds_by_percent_but_not_those_of_a_thread()
    {
        var edit = FeedsByPercent.Run(TwoTools, 80, 110);
        Assert.Null(edit.Refusal);
        string after = edit.Apply();
        Assert.Contains("S8800 M3\r\n", after);
        Assert.Contains("F200\r\n", after);
        Assert.Contains("F800.\r\n", after);
        Assert.Contains("S500 M3\r\n", after);
        Assert.Contains("F400.\r\n", after);
        Assert.Equal(9, Assert.Single(edit.Notes).Line);
        Assert.Empty(FeedsByPercent.Run(TwoTools, 80, 100, tool: 2).Lines);
        Assert.Equal([4, 5], FeedsByPercent.Run(TwoTools, 50, 100, tool: 1).Lines.Keys);
        Assert.NotNull(FeedsByPercent.Run(TwoTools, 0, 100).Refusal);
    }

    [Theory]
    [InlineData("250", 0.8, "200")]
    [InlineData("1000.", 0.75, "750.")]
    [InlineData("0.2", 0.9, "0.18")]
    [InlineData("0.25", 1.1, "0.275")]
    [InlineData("12.50", 2, "25.00")]
    [InlineData("5", 0.9, "4.5")]
    [InlineData("333", 0.5, "167")]
    public void A_feed_is_written_as_it_was(string old, double factor, string now) => Assert.Equal(now, FeedsByPercent.Scaled(old, factor, feed: true));

    [Fact]
    public void Variables_dwells_and_limits_of_the_speed_stay()
    {
        const string lathe = "O1\nG21 G99\nT0101\nG50 S2000\nG96 S200 M3\nG0 X50. Z2.\nG1 Z-20. F0.2\n#1=0.1\nX60. F#1\nG0 X100. Z50.\nT0303\nG97 S600 M3\nG0 X42. Z5.\nG92 X39. Z-20. F1.5\nG0 X100.\nM30\n";
        var edit = FeedsByPercent.Run(lathe, 50, 50);
        Assert.Null(edit.Refusal);
        Assert.Equal(new Dictionary<int, string> { [4] = "G96 S100 M3", [6] = "G1 Z-20. F0.1" }, edit.Lines);
        Assert.Equal([8, 11], edit.Notes.Select(n => n.Line));
        Assert.Empty(FeedsByPercent.Run("G21 G90\nT1 M6\nG65 P9010 F100.\nG0 X1.\nM30\n", 50, 50).Lines);
    }

    // ------------------------------------------------------------ the list while writing

    private static CompletionList? At(string line, bool asked = false, int? caret = null, bool wire = false) =>
        CodeCompletion.At(line, caret ?? line.Length, Dialect.Haas, wire, asked, HelpBook.In(Language.English));

    [Fact]
    public void Codes_come_up_while_one_writes()
    {
        var list = At("N10 G8")!;
        Assert.Equal((4, 2), (list.Start, list.Length));
        Assert.All(list.Items, c => Assert.StartsWith("G8", c.Word));
        Assert.Contains(list.Items, c => c.Word == "G83" && c.Text.Length > 0);
        Assert.Contains(At("g0")!.Items, c => c.Word == "G0");
        Assert.Contains(At("M0")!.Items, c => c.Word == "M0");
        Assert.Contains(At("M03")?.Items ?? [new("M03", "")], c => c.Word == "M03");
        Assert.Null(At("G"));
        Assert.True(At("G", asked: true)!.Items.Count > 50);
        Assert.True(At("X5 ", asked: true)!.Items.Count > 100);
        Assert.Null(At("X5"));
        Assert.Null(At("(G8"));
        Assert.Null(At("GOTO 8"));
        Assert.Null(At("G80", caret: 2)); // in the middle of a number
        Assert.Null(At("G83")); // nothing is left to write
    }

    [Fact]
    public void Each_code_in_the_list_has_its_own_name()
    {
        var mill = CodeReference.Names(Dialect.Haas, wire: false);
        Assert.Equal(("Drilling", "Tapping", "Tool change", "Rapid move"), (mill["G81"].English, mill["G84"].English, mill["M6"].English, mill["G0"].English));
        // On a lathe G90 is a turning cycle, or not there.
        var lathe = CodeReference.Names(Dialect.Fanuc with { Turning = true, HaasRules = false }, wire: false);
        Assert.NotEqual("Absolute positions", lathe["G90"].English);
        Assert.Contains(CodeReference.Names(Dialect.Fanuc with { HaasRules = false }, wire: false), c => c.Key == "G81.1" && c.Value.English.EndsWith("(not simulated)", StringComparison.Ordinal));
        Assert.DoesNotContain(mill, c => c.Value.English.Contains("CutSight:"));
    }

    [Fact]
    public void Settings_come_up_in_a_cutsight_comment()
    {
        var list = At("(CUTSIGHT ST")!;
        Assert.Equal(10, list.Start);
        Assert.True(list.Settings);
        Assert.All(list.Items, c => Assert.StartsWith("STOCK", c.Word));
        Assert.All(list.Items, c => Assert.EndsWith(")", c.Word));
        Assert.All(At("(CUTSIGHT ST)", caret: 12)!.Items, c => Assert.False(c.Word.EndsWith(')')));
        Assert.All(At("; CUTSIGHT ")!.Items, c => Assert.False(c.Word.EndsWith(')')));
        var help = HelpBook.In(Language.English);
        Assert.Contains("STOCK", CodeCompletion.SettingAt("(CUTSIGHT STOCK D60 L40)", 12, help)!.Word);
        Assert.EndsWith("DRILL", CodeCompletion.SettingAt("(CUTSIGHT T12 D8 DRILL)", 12, help)!.Word); // the example most like it
        Assert.Null(CodeCompletion.SettingAt("G1 (CUTSIGHT STOCK D60 L40)", 1, help));
        Assert.Null(CodeCompletion.SettingAt("(STOCK)", 2, help));
    }

    [Theory]
    [InlineData("(c", "CUTSIGHT STOCK X0 Y0 Z-20 X100 Y80 Z0)")] // from the first letter in a comment on
    [InlineData("(CUTS", "CUTSIGHT STOCK X0 Y0 Z-20 X100 Y80 Z0)")]
    [InlineData("; cutsight", "CUTSIGHT STOCK X0 Y0 Z-20 X100 Y80 Z0")]
    [InlineData("cut", "(CUTSIGHT STOCK X0 Y0 Z-20 X100 Y80 Z0)")] // its bracket is written too
    [InlineData("  CUTSIGHT vi", "(CUTSIGHT VISE Y Z-12 W150 T40)")]
    [InlineData("(CUTSIGHT ", "STOCK X0 Y0 Z-20 X100 Y80 Z0)")]
    [InlineData("(CUTSIGHT STOCK X-5 Y", "STOCK X-5 Y0 Z-20 X100 Y80 Z0)")] // the numbers that are there stay
    [InlineData("(CUTSIGHT STOCK D80 ", "STOCK D80 L40)")]
    [InlineData("(CUTSIGHT T7", "T7 D10 R1 FL30 SO45)")]
    [InlineData("(CUTSIGHT T7 D12 FL", "T7 D12 FL22 SO35 HOLDER BT40-ER32-70)")]
    [InlineData("(CUTSIGHT T7 D12 FL9 SO35 HOLDER BT40-E", "T7 D12 FL9 SO35 HOLDER BT40-ER32-70)")]
    [InlineData("(CUTSIGHT G5", "G55 X100 Y0 Z0)")]
    [InlineData("(CUTSIGHT G57 ", "G57 X100 Y0 Z0)")]
    [InlineData("(CUTSIGHT CHU", "CHUCK D160 X-110 L30 J110)")]
    public void A_setting_is_offered_from_its_first_letters_to_its_last_number(string line, string first)
    {
        var list = At(line)!;
        Assert.Equal(first, list.Items[0].Word);
        Assert.Equal(line.Length, list.Start + list.Length);
        Assert.True(list.Settings);
    }

    [Theory]
    [InlineData("(")]
    [InlineData("(CO")] // any other comment
    [InlineData("C")] // an axis
    [InlineData("G1 CU")]
    [InlineData("(CUTSIGHT STOCK D60 L40")] // nothing is left to write
    [InlineData("(CUTSIGHT STOCK Q")]
    [InlineData("(CUTSIGHT CHUCK3")]
    [InlineData("(CUTSIGHT STOCK D60) ")]
    public void No_setting_is_offered_elsewhere(string line) => Assert.Null(At(line));

    [Fact]
    public void Settings_are_those_of_the_kind_of_program()
    {
        var help = HelpBook.In(Language.English);
        Assert.Null(At("(CUTSIGHT STOCK X0 Y0", caret: 17)); // in the middle of a comment
        Assert.Contains(At("(", asked: true)!.Items, c => c.Shown == "STOCK D60 L40");
        Assert.Contains(At("", asked: true)!.Items, c => c.Word == "(CUTSIGHT STOCK D60 L40)");
        var mill = CodeCompletion.Settings(Dialect.Haas, wire: false, help).Select(c => c.Word).ToList();
        var lathe = CodeCompletion.Settings(Dialect.Fanuc with { Turning = true }, wire: false, help).Select(c => c.Word).ToList();
        var wire = CodeCompletion.Settings(Dialect.Fanuc, wire: true, help).Select(c => c.Word).ToList();
        Assert.True(mill.Contains("(CUTSIGHT VISE Y Z-12 W150 T40)") && !mill.Contains("(CUTSIGHT SPINDLE 2)"));
        Assert.True(lathe.Contains("(CUTSIGHT SPINDLE 2)") && !lathe.Contains("(CUTSIGHT VISE Y Z-12 W150 T40)"));
        Assert.True(wire.Exists(c => c.StartsWith("(CUTSIGHT WIRE", StringComparison.Ordinal)) && !mill.Exists(c => c.StartsWith("(CUTSIGHT WIRE", StringComparison.Ordinal)));
        Assert.Equal("; CUTSIGHT STOCK D60 L40", CodeCompletion.Settings(Dialect.Fanuc with { HeidenhainCycles = true }, wire: false, help).Single(c => c.Label == "STOCK D60 L40").Word);
    }

    [Theory]
    [InlineData("(CUTSIGHT STOCK X0 Y-5.5 Z100)", "0 -5.5 100")]
    [InlineData("(CUTSIGHT CHUCK2 D160 Z-25)", "160 -25")]
    [InlineData("(CUTSIGHT T1 D10 FL22 SO35 HOLDER BT40-ER32-70)", "1 10 22 35")]
    [InlineData("; CUTSIGHT T5 FORM D12/16 L2", "5 12 16 2")]
    [InlineData("(CUTSIGHT SPINDLE 2) (X5)", "2")]
    [InlineData("(STOCK X0)", "")]
    public void The_numbers_of_a_setting(string line, string numbers) =>
        Assert.Equal(numbers, string.Join(' ', CodeCompletion.NumbersOf(line).Select(n => line.Substring(n.Start, n.Length))));

    // ------------------------------------------------------------ what puts a line right

    /// <summary>The program with the fix of its first message that has one, done; null when none has.</summary>
    private static string? Fixed(string program, string message, int line)
    {
        var lines = program.Split('\n');
        if (LineFix.For(lines, line, message) is not { } fix)
            return null;
        lines[fix.Line] = fix.Text;
        return string.Join('\n', lines);
    }

    [Theory]
    [InlineData("G1 X5 (SIDE", "G1 X5 (SIDE)")]
    [InlineData("G1 XO.5 (TO O)", "G1 X0.5 (TO O)")]
    [InlineData("G1 X10,5", "G1 X10.5")]
    public void Slips_of_the_keyboard_are_put_right(string line, string right)
    {
        string program = $"G21 G90 F100\n{line}\nM30";
        var messages = Interpreter.Run(program).Diagnostics.Where(d => d.Line == 1).ToList();
        Assert.NotEmpty(messages);
        var repaired = messages.Select(m => Fixed(program, m.Message, 1)).FirstOrDefault(f => f is not null);
        Assert.Equal($"G21 G90 F100\n{right}\nM30", repaired);
        Assert.DoesNotContain(Interpreter.Run(repaired!).Diagnostics, d => d.Line == 1);
    }

    [Fact]
    public void Spindle_length_and_rapid_are_put_right_where_it_is_clear_how()
    {
        const string stopped = "T1 cuts with the spindle stopped: there is no M03 / M04 after the tool change, the start of the program or M05.";
        Assert.Equal("T1 M6\nS8000 M3\nG1 X5 F100", Fixed("T1 M6\nS8000\nG1 X5 F100", stopped, 2));
        Assert.Null(Fixed("T1 M6\nG1 X5 F100", stopped, 1));
        Assert.Null(Fixed("T1 M6\nS8000 M3\nM5\nG1 X5 F100", stopped, 3));
        const string length = "T2 works with H1, the length of T1: there is no G43 H2 after the tool change, or its H is wrong.";
        Assert.Equal("T2 M6\nG43 H02 Z5\nG1 Z-1", Fixed("T2 M6\nG43 H01 Z5\nG1 Z-1", length, 2));
        Assert.Null(Fixed("G43 H1 Z5\nT2 M6\nG1 Z-1", length, 2));
        const string rapid = "Rapid move cuts 2 mm into the stock.";
        Assert.Equal("G1 F100\nN5 G01 X5", Fixed("G1 F100\nN5 G00 X5", rapid, 1));
        Assert.Null(Fixed("N5 G00 X5", rapid, 0)); // no feed yet
        Assert.Null(Fixed("G1 F100\nX5", rapid, 1)); // the G0 is in another line
        Assert.Null(Fixed("G1 F100\nG53 G0 Z0", rapid, 1));
    }

    [Theory]
    [InlineData(false, "G1 X5.", "N10 #101=5.", "G0 Z5.")]
    [InlineData(false, "N10 #101=5. (DEPTH)")]
    [InlineData(false, "WHILE [#1 LT 5] DO1", "#1=#1+1", "/END1", "N20 END 2", "IF [#1 EQ 2] GOTO 5", "N5 GOTO 10")]
    [InlineData(false, "POPEN", "DPRNT[X#101[42]]", "N5 PCLOS", "M98 <SIDE> (BOTH)", "#<depth> = 5", "o<pocket> call [1]", "N10 G1 X5. /Y3.")]
    [InlineData(true, "5 L X+10 FMAX", "6 Q5 = Q1 + 2", "7 STOP", "8 STOP M6", "9 CP IPA+90", "10 END PGM A MM")]
    public void Every_line_comes_back_from_its_comment(bool semicolon, params string[] lines)
    {
        string[] off = LineCommands.ToggleComment(lines, semicolon);
        Assert.All(off, l => Assert.True(LineCommands.IsWholeComment(l)));
        Assert.Equal(lines, LineCommands.ToggleComment(off, semicolon));
        foreach (string line in lines)
            Assert.Equal(["G1 X1", line], LineCommands.ToggleComment(LineCommands.ToggleComment(["G1 X1", line], semicolon), semicolon));
    }

    [Theory]
    [InlineData("(END OF THE ROUGHING)")]
    [InlineData("(STOP HERE)")]
    [InlineData("(C AXIS IS LOCKED)")]
    public void A_note_that_begins_like_a_code_stays_a_note(string note) =>
        Assert.Equal([note, "G1 X5"], LineCommands.ToggleComment([note, "(G1 X5)"], semicolon: false));
}
