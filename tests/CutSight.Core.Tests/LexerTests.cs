using CutSight.Core.GCode;

namespace CutSight.Core.Tests;

public class LexerTests
{
    private static (Block Block, List<Diagnostic> Diagnostics) Lex(string text)
    {
        var diagnostics = new List<Diagnostic>();
        return (Lexer.Lex(text, 7, diagnostics), diagnostics);
    }

    [Fact]
    public void Reads_words_without_spaces_and_with_comments()
    {
        var (block, diagnostics) = Lex("N10 G01X-1.5Y.5 Z+2. (FINISH) ; tail");

        Assert.Empty(diagnostics);
        Assert.Equal(7, block.Line);
        Assert.Equal(new[] { 'N', 'G', 'X', 'Y', 'Z' }, block.Words.Select(w => w.Letter));
        Assert.Equal(new[] { 10, 1, -1.5, 0.5, 2.0 }, block.Words.Select(w => w.Value));
        Assert.Equal(new[] { false, false, true, true, true }, block.Words.Select(w => w.HasDecimalPoint));
        Assert.Equal("FINISH tail", block.Comment);
    }

    [Fact]
    public void Lowercase_letters_and_spaces_after_the_letter_are_accepted()
    {
        var (block, diagnostics) = Lex("g1 x 10 y-2");

        Assert.Empty(diagnostics);
        Assert.Equal(new[] { 'G', 'X', 'Y' }, block.Words.Select(w => w.Letter));
        Assert.Equal(new double[] { 1, 10, -2 }, block.Words.Select(w => w.Value));
    }

    [Fact]
    public void Decimal_g_codes_keep_their_fraction()
    {
        var (block, _) = Lex("G90.1 G54.1 P2");
        Assert.Equal(90.1, block.Words[0].Value, 9);
        Assert.Equal(54.1, block.Words[1].Value, 9);
    }

    [Fact]
    public void Percent_line_is_a_program_delimiter()
    {
        var (block, _) = Lex("%");
        Assert.True(block.IsProgramDelimiter);
        Assert.Empty(block.Words);
    }

    [Fact]
    public void Block_delete_is_recorded()
    {
        var (block, _) = Lex("/G1 X5");
        Assert.True(block.BlockDelete);
        Assert.Equal(2, block.Words.Count);
    }

    [Fact]
    public void Macro_value_becomes_an_expression_word()
    {
        var (block, diagnostics) = Lex("G1 X#100 Y-[#1+2] F100");
        Assert.False(block.Unsupported);
        Assert.Empty(diagnostics);
        Assert.Equal(4, block.Words.Count);
        Assert.IsType<VariableExpr>(block.Words[1].Expression);
        Assert.IsType<UnaryExpr>(block.Words[2].Expression);
    }

    [Theory]
    [InlineData("#1 = 5", typeof(AssignStatement))]
    [InlineData("N20 #[#1+100]=#2*SIN[30]", typeof(AssignStatement))]
    [InlineData("IF [#1 GT 10] GOTO 99", typeof(IfGotoStatement))]
    [InlineData("IF[#1EQ#0]THEN#2=1", typeof(IfThenStatement))]
    [InlineData("GOTO10", typeof(GotoStatement))]
    [InlineData("WHILE [#5 LE #6] DO1", typeof(WhileStatement))]
    [InlineData("END1 (loop)", typeof(EndStatement))]
    public void Macro_statements(string text, Type kind)
    {
        var (block, diagnostics) = Lex(text);
        Assert.Empty(diagnostics);
        Assert.IsType(kind, block.Statement);
    }

    [Fact]
    public void Broken_macro_is_an_error_and_not_run()
    {
        var (block, diagnostics) = Lex("#1 = [2 + ");
        Assert.True(block.Unsupported);
        Assert.Single(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Letter_without_value_is_an_error()
    {
        var (block, diagnostics) = Lex("G1 X Y5");
        Assert.Single(diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("X"));
        Assert.Equal(new[] { 'G', 'Y' }, block.Words.Select(w => w.Letter));
    }

    [Fact]
    public void Unclosed_comment_is_a_warning()
    {
        var (block, diagnostics) = Lex("G0 X1 (OPEN");
        Assert.Equal("OPEN", block.Comment);
        Assert.Single(diagnostics, d => d.Severity == DiagnosticSeverity.Warning);
    }
}
