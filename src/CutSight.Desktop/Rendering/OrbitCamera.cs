using OpenTK.Mathematics;

namespace CutSight.Desktop.Rendering;

/// <summary>
/// Orthographic camera orbiting a target, Z up (machine convention). Works in the renderer's
/// local coordinates (program coordinates minus the renderer origin). For a lathe the axes stand as its
/// operator sees them: Z to the right, X up.
/// </summary>
internal sealed class OrbitCamera
{
    private const float MaxPitch = 89.9f * MathF.PI / 180f;

    public Vector3 Target { get; set; }

    /// <summary>Azimuth of the eye around Z, radians.</summary>
    public float Yaw { get; set; }

    /// <summary>Elevation of the eye above the XY plane, radians.</summary>
    public float Pitch { get; set; }

    /// <summary>Height of the visible area in mm.</summary>
    public float ViewHeight { get; set; } = 100;

    /// <summary>Distance of the eye from the target; only bounds the depth range.</summary>
    public float Distance { get; set; } = 1000;

    /// <summary>Z to the right and X up, as at a lathe.</summary>
    public bool Lathe { get; set; }

    /// <summary>
    /// A direction of the camera's own axes (to the right, away from the front, up) in the axes of the program. On a mill they are the same.
    /// </summary>
    public Vector3 ToProgram(Vector3 v) => Lathe ? new(v.Z, -v.Y, v.X) : v;

    /// <summary>The other way round, which for a lathe is the same exchange.</summary>
    public Vector3 FromProgram(Vector3 v) => ToProgram(v);

    public OrbitCamera() => SetView(StandardView.Isometric);

    public Vector3 Forward
    {
        get
        {
            var toEye = new Vector3(MathF.Cos(Pitch) * MathF.Cos(Yaw), MathF.Cos(Pitch) * MathF.Sin(Yaw), MathF.Sin(Pitch));
            return ToProgram(-toEye);
        }
    }

    public Vector3 Right => Vector3.Normalize(Vector3.Cross(Forward, ToProgram(Vector3.UnitZ)));

    public Vector3 Up => Vector3.Cross(Right, Forward);

    public Matrix4 View => Matrix4.LookAt(Target - Forward * Distance, Target, ToProgram(Vector3.UnitZ));

    public Matrix4 Projection(float aspect) =>
        Matrix4.CreateOrthographic(ViewHeight * aspect, ViewHeight, 0.01f, Distance * 2);

    /// <summary>Row-vector order (OpenTK): p * View * Projection.</summary>
    public Matrix4 ViewProjection(float aspect) => View * Projection(aspect);

    public void SetView(StandardView view)
    {
        const float deg = MathF.PI / 180f;
        (Yaw, Pitch) = view switch
        {
            StandardView.Top => (-90 * deg, MaxPitch),
            StandardView.Front => (-90 * deg, 0f),
            StandardView.Right => (0f, 0f),
            _ => (-45 * deg, 35.264f * deg),
        };
    }

    public void Orbit(float dxPixels, float dyPixels)
    {
        Yaw -= dxPixels * 0.01f;
        Pitch = Math.Clamp(Pitch + dyPixels * 0.01f, -MaxPitch, MaxPitch);
    }

    public void Pan(float dxPixels, float dyPixels, float viewportHeightPixels)
    {
        float scale = ViewHeight / Math.Max(1, viewportHeightPixels);
        Target += (-Right * dxPixels + Up * dyPixels) * scale;
    }

    /// <summary>Zooms keeping the point under the cursor fixed. Offsets are from the viewport centre, y down.</summary>
    public void Zoom(float factor, float offsetX, float offsetY, float viewportHeightPixels)
    {
        float h = Math.Max(1, viewportHeightPixels);
        float newHeight = Math.Clamp(ViewHeight * factor, 0.01f, 1e6f);
        Target += (Right * offsetX - Up * offsetY) * ((ViewHeight - newHeight) / h);
        ViewHeight = newHeight;
    }

    /// <summary>Centres a box (local coordinates) and zooms so it fills the view with a margin.</summary>
    public void Fit(Vector3 min, Vector3 max, float aspect)
    {
        Target = (min + max) * 0.5f;
        var (across, up) = SizeOnScreen(min, max);
        ViewHeight = 1.1f * Math.Max(Math.Max(up, across / Math.Max(aspect, 0.001f)), 2f);
        Distance = Math.Max(1000f, (max - min).Length * 10f);
    }

    /// <summary>How wide and how high a box is seen from here. A high Z retract should not shrink the top view.</summary>
    public (float Width, float Height) SizeOnScreen(Vector3 min, Vector3 max)
    {
        var size = max - min;
        float Span(Vector3 axis) =>
            MathF.Abs(axis.X) * size.X + MathF.Abs(axis.Y) * size.Y + MathF.Abs(axis.Z) * size.Z;
        return (Span(Right), Span(Up));
    }
}

internal enum StandardView
{
    Isometric,
    Top,
    Front,
    Right,
}
