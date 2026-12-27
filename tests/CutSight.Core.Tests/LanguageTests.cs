using CutSight.Core.GCode;
using CutSight.Core.Languages;

namespace CutSight.Core.Tests;

/// <summary>Texts keep their English pattern and values apart, so that they can be shown in another language.</summary>
public class LanguageTests
{
    private static LocalText Same(LocalText text) => text;

    [Theory]
    [InlineData("ro", null, null, "ro_RO.UTF-8", null)]
    [InlineData("ro", null, "ro_RO", "en_US.UTF-8", null)] // the messages in another language than the rest
    [InlineData("en", "en_GB.UTF-8", "ro_RO", "ro_RO.UTF-8", null)]
    [InlineData("ro", null, null, "de_DE.UTF-8", "de:ro:en")] // the first of the list that CutSight has
    [InlineData("c", null, null, "C.UTF-8", "ro")]
    [InlineData("", "", null, null, null)]
    public void The_language_of_Linux_is_that_of_its_messages(string expected, string? all, string? messages, string? lang, string? list) =>
        Assert.Equal(expected, Language.OfLinux(name => name switch { "LC_ALL" => all, "LC_MESSAGES" => messages, "LANG" => lang, "LANGUAGE" => list, _ => null }));

    [Fact]
    public void An_interpolated_string_keeps_its_pattern_and_values()
    {
        int tool = 3;
        double depth = 1.25;
        var text = Same($"T{tool}: {depth:0.##} mm " + $"deep {{here}}");
        Assert.Equal("T{0}: {1:0.##} mm deep {{here}}", text.Pattern);
        Assert.Equal("T3: 1.25 mm deep {here}", text.English);
        Assert.Equal("T3: 1.25 mm deep {here}", $"{text}");
    }

    [Fact]
    public void A_choice_between_two_patterns_keeps_the_one_taken()
    {
        int n = 7;
        Assert.Equal("N{0} yes", Same(n > 5 ? (LocalText)$"N{n} yes" : $"N{n} no").Pattern);
        Assert.Equal("N{0} no", Same(n < 5 ? (LocalText)$"N{n} yes" : $"N{n} no").Pattern);
    }

    [Theory]
    [InlineData(1, "1 linie")]
    [InlineData(2, "2 linii")]
    [InlineData(0, "0 linii")]
    [InlineData(19, "19 linii")]
    [InlineData(20, "20 de linii")]
    [InlineData(101, "101 linii")]
    [InlineData(120, "120 de linii")]
    public void Romanian_has_three_forms_after_a_number(int n, string expected)
    {
        var text = LocalText.Format("{0} {0:linie|linii|de linii}", n);
        Assert.Equal(expected, text.In(Language.Romanian));
    }

    [Fact]
    public void A_text_inside_a_text_is_translated_too()
    {
        LocalText inner = "Wire", outer = $"{inner}: {2:line|lines}";
        Assert.Equal("Fir: lines", outer.In(Language.Romanian));
        Assert.Equal("Wire: lines", outer.English);
    }

    [Fact]
    public void Every_translation_can_be_filled_in()
    {
        object[] values = [.. Enumerable.Repeat<object>(2, 20)];
        foreach (var language in Language.All)
        {
            foreach (var (english, _) in language.Texts)
                Assert.NotEqual("", LocalText.Format(english, values).In(language));
        }
    }

    [Fact]
    public void Language_files_keep_quotes_line_ends_and_comments()
    {
        var entries = PoFile.Read("# comment\nmsgid \"\"\nmsgstr \"\"\n\"Language: ro\\n\"\n\nmsgid \"a \\\"b\\\"\\n\"\n\"c\"\nmsgstr \"d\\\\e\"\n");
        Assert.Contains(entries, e => e.Id == "a \"b\"\nc" && e.Text == "d\\e");
        Assert.Equal("\"a \\\"b\\\"\\n\"", PoFile.Quote("a \"b\"\n"));
    }

    [Fact]
    public void Exceptions_say_their_reason_as_a_text()
    {
        Assert.Equal("Division by zero.", new CutSight.Core.GCode.MacroException("Division by zero.").Reason().Pattern);
        Assert.Equal("from {.NET}", new InvalidOperationException("from {.NET}").Reason().English);
    }

    [Fact]
    public void The_tips_of_the_codes_are_translated_with_their_parts()
    {
        var peck = CodeReference.For(Dialect.Haas, wire: false)["G73"];
        Assert.Contains("Setarea 22", peck.In(Language.Romanian));
        Assert.DoesNotContain("simulated", peck.In(Language.Romanian));
        Assert.Contains("CutSight: ", peck.In(Language.Romanian));
    }
}
