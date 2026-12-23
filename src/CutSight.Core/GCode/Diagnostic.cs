namespace CutSight.Core.GCode;

public enum DiagnosticSeverity
{
    Info,
    Warning,
    Error,
}

/// <summary>What a message is about, beside how serious it is.</summary>
public enum DiagnosticKind
{
    /// <summary>Reading and running the program (most messages).</summary>
    General,

    /// <summary>A value the simulator chose because the program or the setup does not give it.</summary>
    Assumption,

    /// <summary>Code that is read but not simulated (left out, or shown simplified).</summary>
    NotSimulated,

    /// <summary>Found by the program check (<see cref="CutSight.Core.Analysis.ProgramAnalyzer"/>).</summary>
    Check,
}

/// <summary>A message about one source line (zero-based).</summary>
public sealed record Diagnostic(int Line, DiagnosticSeverity Severity, LocalText Text, DiagnosticKind Kind = DiagnosticKind.General)
{
    /// <summary>In English; what people see is <see cref="LocalText.Local"/> of <see cref="Text"/>.</summary>
    public string Message => Text.English;

    /// <summary>
    /// A message from the interpreter, with its kind told from the wording: "not simulated", "left out",
    /// "not shown", "shown as" are code not simulated; "is used", "estimated", "taken from", "worked out",
    /// "read as" are values the simulator chose. Messages are written to keep these phrases.
    /// </summary>
    public static Diagnostic Create(int line, DiagnosticSeverity severity, LocalText message) =>
        new(line, severity, message, KindOf(message.English));

    public static DiagnosticKind KindOf(string message)
    {
        static bool Has(string text, string phrase) => text.Contains(phrase, StringComparison.OrdinalIgnoreCase);
        // Mistakes in the program stay general, even when they say what is done about them.
        if (Has(message, "same block") || Has(message, "both R and"))
            return DiagnosticKind.General;
        if (Has(message, "not simulated") || Has(message, "left out") || Has(message, "not shown") || Has(message, "shown as")
            || Has(message, "simulated in the") || Has(message, "simulated between"))
            return DiagnosticKind.NotSimulated;
        if (Has(message, " is used") || Has(message, "estimated") || Has(message, "taken from") || Has(message, "worked out")
            || Has(message, "read as") || Has(message, "assumed") || Has(message, "programmed path is shown")
            || Has(message, "runs on the programmed path"))
            return DiagnosticKind.Assumption;
        return DiagnosticKind.General;
    }
}
