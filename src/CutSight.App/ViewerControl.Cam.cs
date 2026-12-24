using System.Windows;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;

namespace CutSight.App;

/// <summary>
/// The folder NAME.sim that a CAM program wrote beside NAME.nc: its part, stock, fixtures and tools are taken over when the program is
/// opened. A CUTSIGHT comment of the program wins over it, and it wins over the settings of the viewer, which are for every program.
/// </summary>
public partial class ViewerControl
{
    /// <param name="Job">As it was read, for the zero of G54.</param>
    /// <param name="Stamp">Of its files, to read them again when they change.</param>
    /// <param name="Placed">Moved to where the program draws its work offset; null for a lathe or a wire program.</param>
    private sealed record CamRead(CamJob Job, string Stamp, Vec3 Shift, CamJob? Placed, IReadOnlyList<Diagnostic> Messages);

    private CamRead? _camRead;

    /// <summary>The program that it belongs to.</summary>
    private string? _camPath;

    /// <summary>The part that was last offered for the comparison, to tell it from one chosen by hand.</summary>
    private StlMesh? _camPart;

    private CamJob? Cam => _camRead?.Placed;

    private StockBox? CamStock => _toolpath.Settings?.Stock is null ? Cam?.Stock : null;

    /// <summary>At the stock that holds: CAM made the fixtures for its own, and they go with the sides of another one.</summary>
    private StlMesh? CamFixture => FixtureFromProgram ? null : KeptCamFixture();

    private (StlMesh Made, StockBox? Stock, StlMesh Placed)? _camFixture; // the same mesh as long as nothing changes

    private StlMesh? KeptCamFixture()
    {
        if (Cam?.Fixture is not { } made)
            return null;
        if (_camFixture is not { } kept || !ReferenceEquals(kept.Made, made) || kept.Stock != _stock)
            _camFixture = kept = (made, _stock, CamFixtureAt(_stock)!);
        return kept.Placed;
    }

    private StlMesh? CamFixtureAt(StockBox? stock) => Cam is { Fixture: { } made, Stock: { } its } && stock is not null ? FixtureFit.Follow(made, its, stock) : Cam?.Fixture;

    private bool InCam(int tool) => Cam?.Tools.ContainsKey(tool) == true && _toolpath.Settings?.Tools.ContainsKey(tool) != true;

    /// <summary>The folder beside the program, read again only when its files changed. Runs in the background.</summary>
    private static CamRead? ReadCam(string? path, CamRead? last)
    {
        if (CamJob.Beside(path) is not { } folder)
            return null;
        string stamp = CamJob.Stamp(folder);
        return last is not null && last.Job.Folder == folder && last.Stamp == stamp && stamp.Length > 0 ? last
            : new CamRead(CamJob.Load(folder), stamp, Vec3.Zero, null, []);
    }

    /// <summary>The folder for the program as it was read: where its work offset is, and whether the two belong together. Runs in the background.</summary>
    private static CamRead PlaceCam(CamRead read, Toolpath toolpath, CamRead? last)
    {
        var shift = toolpath.WorkPlaces.GetValueOrDefault(read.Job.WorkCode);
        // The same meshes stay while the program is being edited: what was worked out for them still holds.
        var placed = ReferenceEquals(read, last) && last.Placed is not null && last.Shift == shift ? last.Placed : read.Job.At(shift);
        return read with { Shift = shift, Placed = toolpath.IsTurning || toolpath.IsWireEdm ? null : placed, Messages = placed.Check(toolpath) };
    }

    /// <summary>
    /// The part of the folder is what Compare compares with, until another part or program is chosen for this program. The comparison is not
    /// switched on by itself; with one on, a part chosen by hand stays for the next program.
    /// </summary>
    private void TakePartOfCam(bool newFile)
    {
        var part = Cam?.Part;
        bool had = _camPart is not null && ReferenceEquals(_part, _camPart);
        if (ReferenceEquals(part, _camPart) && (had || !newFile))
            return;
        _camPart = part;
        if (!had && (_part is not null || _otherPath is not null) && (!newFile || CompareButton.IsChecked == true))
            return;
        if (part is not null)
        {
            UsePart(part, Cam!.Name, Cam.Folder);
        }
        else if (had)
        {
            // It was the part of the program before.
            (_part, _partTop, _turnedReference) = (null, null, null);
            CompareButton.IsChecked = false;
            if (_side == SidePageKind.Compare)
                CloseSide();
        }
    }
}
