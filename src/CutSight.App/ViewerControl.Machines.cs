using System.Windows;
using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Machines;
using CutSight.Core.Toolpaths;

namespace CutSight.App;

/// <summary>The machines saved by name: one in use for milling, one for turning, one for wire EDM.</summary>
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
        MachineCard.Used += (use, machine, save) =>
        {
            if (save && machine is not null)
                _settings.Machines = [.. Without(machine), machine];
            UseMachine(use, machine?.Name);
            SaveSettings();
            _shop.Say(machine is null ? T("No machine is used.") : T($"{machine.Name} is used."));
            // The machine of the other kind of programs is only the one to use for them.
            if (use != SavedTool.UseOf(_toolpath))
            {
                ShowMachines(use);
                return;
            }
            _shopStale.Add(ShopPage.Machines);
            if (!WritesInProgram || !WriteSettings(machine is not null && SettingsComments.ForMachine(machine.Name) is { } name ? [name] : [], SettingsComments.Machine))
                Reload();
        };
        MachineCard.Deleted += machine =>
        {
            _settings.Machines = [.. Without(machine)];
            // Without a template of that name nothing is left to use.
            if (MachineProfile.Find(MachinesFor(machine.Use), machine.Name) is null && MachineProfile.Find([machine], MachineInUse(machine.Use)) is not null)
                UseMachine(machine.Use, null);
            SaveSettings();
            ShowMachines(machine.Use);
            Reload();
        };

        IEnumerable<MachineProfile> Without(MachineProfile machine) =>
            (_settings.Machines ?? []).Where(m => m.Use != machine.Use || MachineProfile.Find([m], machine.Name) is null);
    }

    /// <summary>The name of the machine chosen for this kind of programs.</summary>
    private string? MachineInUse(ToolUse use) => use switch { ToolUse.Wire => _settings.WireEdmMachine, ToolUse.Turning => _settings.TurningMachine, _ => _settings.MillingMachine };

    private void UseMachine(ToolUse use, string? name)
    {
        switch (use)
        {
            case ToolUse.Wire: _settings.WireEdmMachine = name; break;
            case ToolUse.Turning: _settings.TurningMachine = name; break;
            default: _settings.MillingMachine = name; break;
        }
    }

    /// <summary>The user's own machines, which win over a template of the same name, then the templates.</summary>
    private IReadOnlyList<MachineProfile> AllMachines => [.. _settings.Machines ?? [], .. MachineTemplates.All];

    private IEnumerable<MachineProfile> MachinesFor(ToolUse use) => AllMachines.Where(m => m.Use == use);

    private InterpreterOptions WithMachines(InterpreterOptions options) => options with
    {
        Machines = AllMachines,
        MillingMachine = Chosen(ToolUse.Milling),
        WireEdmMachine = Chosen(ToolUse.Wire),
        TurningMachine = Chosen(ToolUse.Turning),
    };

    private MachineProfile? Chosen(ToolUse use) => MachineProfile.Find(MachinesFor(use), MachineInUse(use));

    private void ShowMachines(ToolUse use)
    {
        var program = SavedTool.UseOf(_toolpath);
        // The one that the program names, when it is changed there.
        string? named = WritesInProgram ? MachineProfile.Find(MachinesFor(program), _toolpath.Settings?.Machine)?.Name : null;
        MachineCard.Show(_settings.Machines ?? [], kind => kind == program && named is not null ? named : MachineInUse(kind), use);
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
