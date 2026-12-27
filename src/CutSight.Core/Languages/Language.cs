using System.Collections.Frozen;
using System.Globalization;
using System.Reflection;

namespace CutSight.Core.Languages;

/// <summary>
/// A language of the texts CutSight shows. English is in the code; every other language is a gettext file, *.po, in this
/// folder: the English pattern and its translation. What a file does not have is shown in English.
/// </summary>
public sealed class Language
{
    private readonly FrozenDictionary<string, string> _texts;
    private readonly Func<double, int> _form;

    private Language(string code, string name, IReadOnlyDictionary<string, string> texts, Func<double, int> form) =>
        (Code, Name, _texts, _form) = (code, name, texts.ToFrozenDictionary(StringComparer.Ordinal), form);

    public static Language English { get; } = new("en", "English", new Dictionary<string, string>(), n => n == 1 ? 0 : 1);

    /// <summary>1 linie, 2 linii, 20 de linii.</summary>
    public static Language Romanian { get; } = new("ro", "Română", Read("ro"),
        n => n == 1 ? 0 : n == 0 || (n % 100 is > 0 and < 20) || n != Math.Floor(n) ? 1 : 2);

    public static IReadOnlyList<Language> All { get; } = [English, Romanian];

    /// <summary>The one texts are shown in.</summary>
    public static Language Current { get; private set; } = English;

    /// <summary>After <see cref="Current"/> changed.</summary>
    public static event Action? Changed;

    /// <summary>Two letters, e.g. ro.</summary>
    public string Code { get; }

    /// <summary>What the language calls itself.</summary>
    public string Name { get; }

    public IReadOnlyDictionary<string, string> Texts => _texts;

    /// <summary>Chooses a language by its code; without one, or with one there is no file for, that of the system or else English.</summary>
    public static void Use(string? code)
    {
        var chosen = Known(code) ?? Known(OfSystem()) ?? English;
        if (chosen == Current)
            return;
        Current = chosen;
        Changed?.Invoke();

        static string OfSystem() => OperatingSystem.IsLinux()
            ? OfLinux(Environment.GetEnvironmentVariable)
            : CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;

        static Language? Known(string? code) => All.FirstOrDefault(l => l.Code == code);
    }

    /// <summary>The language of the messages on Linux, "ro" for ro_RO.UTF-8. The package for it is without ICU, and .NET then does not read it.</summary>
    internal static string OfLinux(Func<string, string?> variable)
    {
        string locale = new[] { "LC_ALL", "LC_MESSAGES", "LANG" }.Select(variable).FirstOrDefault(v => !string.IsNullOrEmpty(v)) ?? "";
        // LANGUAGE is a list of choices, and is not looked at where the locale is C.
        if (locale is not ("" or "C" or "POSIX") && !locale.StartsWith("C.", StringComparison.Ordinal) && variable("LANGUAGE") is { Length: > 0 } wished)
            locale = wished.Split(':').FirstOrDefault(w => All.Any(l => l.Code == Code(w))) ?? locale;
        return Code(locale);

        static string Code(string locale) => locale.Split('_', '.', '@', '-')[0].ToLowerInvariant();
    }

    /// <summary>A text in the language chosen.</summary>
    public static string T(LocalText text) => text.Local;

    internal string? Find(string pattern) => _texts.GetValueOrDefault(pattern);

    /// <summary>The form of a word for a number; the last one when a text has fewer forms than the language.</summary>
    internal string Plural(string[] forms, double number) => forms[Math.Min(_form(number), forms.Length - 1)];

    private static Dictionary<string, string> Read(string code)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"CutSight.Core.Languages.{code}.po")
            ?? throw new InvalidOperationException($"{code}.po is not in the program.");
        using var reader = new StreamReader(stream);
        return PoFile.Read(reader.ReadToEnd()).Where(e => e.Id != "" && e.Text != "").ToDictionary(e => e.Id, e => e.Text);
    }
}
