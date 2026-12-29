using CutSight.Core.Machining;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace CutSight.Desktop.Rendering;

/// <summary>The faces of the stock that are measured, and the one under the mouse: tinted, with their outline.</summary>
internal sealed partial class ToolpathRenderer
{
    private static readonly Rgb FaceColour = new(0.20f, 0.88f, 0.42f);

    private readonly LineBuffer _pickedFaces = new(), _pickedOutline = new(), _hoverFace = new(), _hoverOutline = new();
    private StockFace? _faceUnderMouse;

    public void SetPickedFaces(IEnumerable<StockFace> faces)
    {
        _pickedFaces.Clear();
        _pickedOutline.Clear();
        foreach (var face in faces)
            AddFace(face, _pickedFaces, _pickedOutline);
    }

    public void SetFaceUnderMouse(StockFace? face)
    {
        if (ReferenceEquals(face?.Corners, _faceUnderMouse?.Corners))
            return;
        _faceUnderMouse = face;
        _hoverFace.Clear();
        _hoverOutline.Clear();
        if (face is not null)
            AddFace(face, _hoverFace, _hoverOutline);
    }

    private void AddFace(StockFace face, LineBuffer fill, LineBuffer outline)
    {
        foreach (var corner in face.Corners)
        {
            var p = ToLocal(corner);
            fill.AddVertex(p.X, p.Y, p.Z, FaceColour);
        }
        foreach (var loop in face.Loops)
        {
            for (int k = 0; k < loop.Points.Count; k++)
                outline.AddLine(ToLocal(loop.Points[k]), ToLocal(loop.Points[(k + 1) % loop.Points.Count]), FaceColour);
        }
    }

    private void DrawFaces(Matrix4 viewProjection)
    {
        if (_pickedFaces.VertexCount + _hoverFace.VertexCount == 0)
            return;
        // The stock itself stands a little back (see DrawStock), so the same triangles lie before it.
        _shader!.Set("uOnLight", 0f);
        GL.DepthMask(false);
        _shader.Set("uAlpha", 0.45f);
        _pickedFaces.Draw(PrimitiveType.Triangles);
        _shader.Set("uAlpha", 0.28f);
        _hoverFace.Draw(PrimitiveType.Triangles);
        GL.DepthMask(true);
        _shader.Set("uAlpha", 1f);
        _shader.Set("uOnLight", OnLight ? 1f : 0f);
        DrawWide(viewProjection, _pickedOutline, through: 0.35f);
        DrawWide(viewProjection, _hoverOutline, through: 0.2f);
    }
}
