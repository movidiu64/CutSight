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
    /// <summary>A line of the list: a machine, no machine, a new one, or the title of a group.</summary>
    private sealed record Item(string Name, string Kind, MachineProfile? Profile, bool Own, bool IsMachine = true, string Mark = "")
    {
        public double NameSize => IsMachine ? 12.5 : 11;

        public Visibility KindShown => Kind.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>Of a title that opens and closes: which group, and whether it is open.</summary>
        public string? Group { get; init; }

        public bool Open { get; init; }

        public bool IsNew { get; init; }

        public string Chevron => Open ? "\uE70D" : "\uE76C";

        public Visibility ChevronShown => Group is null ? Visibility.Collapsed : Visibility.Visible;

        public Thickness Indent => new(IsMachine ? 8 : 0, 0, 0, 0);

        /// <summary>A machine can be chosen and a group can be opened; the two headings only say what follows.</summary>
        public bool Clickable => IsMachine || Group is not null;

        public double NameOpacity => Clickable ? 1 : 0.6;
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

    /// <summary>The line whose values are in the boxes: it stays the same when a search hides it in the list.</summary>
    private Item? _item;

    /// <summary>The makers whose templates the user opened or closed.</summary>
    private readonly Dictionary<string, bool> _groups = [];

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

    private void Kind_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = "";
        ShowKind();
    }

    private void ShowKind()
    {
        var use = Use;
        bool wire = use == ToolUse.Wire, lathe = use == ToolUse.Turning;
        SpeedHead.Visibility = SpeedFields.Visibility = RapidHead.Visibility = RapidFields.Visibility = RapidsField.Visibility = Shown(!wire);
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
        WireHead.Visibility = WireFields.Visibility = Shown(wire);
        // Among the wire controls the program itself decides, unless it names the machine.
        ControlText.Text = wire ? T("Control, for programs that name this machine") : T("Control, for programs that do not show theirs");
        ControlList.ItemsSource = new ControlItem[] { new(null, wire ? T("Not known") : lathe ? T("Not known: as Fanuc") : T("Not known: as Fanuc / Haas")) }
            .Concat(ControlCatalog.All.Where(c => c.Value.Machine == (wire ? MachineKind.WireEdm : lathe ? MachineKind.Lathe : MachineKind.Mill))
                .Select(c => new ControlItem(c.Key, NameOf(c.Key)))).ToList();

        var (items, current) = Lines();
        var chosen = items.FirstOrDefault(i => i.IsMachine && !i.IsNew && ReferenceEquals(i.Profile, current));
        _loading = true;
        MachineList.ItemsSource = items;
        MachineList.SelectedItem = chosen;
        if (chosen is not null)
            MachineList.ScrollIntoView(chosen);
        _loading = false;
        // A search may hide the machine in use: its values are shown all the same.
        _item = chosen ?? LineOf(current);
        ShowMachine();
    }

    /// <summary>The lines of the list for the kind that is looked at, and the machine that is in use for it.</summary>
    private (List<Item> Items, MachineProfile? Current) Lines()
    {
        var use = Use;
        var own = _own.Where(m => m.Use == use).OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var templates = MachineTemplates.All.Where(m => m.Use == use && MachineProfile.Find(own, m.Name) is null).ToList();
        var current = MachineProfile.Find(own.Concat(templates), _used(use));
        string search = SearchBox.Text.Trim();
        bool Found(MachineProfile m) => m.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase);

        List<Item> items = [];
        if (search.Length == 0)
            items.AddRange([NoMachine(current), new(T("New machine…"), "", null, false) { IsNew = true }]);
        var mine = own.Where(Found).ToList();
        if (mine.Count > 0)
            items.AddRange([Title(T("Your machines")), .. mine.Select(m => Line(m, true, current))]);
        var found = templates.Where(Found).ToList();
        if (found.Count == 0)
        {
            if (items.Count == 0)
                items.Add(Title(T("Nothing found")));
            return (items, current);
        }
        items.Add(Title(T("Templates, with the values of their makers")));
        var makers = found.GroupBy(m => MachineTemplates.MakerOf(m.Name)).ToList();
        // Open at the start: the maker of the machine in use, else the first.
        string first = current is not null && templates.Contains(current) ? MachineTemplates.MakerOf(current.Name) : makers[0].Key;
        foreach (var maker in makers)
        {
            string group = $"{use} {maker.Key}";
            bool open = search.Length > 0 || (_groups.TryGetValue(group, out bool chosenByUser) ? chosenByUser : maker.Key == first);
            items.Add(new(maker.Key, "", null, false, IsMachine: false, Mark: maker.Count().ToString(CultureInfo.InvariantCulture)) { Group = group, Open = open });
            if (open)
                items.AddRange(maker.Select(m => Line(m, false, current)));
        }
        return (items, current);

        static Item Title(string text) => new(text, "", null, false, IsMachine: false);
    }

    private static Item NoMachine(MachineProfile? current) => new(T("No machine"), "", null, false, Mark: current is null ? T("in use") : "");

    private static Item Line(MachineProfile m, bool mine, MachineProfile? current) => new(m.Name, SizeOf(m), m, mine, Mark: ReferenceEquals(m, current) ? T("in use") : "");

    private Item LineOf(MachineProfile? current) => current is null ? NoMachine(null) : Line(current, _own.Contains(current), current);

    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        // Before the card is shown there is nothing to search.
        if (MachineList.ItemsSource is not null)
            ShowList();
    }

    /// <summary>The list again, after a search or a group was opened: the boxes stay as they are.</summary>
    private void ShowList()
    {
        var (items, _) = Lines();
        _loading = true;
        MachineList.ItemsSource = items;
        MachineList.SelectedItem = items.FirstOrDefault(i => i.IsMachine && _item is not null && i.IsNew == _item.IsNew && ReferenceEquals(i.Profile, _item.Profile));
        _loading = false;
    }

    private void Search_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        // Enter in the search is not "Use".
        if (e.Key == System.Windows.Input.Key.Enter)
        {
            e.Handled = true;
            if (MachineList.Items.OfType<Item>().FirstOrDefault(i => i.IsMachine && !i.IsNew && i.Profile is not null) is { } first)
                MachineList.SelectedItem = first;
        }
        else if (e.Key == System.Windows.Input.Key.Escape && SearchBox.Text.Length > 0)
        {
            e.Handled = true;
            SearchBox.Text = "";
        }
    }

    private void Title_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is ListBoxItem { DataContext: Item { IsMachine: false } title })
        {
            e.Handled = true;
            Toggle(title);
        }
    }

    private void Title_Key(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is System.Windows.Input.Key.Enter or System.Windows.Input.Key.Space && sender is ListBoxItem { DataContext: Item { Group: not null } title })
        {
            e.Handled = true;
            Toggle(title);
        }
    }

    private void Toggle(Item title)
    {
        if (title.Group is null || SearchBox.Text.Trim().Length > 0)
            return;
        _groups[title.Group] = !title.Open;
        ShowList();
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
        if (_loading || MachineList.SelectedItem is not Item { IsMachine: true } chosen)
            return;
        _item = chosen;
        ShowMachine();
        if (chosen.IsNew)
            Dispatcher.BeginInvoke(() => NameBox.Focus());
    }

    private void ShowMachine()
    {
        var item = _item;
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
        SaveButton.Visibility = item is { Own: false, Profile: not null } ? Visibility.Visible : Visibility.Collapsed;
        UseButton.Content = item is { Own: false, IsNew: false } ? T("Use") : T("Save and use");
        ErrorText.Visibility = Visibility.Collapsed;
        _shown = Texts();

        static string N(double? value) => value?.ToString("0.####", CultureInfo.InvariantCulture) ?? "";
    }

    internal void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_item is { Own: true, Profile: { } machine })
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
            if (_item is { IsNew: true } || control is not null || rapids is not null || travels.Any(t => t is not null) || numbers.Any(n => n is not null))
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
        // A template taken as it is stays a template, unless it is wanted among the user's own.
        bool save = ReferenceEquals(sender, SaveButton) || !MachineTemplates.All.Any(t => t with { Source = null } == machine) || MachineProfile.Find(_own.Where(m => m.Use == use), name) is not null;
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
