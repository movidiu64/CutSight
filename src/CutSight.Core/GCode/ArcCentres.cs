namespace CutSight.Core.GCode;

/// <summary>
/// Programs whose I, J and K are the place of an arc's centre, without G90.1, on a control that has them as distances from the start
/// of the arc. CutSight says that it looks so and leaves the choice to the program: (CUTSIGHT CENTRES ABSOLUTE).
/// </summary>
public sealed partial class Interpreter
{
    /// <summary>A mill of Fanuc, Haas or LinuxCNC; the other controls have a rule of their own, and a lathe has X as a diameter.</summary>
    private bool _centresCanBeChosen;

    private sealed class ArcCentres
    {
        /// <summary>The first line with an arc that is wrong as it is read and right with its centre as a place.</summary>
        public int? FirstWrong { get; private set; }

        /// <summary>Some arc does not fit with its centre as a place: then the program is not written so.</summary>
        public bool OthersThanPlaces { get; set; }

        /// <summary>An arc was drawn about its centre as a place.</summary>
        public bool PlacesUsed { get; set; }

        public void Wrong(int line) => FirstWrong ??= line;
    }

    private sealed partial class State
    {
        public ArcCentres Centres { get; } = new();

        /// <summary>The first line of the program itself with a space inside a number.</summary>
        public int? SpacedNumberLine { get; set; }

        public void Say(int line, DiagnosticSeverity severity, LocalText message) => Diagnostics.Add(Diagnostic.Create(line, severity, message));

        /// <summary>It was said that the control may not take the spaces out.</summary>
        public bool SpacesSaid { get; set; }
    }

    private void SayCentres(State s)
    {
        if (_options.ArcCentresAbsolute is bool absolute)
        {
            int at = s.Settings?.ArcCentresLine ?? 0;
            if (!_centresCanBeChosen)
                s.Warning(at, $"CUTSIGHT CENTRES does not count here: only programs of Fanuc, Haas and LinuxCNC mills can have their arc centres in two ways.");
            else if (absolute && !_dialect.LinuxCnc && s.Centres.PlacesUsed)
                s.Say(at, _dialect.HaasRules is null ? DiagnosticSeverity.Info : DiagnosticSeverity.Warning, $"The arcs are drawn with I, J and K as places. Fanuc and Haas have them as distances from the start of the arc: on such a machine this program stops or cuts other arcs.");
            return;
        }
        if (!_centresCanBeChosen || s.Centres is not { FirstWrong: int line, OthersThanPlaces: false })
            return;
        s.Warning(line, _dialect.LinuxCnc
            ? (LocalText)$"The centres of the arcs look absolute: every arc fits with I, J and K as places, and not every one with them as distances from its start. LinuxCNC has them so only after G90.1, which is not in the program. Write G90.1, or (CUTSIGHT CENTRES ABSOLUTE) to see it here."
            : $"The centres of the arcs look absolute: every arc fits with I, J and K as places, and not every one with them as distances from its start. If your machine has them so, write (CUTSIGHT CENTRES ABSOLUTE) in the program. Fanuc and Haas do not: for them the program has to be made again.");
    }

    /// <summary>A line without the spaces inside its numbers, with what is to be said about them.</summary>
    /// <param name="line">Its place in the program, or null in a subprogram from another file.</param>
    private string CloseNumbers(string text, int? line, State s, Action<Diagnostic>? say = null)
    {
        var found = new List<SpacedNumbers.Found>();
        string closed = SpacedNumbers.Close(text, found);
        if (found.Count == 0)
            return text;
        if (line is not null)
            s.SpacedNumberLine ??= line;
        say ??= s.Diagnostics.Add;
        foreach (var number in found.Where(f => f.BetweenDigits))
            say(Diagnostic.Create(line ?? 0, DiagnosticSeverity.Warning, $"{number.Letter}{number.Written} has a space inside the number: it is read as {number.Letter}{number.Number.TrimEnd('.')}. If a letter is missing there, the tool goes to a wrong place."));
        if (_dialect.HaasRules != false && !s.SpacesSaid)
        {
            s.SpacesSaid = true;
            say(Diagnostic.Create(line ?? 0, DiagnosticSeverity.Info, "Spaces inside a number (Y- 5) are read as if they were not there. Fanuc takes them out; that Haas does the same is assumed, for its manual does not say it."));
        }
        return closed;
    }
}
