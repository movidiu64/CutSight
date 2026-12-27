using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using OpenTK.Mathematics;

namespace CutSight.Desktop.Rendering;

internal sealed partial class ToolpathRenderer
{
    private readonly LineBuffer _sectionFace = new();
    private (int Axis, double Level, bool Reverse)? _section;
    private Vector3 _sectionNormal;
    private float _sectionLimit;
    private bool _faceDirty;

    public void SetSection(int axis, double level, bool reverse)
    {
        (int Axis, double Level, bool Reverse)? next = axis < 0 ? null : (axis, level, reverse);
        if (_section == next)
            return;
        _section = next;
        _faceDirty = true;
        UpdatePlane();
    }

    private void UpdatePlane()
    {
        _sectionNormal = Vector3.Zero;
        _sectionLimit = 0;
        if (_section is not { } s)
            return;
        int sign = s.Reverse ? -1 : 1;
        _sectionNormal = (s.Axis switch { 0 => Vector3.UnitX, 1 => Vector3.UnitY, _ => Vector3.UnitZ }) * sign;
        double origin = s.Axis switch { 0 => Origin.X, 1 => Origin.Y, _ => Origin.Z };
        _sectionLimit = (float)((s.Level - origin) * sign);
    }

    // Clip the segment before projecting it, so a hidden cut cannot intercept a click.
    private bool ClipSegment(ref Vector3 a, ref Vector3 b)
    {
        if (_section is null)
            return true;
        float da = Vector3.Dot(a, _sectionNormal) - _sectionLimit;
        float db = Vector3.Dot(b, _sectionNormal) - _sectionLimit;
        if (da > 0 && db > 0)
            return false;
        if (da > 0 || db > 0)
        {
            var edge = a + (b - a) * (da / (da - db));
            if (da > 0) a = edge;
            else b = edge;
        }
        return true;
    }

    /// <summary>A point beyond the section plane: hidden, so it cannot be picked.</summary>
    public bool IsCutAway(Vec3 p)
    {
        if (_section is null)
            return false;
        var v = ToLocal(p);
        return Vector3.Dot(v, _sectionNormal) - _sectionLimit > 1e-3f;
    }

    /// <summary>Where a ray comes to what the section leaves: its start when that is not cut away; null when it never does.</summary>
    public Vec3? ToSection(Vec3 origin, Vec3 direction)
    {
        if (_section is not { } s || !IsCutAway(origin))
            return origin;
        double at = s.Axis switch { 0 => origin.X, 1 => origin.Y, _ => origin.Z }, along = s.Axis switch { 0 => direction.X, 1 => direction.Y, _ => direction.Z };
        double t = Math.Abs(along) < 1e-12 ? -1 : (s.Level - at) / along;
        return t < 0 ? null : origin + direction * t;
    }

    private void PrepareSection()
    {
        if (!_faceDirty && (_section is null || _stockMap?.Dirty is null))
            return;
        // While the stock is being cut, an X / Y section only changes when the cut reaches its row or column.
        if (!_faceDirty && _section is { Axis: 0 or 1 } cut && _stockMap is { Dirty: { } changed } m)
        {
            double low = cut.Axis == 0 ? m.Stock.Min.X : m.Stock.Min.Y;
            int index = (int)((cut.Level - low) / m.Cell);
            const int around = StockContour.Reach;
            if (cut.Axis == 0 ? index < changed.I0 - around || index > changed.I1 + around : index < changed.J0 - around || index > changed.J1 + around)
                return;
        }
        _faceDirty = false;
        _sectionFace.Clear();
        if (_section is not { } s || _stockMap is not { } map)
            return;
        foreach (var corner in StockSection.Cut(map, s.Axis, s.Level))
        {
            var v = ToLocal(corner);
            _sectionFace.AddVertex(v.X, v.Y, v.Z, new Rgb(1f, 0.63f, 0.24f));
        }
    }
}
