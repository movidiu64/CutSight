using System.Windows;
using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Machines;
using CutSight.Core.Toolpaths;

namespace CutSight.App;

/// <summary>The machines saved by name: one in use for milling, one for wire EDM.</summary>
public partial class ViewerControl
{
    private void SetUpMachines()
    {
        if (_settings.WireMachine is { } guides)
        {
            // From a test build in which the guides had no machine of their own.
            _settings.WireMachine = null;
            if (_settings.Machines is null)
            {
                _settings.Machines = [new MachineProfile { Name = T("My wire machine"), Wire = true, Guides = guides }];
                _settings.WireEdmMachine = _settings.Machines[0].Name;
            }
        }
        MachineCard.Used += (wire, machine, save) =>
        {
            if (save && machine is not null)
                _settings.Machines = [.. Without(machine), machine];
            if (wire)
                _settings.WireEdmMachine = machine?.Name;
            else
                _settings.MillingMachine = machine?.Name;
            MachinePopup.IsOpen = false;
            SaveSettings();
            // The machine of the other kind of programs is only the one to use for them.
            if (!WritesInProgram || wire != _toolpath.IsWireEdm
                || !WriteSettings(machine is not null && SettingsComments.ForMachine(machine.Name) is { } name ? [name] : [], SettingsComments.Machine))
                Reload();
        };
        MachineCard.Deleted += machine =>
        {
            _settings.Machines = [.. Without(machine)];
            if (MachineProfile.Find(MachinesFor(machine.Wire), machine.Name) is null)
            {
                // Without a template of that name nothing is left to use.
                if (machine.Wire && MachineProfile.Find([machine], _settings.WireEdmMachine) is not null)
                    _settings.WireEdmMachine = null;
                if (!machine.Wire && MachineProfile.Find([machine], _settings.MillingMachine) is not null)
                    _settings.MillingMachine = null;
            }
            SaveSettings();
            ShowMachines(machine.Wire);
            Reload();
        };

        IEnumerable<MachineProfile> Without(MachineProfile machine) =>
            (_settings.Machines ?? []).Where(m => m.Wire != machine.Wire || MachineProfile.Find([m], machine.Name) is null);
    }

    /// <summary>The user's own machines, which win over a template of the same name, then the templates.</summary>
    private IReadOnlyList<MachineProfile> AllMachines => [.. _settings.Machines ?? [], .. MachineTemplates.All];

    private IEnumerable<MachineProfile> MachinesFor(bool wire) => AllMachines.Where(m => m.Wire == wire);

    private InterpreterOptions WithMachines(InterpreterOptions options) => options with
    {
        Machines = AllMachines,
        MillingMachine = MachineProfile.Find(MachinesFor(wire: false), _settings.MillingMachine),
        WireEdmMachine = MachineProfile.Find(MachinesFor(wire: true), _settings.WireEdmMachine),
    };

    private void MachinesItem_Click(object sender, RoutedEventArgs e) => OpenFromMenu(MachinePopup);

    private void Machines_Opened(object? sender, EventArgs e) => ShowMachines(_toolpath.IsWireEdm);

    private void ShowMachines(bool wire)
    {
        // The one that the program names, when it is changed there.
        string? named = WritesInProgram ? MachineProfile.Find(MachinesFor(_toolpath.IsWireEdm), _toolpath.Settings?.Machine)?.Name : null;
        MachineCard.Show(_settings.Machines ?? [], !_toolpath.IsWireEdm && named is not null ? named : _settings.MillingMachine,
            _toolpath.IsWireEdm && named is not null ? named : _settings.WireEdmMachine, wire);
    }

    /// <summary>What a program takes of the machine: "Haas VF-2: X 139 of 762 · Y 88 of 406 mm".</summary>
    private static string? DescribeMachine(Toolpath toolpath)
    {
        if (MachineCheck.Find(toolpath) is not { } fit)
            return null;
        double scale = toolpath.InchUnits ? 1 / 25.4 : 1;
        string axes = string.Join(" · ", fit.Axes.Select(a => T($"{a.Axis} {a.Needs * scale:0.#} of {a.Travel.Length * scale:0.#}")));
        return axes.Length == 0 ? T($"Machine {fit.Machine.Name}") : T($"Machine {fit.Machine.Name}: {axes} {(toolpath.InchUnits ? "in" : "mm")}");
    }
}
