using System.Globalization;
using CutSight.Core.Editing;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;
using CutSight.Core.Wire;

namespace CutSight.Desktop;

/// <summary>The machine setup: what the page shows, and where Apply puts it.</summary>
public partial class ViewerControl
{
    private void ShowSetup()
    {
        // The offsets in the viewer are those of a mill or a wire machine: a lathe has its own in the program, with X as a diameter.
        bool lathe = _toolpath.IsTurning;
        SetupCard.ShowFor(string.IsNullOrWhiteSpace(_text) ? null : SavedTool.UseOf(_toolpath));
        var table = new Dictionary<int, double[]>(lathe ? [] : _settings.WorkOffsets ?? new());
        var own = lathe || WritesInProgram ? _toolpath.Settings : null; // what the program sets is changed there
        foreach (var (code, offset) in own?.WorkOffsets ?? new Dictionary<int, Vec3>())
            table[code] = [lathe ? 2 * offset.X : offset.X, offset.Y, offset.Z];
        string F(double v) => v.ToString("0.####", CultureInfo.InvariantCulture);
        foreach (var (code, x, y, z) in SetupCard.WorkFields())
        {
            bool known = table.TryGetValue(code, out var v) && v is { Length: 3 };
            x.Text = known ? F(v![0]) : "";
            y.Text = known ? F(v![1]) : "";
            z.Text = known ? F(v![2]) : "";
        }
        SetupCard.WireDiameterBox.Text = (own?.WireDiameter ?? _settings.WireDiameter) is double diameter ? F(diameter) : "";
        SetupCard.WireGapBox.Text = F(own?.WireGap ?? _settings.WireGap);
        SetupCard.WireFeedBox.Text = F(own?.WireFeed ?? _settings.WireFeedRate);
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

    /// <summary>What the fields showed when the page was filled: only what is changed goes into the program.</summary>
    private Dictionary<string, string> _setupShown = [];

    private Dictionary<string, string> SetupTexts()
    {
        var texts = SetupCard.WorkFields().ToDictionary(f => SettingsComments.OffsetKey(f.Code), f => $"{f.X.Text}|{f.Y.Text}|{f.Z.Text}");
        texts["diameter"] = SetupCard.WireDiameterBox.Written();
        texts["gap"] = SetupCard.WireGapBox.Written();
        texts["feed"] = $"{SetupCard.WireFeedBox.Text}|{SetupCard.WireAverageCheck.IsChecked}";
        texts[SettingsComments.Rate] = SetupCard.WireRatesBox.Written();
        return texts;
    }

    /// <summary>
    /// The changed fields as comments of the program. A field that is emptied goes from the viewer's settings too, or its
    /// value there would come back. False when nothing was written.
    /// </summary>
    private bool WriteSetup(Dictionary<int, double[]> offsets, double? diameter, double gap, double feed, IReadOnlyDictionary<string, double> rates)
    {
        bool inch = _toolpath.InchUnits;
        var now = SetupTexts();
        bool Changed(string name) => now[name] != _setupShown.GetValueOrDefault(name);
        var (keys, texts) = (new List<string>(), new List<SettingText>());
        foreach (var (code, _, _, _) in SetupCard.WorkFields().Where(f => Changed(SettingsComments.OffsetKey(f.Code))))
        {
            keys.Add(SettingsComments.OffsetKey(code));
            if (offsets.TryGetValue(code, out var v))
                texts.Add(SettingsComments.For(code, new Vec3(_toolpath.IsTurning ? v[0] / 2 : v[0], v[1], v[2]), inch, _toolpath.IsTurning));
            else if (!_toolpath.IsTurning)
                _settings.WorkOffsets?.Remove(code);
        }
        var own = _toolpath.Settings;
        var (d, g, f) = (own?.WireDiameter, own?.WireGap, own?.WireFeed);
        if (Changed("diameter") || Changed("gap"))
        {
            (d, g) = (diameter, diameter is null ? null : gap);
            if (diameter is null)
                (_settings.WireDiameter, _settings.WireGap) = (null, 0);
        }
        if (Changed("feed"))
        {
            f = SetupCard.WireAverageCheck.IsChecked == true ? feed : null;
            if (f is null) // a speed of each pass has no comment
                (_settings.WireFeedRate, _settings.WireFeedPerPass) = (feed, true);
        }
        if (Changed("diameter") || Changed("gap") || Changed("feed"))
        {
            keys.Add(SettingsComments.Wire);
            if (SettingsComments.ForWire(d, g, own?.PartHeight, f, inch) is { } wire)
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
        var table = new Dictionary<int, double[]>();
        foreach (var (code, x, y, z) in SetupCard.WorkFields())
        {
            var boxes = new[] { x, y, z };
            if (boxes.All(b => string.IsNullOrWhiteSpace(b.Text)))
                continue; // not set
            var values = new double[3];
            for (int k = 0; k < 3; k++)
            {
                string text = boxes[k].Written().Trim().Replace(',', '.');
                if (text.Length == 0)
                    text = "0";
                if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out values[k]) || !double.IsFinite(values[k]))
                {
                    SetupCard.Fail(T($"G{code}: every value must be a number."));
                    return;
                }
            }
            table[code] = values;
        }
        static bool ReadWire(TextBox box, out double value) =>
            double.TryParse(box.Written().Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value);

        bool automatic = string.IsNullOrWhiteSpace(SetupCard.WireDiameterBox.Written());
        double diameter = 0;
        if ((!automatic && (!ReadWire(SetupCard.WireDiameterBox, out diameter) || diameter <= 0))
            || !ReadWire(SetupCard.WireGapBox, out double gap) || gap < 0 || (automatic && gap != 0)
            || !ReadWire(SetupCard.WireFeedBox, out double rate) || rate <= 0)
        {
            SetupCard.Fail(T("Enter positive diameter and feed, with a non-negative gap. For automatic diameter use gap 0."));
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
        if (_toolpath.IsTurning || WritesInProgram)
        {
            written = WriteSetup(table, automatic ? null : diameter, gap, rate, rates);
        }
        else
        {
            _settings.WireFeedPerPass = SetupCard.WireAverageCheck.IsChecked != true;
            _settings.WireRates = rates.Count == 0 ? null : new Dictionary<string, double>(rates);
            _settings.WireDiameter = automatic ? null : diameter;
            _settings.WireGap = gap;
            _settings.WireFeedRate = rate;
            _settings.WorkOffsets = table;
        }
        _settings.Save();
        if (!written)
            Reload();
    }
}
