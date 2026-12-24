using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using CutSight.Core.GCode;
using CutSight.Core.Machines;
using CutSight.Core.Toolpaths;
using CutSight.Core.Wire;

namespace CutSight.App;

/// <summary>The machines of the shop and the templates: choosing one, changing its values, saving it by name.</summary>
public partial class MachineCard : UserControl
{
    /// <summary>A line of the list: a machine, no machine, or the title of a group.</summary>
    private sealed record Item(string Name, string Kind, MachineProfile? Profile, bool Own, bool IsMachine = true, string Mark = "")
    {
        public double NameSize => IsMachine ? 12.5 : 11;

        public Visibility KindShown => Kind.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private sealed record ControlItem(string? Id, string Name)
    {
        public override string ToString() => Name;
    }

    private sealed record RapidItem(RapidShape? Shape, string Name)
    {
        public override string ToString() => Name;
    }

    private IReadOnlyList<MachineProfile> _own = [];
    private Func<ToolUse, string?> _used = _ => null;
    private string _shown = "";
    private bool _loading;

    public MachineCard() => InitializeComponent();

    /// <summary>The machine to use from now on for its kind of programs, null for none; with true, it is to be saved too.</summary>
    internal event Action<ToolUse, MachineProfile?, bool>? Used;

    /// <summary>A machine of the user's is to be forgotten.</summary>
    internal event Action<MachineProfile>? Deleted;

    /// <summary>Something in the boxes was changed since the machine was shown.</summary>
    internal bool Edited => Texts() != _shown;

    /// <summary>The kind that is looked at.</summary>
    internal ToolUse Use => WireRadio.IsChecked == true ? ToolUse.Wire : TurnRadio.IsChecked == true ? ToolUse.Turning : ToolUse.Milling;

    /// <param name="own">The machines that the user saved.</param>
    /// <param name="used">The name of the one in use for a kind of programs.</param>
    /// <param name="use">Which kind to show.</param>
    internal void Show(IReadOnlyList<MachineProfile> own, Func<ToolUse, string?> used, ToolUse use)
    {
        (_own, _used) = (own, used);
        (MillRadio.IsChecked, TurnRadio.IsChecked, WireRadio.IsChecked) = (use == ToolUse.Milling, use == ToolUse.Turning, use == ToolUse.Wire);
        ShowKind();
    }

    private string Texts() => string.Join("|", new[] { NameBox, XBox, YBox, ZBox, DiameterBox, SpindleBox, FeedBox, RapidBox, RapidZBox, UpperGuideBox, LowerGuideBox, WireTravelBox, WireAngleBox }.Select(b => b.Text))
        + $"|{ControlList.SelectedIndex}|{RapidList.SelectedIndex}";

    private void Kind_Click(object sender, RoutedEventArgs e) => ShowKind();

    private void ShowKind()
    {
        var use = Use;
        bool wire = use == ToolUse.Wire, lathe = use == ToolUse.Turning;
        SpeedFields.Visibility = RapidsField.Visibility = Shown(!wire);
        YField.Visibility = Shown(!lathe);
        DiameterField.Visibility = Shown(lathe);
        RapidLabel.Text = lathe ? T("Rapid X (m/min)") : T("Rapid X / Y (m/min)");
        TravelText.Text = lathe ? T("The way of the slides. That of X is half of what the diameter changes.")
            : T("The length, e.g. 762, or its limits on the machine, e.g. -762..0. With the limits and G54 in Machine setup, X and Y are checked at their place too.");
        RapidList.ItemsSource ??= new RapidItem[]
        {
            new(null, T("As its control does; not known: checked both ways")),
            new(RapidShape.Straight, T("In a straight line")),
            new(RapidShape.EachAxis, T("Each axis at its own speed")),
        };
        WireFields.Visibility = Shown(wire);
        // Among the wire controls the program itself decides, unless it names the machine.
        ControlText.Text = wire ? T("Control, for programs that name this machine") : T("Control, for programs that do not show theirs");
        ControlList.ItemsSource = new ControlItem[] { new(null, wire ? T("Not known") : lathe ? T("Not known: as Fanuc") : T("Not known: as Fanuc / Haas")) }
            .Concat(ControlCatalog.All.Where(c => c.Value.Machine == (wire ? MachineKind.WireEdm : lathe ? MachineKind.Lathe : MachineKind.Mill))
                .Select(c => new ControlItem(c.Key, NameOf(c.Key)))).ToList();

        var own = _own.Where(m => m.Use == use).OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var templates = MachineTemplates.All.Where(m => m.Use == use && MachineProfile.Find(own, m.Name) is null).ToList();
        var current = MachineProfile.Find(own.Concat(templates), _used(use));
        List<Item> items = [new(T("No machine"), "", null, false, Mark: current is null ? T("in use") : "")];
        if (own.Count > 0)
            items.AddRange([Title(T("Your machines")), .. own.Select(m => Line(m, true))]);
        items.AddRange([Title(T("Templates, with the values of their makers")), .. templates.Select(m => Line(m, false))]);
        _loading = true;
        MachineList.ItemsSource = items;
        var chosen = items.First(i => i.IsMachine && ReferenceEquals(i.Profile, current));
        MachineList.SelectedItem = chosen;
        MachineList.ScrollIntoView(chosen);
        _loading = false;
        ShowMachine();

        static Item Title(string text) => new(text, "", null, false, IsMachine: false);

        Item Line(MachineProfile m, bool mine) => new(m.Name, SizeOf(m), m, mine, Mark: ReferenceEquals(m, current) ? T("in use") : "");
    }

    private static Visibility Shown(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>762 × 406 × 508, or Ø330 · 213 × 572 of a lathe.</summary>
    private static string SizeOf(MachineProfile m)
    {
        string travels = string.Join(" × ", new[] { m.X, m.Y, m.Z }.OfType<AxisTravel>().Select(t => t.Length.ToString("0.#", CultureInfo.InvariantCulture)));
        string diameter = m.MaxDiameter is double d ? string.Create(CultureInfo.InvariantCulture, $"Ø{d:0.#}") : "";
        return string.Join(" · ", new[] { diameter, travels }.Where(t => t.Length > 0));
    }

    private static string NameOf(string control) => control switch
    {
        "fanuc" => "Fanuc",
        "fanuc-increments" => T("Fanuc, in increments"),
        "haas" => "Haas",
        "heidenhain-iso" => "Heidenhain",
        "philips-432" => "MAHO Philips 432",
        "linuxcnc" => "LinuxCNC",
        "fanuc-lathe" => T("Fanuc lathe"),
        "haas-lathe" => T("Haas lathe"),
        "sodick-wire" => "Sodick",
        "charmilles-wire" => "Charmilles Robofil, ISO",
        "fanuc-wire" => "Fanuc ROBOCUT",
        _ => control,
    };

    private void Machine_Chosen(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading)
            ShowMachine();
    }

    private void ShowMachine()
    {
        var item = MachineList.SelectedItem as Item;
        var m = item?.Profile;
        NameBox.Text = m?.Name ?? "";
        ControlList.SelectedItem = ControlList.Items.OfType<ControlItem>().FirstOrDefault(c => c.Id == m?.Control) ?? ControlList.Items[0];
        XBox.Text = m?.X?.ToString() ?? "";
        YBox.Text = m?.Y?.ToString() ?? "";
        ZBox.Text = m?.Z?.ToString() ?? "";
        DiameterBox.Text = N(m?.MaxDiameter);
        SpindleBox.Text = N(m?.Spindle);
        FeedBox.Text = N(m?.Feed);
        RapidBox.Text = N(m?.Rapid / 1000);
        RapidZBox.Text = N(m?.RapidZ / 1000);
        RapidList.SelectedItem = RapidList.Items.OfType<RapidItem>().FirstOrDefault(r => r.Shape == m?.Rapids) ?? RapidList.Items[0];
        UpperGuideBox.Text = N(m?.Guides?.UpperGuide);
        LowerGuideBox.Text = N(m?.Guides?.LowerGuide);
        WireTravelBox.Text = N(m?.Guides?.Travel);
        WireAngleBox.Text = N(m?.Guides?.MaxAngle);
        TemplateText.Visibility = item is { Own: false, Profile: not null } ? Visibility.Visible : Visibility.Collapsed;
        DeleteButton.Visibility = item is { Own: true } ? Visibility.Visible : Visibility.Collapsed;
        UseButton.Content = item is { Own: false } ? T("Use") : T("Save and use");
        ErrorText.Visibility = Visibility.Collapsed;
        _shown = Texts();

        static string N(double? value) => value?.ToString("0.####", CultureInfo.InvariantCulture) ?? "";
    }

    internal void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (MachineList.SelectedItem is Item { Own: true, Profile: { } machine })
            Deleted?.Invoke(machine);
    }

    internal void Use_Click(object sender, RoutedEventArgs e)
    {
        TextBox? wrong = null;
        var use = Use;
        bool wire = use == ToolUse.Wire, lathe = use == ToolUse.Turning;
        var travels = new[] { XBox, YBox, ZBox }.Select(Travel).ToArray();
        double?[] numbers = wire
            ? [Number(UpperGuideBox), Number(LowerGuideBox, zero: true), Number(WireTravelBox), Number(WireAngleBox)]
            : [Number(SpindleBox), Number(FeedBox), Number(RapidBox), Number(RapidZBox), Number(DiameterBox)];
        if (lathe)
        {
            // The places of a lathe are shown as diameters and depend on the tool: only the length says something.
            travels[1] = null;
            wrong ??= travels[0]?.From is not null ? XBox : travels[2]?.From is not null ? ZBox : null;
        }
        if (wrong is null && wire && numbers[3] >= 90)
            wrong = WireAngleBox;
        if (wrong is not null)
        {
            Fail(ReferenceEquals(wrong, XBox) || ReferenceEquals(wrong, YBox) || ReferenceEquals(wrong, ZBox)
                ? lathe ? T("On a lathe a travel is given by its length, e.g. 213.") : T("A travel is a length (762) or its two limits (-762..0).")
                : T("Enter positive numbers, an angle under 90°, or leave the box empty."));
            wrong.Focus();
            return;
        }

        var rapids = wire ? null : (RapidList.SelectedItem as RapidItem)?.Shape;
        string? control = (ControlList.SelectedItem as ControlItem)?.Id;
        string name = NameBox.Text.Trim();
        if (name.Length == 0)
        {
            if (control is not null || rapids is not null || travels.Any(t => t is not null) || numbers.Any(n => n is not null))
            {
                Fail(T("Give the machine a name."));
                NameBox.Focus();
                return;
            }
            Used?.Invoke(use, null, false);
            return;
        }
        var machine = new MachineProfile
        {
            Name = name, Wire = wire, Lathe = lathe, Control = control, X = travels[0], Y = travels[1], Z = travels[2],
            MaxDiameter = lathe ? numbers[4] : null, Spindle = wire ? null : numbers[0], Feed = wire ? null : numbers[1],
            Rapid = wire ? null : numbers[2] * 1000, RapidZ = wire ? null : numbers[3] * 1000, Rapids = rapids,
            Guides = wire && numbers.Any(n => n is not null) ? new WireMachine(numbers[0], numbers[1], numbers[2], numbers[3]) : null,
        };
        // A template taken as it is stays a template.
        bool save = !MachineTemplates.All.Any(t => t with { Source = null } == machine) || MachineProfile.Find(_own.Where(m => m.Use == use), name) is not null;
        Used?.Invoke(use, machine, save);

        AxisTravel? Travel(TextBox box)
        {
            if (string.IsNullOrWhiteSpace(box.Text))
                return null;
            var travel = AxisTravel.Parse(box.Text);
            if (travel is null)
                wrong ??= box;
            return travel;
        }

        double? Number(TextBox box, bool zero = false)
        {
            if (string.IsNullOrWhiteSpace(box.Text))
                return null;
            if (double.TryParse(box.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                && double.IsFinite(value) && (value > 0 || (zero && value == 0)))
                return value;
            wrong ??= box;
            return null;
        }
    }

    private void Fail(string text)
    {
        ErrorText.Text = text;
        ErrorText.Visibility = Visibility.Visible;
    }
}
