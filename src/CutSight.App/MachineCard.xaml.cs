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
    private sealed record Item(string Name, string Kind, MachineProfile? Profile, bool Own);

    private sealed record ControlItem(string? Id, string Name)
    {
        public override string ToString() => Name;
    }

    private sealed record RapidItem(RapidShape? Shape, string Name)
    {
        public override string ToString() => Name;
    }

    private IReadOnlyList<MachineProfile> _own = [];
    private string? _milling, _wireEdm;
    private bool _loading;

    public MachineCard() => InitializeComponent();

    /// <summary>The machine to use from now on for its kind (true: wire EDM), null for none; with true, it is to be saved too.</summary>
    public event Action<bool, MachineProfile?, bool>? Used;

    /// <summary>A machine of the user's is to be forgotten.</summary>
    public event Action<MachineProfile>? Deleted;

    private bool Wire => WireRadio.IsChecked == true;

    /// <param name="own">The machines that the user saved.</param>
    /// <param name="milling">The name of the one in use for milling.</param>
    /// <param name="wireEdm">The name of the one in use for wire EDM.</param>
    /// <param name="wire">Which kind to show.</param>
    public void Show(IReadOnlyList<MachineProfile> own, string? milling, string? wireEdm, bool wire)
    {
        (_own, _milling, _wireEdm) = (own, milling, wireEdm);
        MillRadio.IsChecked = !wire;
        WireRadio.IsChecked = wire;
        ShowKind();
    }

    private void Kind_Click(object sender, RoutedEventArgs e) => ShowKind();

    private void ShowKind()
    {
        MillFields.Visibility = Wire ? Visibility.Collapsed : Visibility.Visible;
        RapidFields.Visibility = MillFields.Visibility;
        RapidList.ItemsSource ??= new RapidItem[]
        {
            new(null, T("As its control does; not known: checked both ways")),
            new(RapidShape.Straight, T("In a straight line")),
            new(RapidShape.EachAxis, T("Each axis at its own speed")),
        };
        WireFields.Visibility = Wire ? Visibility.Visible : Visibility.Collapsed;
        // Among the wire controls the program itself decides, unless it names the machine.
        ControlText.Text = Wire ? T("Control, for programs that name this machine") : T("Control, for programs that do not show theirs");
        ControlList.ItemsSource = new ControlItem[] { new(null, Wire ? T("Not known") : T("Not known: as Fanuc / Haas")) }
            .Concat(ControlCatalog.All.Where(c => c.Value.Machine == (Wire ? MachineKind.WireEdm : MachineKind.Mill))
                .Select(c => new ControlItem(c.Key, NameOf(c.Key)))).ToList();

        var own = _own.Where(m => m.Wire == Wire).OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        List<Item> items = [new(T("No machine"), "", null, false), .. own.Select(m => new Item(m.Name, Kind(m, true), m, true)),
            .. MachineTemplates.All.Where(m => m.Wire == Wire && MachineProfile.Find(own, m.Name) is null).Select(m => new Item(m.Name, Kind(m, false), m, false))];
        _loading = true;
        MachineList.ItemsSource = items;
        var current = MachineProfile.Find(items.Select(i => i.Profile).OfType<MachineProfile>(), Wire ? _wireEdm : _milling);
        MachineList.SelectedItem = items.First(i => ReferenceEquals(i.Profile, current));
        _loading = false;
        ShowMachine();

        string Kind(MachineProfile m, bool mine) => string.Join(" × ", new[] { m.X, m.Y, m.Z }.OfType<AxisTravel>().Select(t => t.Length.ToString("0.#", CultureInfo.InvariantCulture)))
            + (mine ? "" : " · " + T("template"));
    }

    private static string NameOf(string control) => control switch
    {
        "fanuc" => "Fanuc",
        "fanuc-increments" => T("Fanuc, in increments"),
        "haas" => "Haas",
        "heidenhain-iso" => "Heidenhain",
        "philips-432" => "MAHO Philips 432",
        "linuxcnc" => "LinuxCNC",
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
        ErrorText.Visibility = Visibility.Collapsed;

        static string N(double? value) => value?.ToString("0.####", CultureInfo.InvariantCulture) ?? "";
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (MachineList.SelectedItem is Item { Own: true, Profile: { } machine })
            Deleted?.Invoke(machine);
    }

    private void Use_Click(object sender, RoutedEventArgs e)
    {
        TextBox? wrong = null;
        var travels = new[] { XBox, YBox, ZBox }.Select(Travel).ToArray();
        double?[] numbers = Wire
            ? [Number(UpperGuideBox), Number(LowerGuideBox, zero: true), Number(WireTravelBox), Number(WireAngleBox)]
            : [Number(SpindleBox), Number(FeedBox), Number(RapidBox), Number(RapidZBox)];
        if (wrong is null && Wire && numbers[3] >= 90)
            wrong = WireAngleBox;
        if (wrong is not null)
        {
            Fail(ReferenceEquals(wrong, XBox) || ReferenceEquals(wrong, YBox) || ReferenceEquals(wrong, ZBox)
                ? T("A travel is a length (762) or its two limits (-762..0).")
                : T("Enter positive numbers, an angle under 90°, or leave the box empty."));
            wrong.Focus();
            return;
        }

        var rapids = Wire ? null : (RapidList.SelectedItem as RapidItem)?.Shape;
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
            Used?.Invoke(Wire, null, false);
            return;
        }
        var machine = new MachineProfile
        {
            Name = name, Wire = Wire, Control = control, X = travels[0], Y = travels[1], Z = travels[2],
            Spindle = Wire ? null : numbers[0], Feed = Wire ? null : numbers[1], Rapid = Wire ? null : numbers[2] * 1000,
            RapidZ = Wire ? null : numbers[3] * 1000, Rapids = rapids,
            Guides = Wire && numbers.Any(n => n is not null) ? new WireMachine(numbers[0], numbers[1], numbers[2], numbers[3]) : null,
        };
        // A template taken as it is stays a template.
        bool save = !MachineTemplates.All.Any(t => t with { Source = null } == machine) || MachineProfile.Find(_own.Where(m => m.Wire == Wire), name) is not null;
        Used?.Invoke(Wire, machine, save);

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
