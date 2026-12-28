using System.Globalization;
using CutSight.Core.Editing;
using CutSight.Core.Toolpaths;
using CutSight.Core.Wire;

namespace CutSight.Desktop;

/// <summary>The machine setup: what the page shows, and where Apply puts it.</summary>
public partial class ViewerControl
{
    private void ShowSetup()
    {
        SetupCard.ShowFor(string.IsNullOrWhiteSpace(_text) ? null : SavedTool.UseOf(_toolpath), WireNow());
        var own = WritesInProgram ? _toolpath.Settings : null; // what the program sets is changed there
        SetupCard.WireFeedBox.Text = (own?.WireFeed ?? _settings.WireFeedRate).ToString("0.####", CultureInfo.InvariantCulture);
        SetupCard.WireAverageCheck.IsChecked = own?.WireFeed is not null || !_settings.WireFeedPerPass;
        var rates = new Dictionary<string, double>(_settings.WireRates ?? []);
        foreach (var (condition, rate) in own?.WireRates ?? new Dictionary<string, double>())
            rates[condition] = rate;
        SetupCard.WireRatesBox.Text = WireRates.Format(rates);
        SetupCard.CornersStraightRadio.IsChecked = _settings.StraightOutsideCorners;
        SetupCard.CornersArcRadio.IsChecked = !_settings.StraightOutsideCorners;
        SetupCard.HaasDiameterCheck.IsChecked = _settings.HaasDiameterOffsets;
        _setupShown = SetupTexts();
        SetupCard.Shown();
    }

    /// <summary>The wire that holds for the program, or for every one when none is open: it is set in Tools.</summary>
    private string WireNow()
    {
        var own = _toolpath.Settings;
        if ((own?.WireDiameter ?? _settings.WireDiameter) is not { } diameter)
            return T("The diameter of the wire is not known: it is worked out from the offset of the program.");
        double gap = own?.WireDiameter is null ? _settings.WireGap : own.WireGap ?? 0;
        return gap > 0 ? T($"Wire Ø{L(diameter)} {UnitName}, gap {L(gap)} {UnitName} on each side") : T($"Wire Ø{L(diameter)} {UnitName}");
    }

    /// <summary>What the fields showed when the page was filled: only what is changed goes into the program.</summary>
    private Dictionary<string, string> _setupShown = [];

    private Dictionary<string, string> SetupTexts() => new()
    {
        ["feed"] = $"{SetupCard.WireFeedBox.Text}|{SetupCard.WireAverageCheck.IsChecked}",
        [SettingsComments.Rate] = SetupCard.WireRatesBox.Written(),
    };

    /// <summary>
    /// The changed fields as comments of the program. A field that is emptied goes from the viewer's settings too, or its
    /// value there would come back. False when nothing was written.
    /// </summary>
    private bool WriteSetup(double feed, IReadOnlyDictionary<string, double> rates)
    {
        bool inch = _toolpath.InchUnits;
        var now = SetupTexts();
        bool Changed(string name) => now[name] != _setupShown.GetValueOrDefault(name);
        var (keys, texts) = (new List<string>(), new List<SettingText>());
        if (Changed("feed"))
        {
            var own = _toolpath.Settings;
            double? average = SetupCard.WireAverageCheck.IsChecked == true ? feed : null;
            if (average is null) // a speed of each pass has no comment
                (_settings.WireFeedRate, _settings.WireFeedPerPass) = (feed, true);
            keys.Add(SettingsComments.Wire);
            if (SettingsComments.ForWire(own?.WireDiameter, own?.WireGap, own?.PartHeight, average, inch) is { } wire)
                texts.Add(wire);
        }
        if (Changed(SettingsComments.Rate))
        {
            keys.Add(SettingsComments.Rate);
            if (SettingsComments.For(rates, inch) is { } known)
                texts.Add(known);
            else
                _settings.WireRates = null;
        }
        return WriteSettings(texts, [.. keys]);
    }

    private void ApplySetup()
    {
        if (!double.TryParse(SetupCard.WireFeedBox.Written().Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double rate) || !double.IsFinite(rate) || rate <= 0)
        {
            SetupCard.Fail(T("The feed must be a number larger than 0."));
            return;
        }
        if (WireRates.Parse(SetupCard.WireRatesBox.Written()) is not { } rates)
        {
            SetupCard.Fail(T("Known speeds: write P and the number of passes, or a condition, each with its feed, e.g. P3 F2  C001 F2.5."));
            return;
        }
        _settings.StraightOutsideCorners = SetupCard.CornersStraightRadio.IsChecked == true;
        _settings.HaasDiameterOffsets = SetupCard.HaasDiameterCheck.IsChecked == true;
        _shopStale.Add(ShopPage.Setup);
        bool written = false;
        _shop.Say(T("Applied."));
        if (WritesInProgram)
        {
            written = WriteSetup(rate, rates);
        }
        else
        {
            _settings.WireFeedPerPass = SetupCard.WireAverageCheck.IsChecked != true;
            _settings.WireRates = rates.Count == 0 ? null : new Dictionary<string, double>(rates);
            _settings.WireFeedRate = rate;
        }
        _settings.Save();
        if (!written)
            Reload();
    }
}
