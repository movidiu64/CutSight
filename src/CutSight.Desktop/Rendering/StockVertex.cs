using System.Runtime.InteropServices;
using OpenTK.Graphics.OpenGL4;

namespace CutSight.Desktop.Rendering;

/// <summary>
/// A corner of the stock's surface: position, normal and colour as in <see cref="ToolMesh"/>, but in 20 bytes, not 36. A fine stock has millions, and
/// the driver of the graphics card may keep them in the memory of the computer too.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal readonly struct StockVertex(float x, float y, float z, float normalX, float normalY, float normalZ, Rgb colour)
{
    public const int Size = 20;

    private readonly float _x = x, _y = y, _z = z;
    private readonly uint _normal = Tenth(normalX) | Tenth(normalY) << 10 | Tenth(normalZ) << 20;
    private readonly uint _colour = Eighth(colour.R) | Eighth(colour.G) << 8 | Eighth(colour.B) << 16 | 0xFF000000;

    /// <summary>−1 to 1 in ten bits with a sign.</summary>
    private static uint Tenth(float value) => (uint)(int)MathF.Round(Math.Clamp(value, -1, 1) * 511) & 0x3FF;

    private static uint Eighth(float value) => (uint)MathF.Round(Math.Clamp(value, 0, 1) * 255);

    /// <summary>For the vertex array and buffer in use.</summary>
    public static void Describe()
    {
        GL.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, Size, 0);
        GL.VertexAttribPointer(1, 4, VertexAttribPointerType.Int2101010Rev, true, Size, 12);
        GL.VertexAttribPointer(2, 4, VertexAttribPointerType.UnsignedByte, true, Size, 16);
        for (int i = 0; i < 3; i++)
            GL.EnableVertexAttribArray(i);
    }
}
