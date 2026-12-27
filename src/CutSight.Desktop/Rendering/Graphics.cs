using OpenTK.Graphics.OpenGL4;

namespace CutSight.Desktop.Rendering;

/// <summary>Takes things off the graphics card, unless it has lost them by itself.</summary>
internal static class Graphics
{
    public static bool Lost { get; set; }

    public static void DeleteBuffer(int buffer)
    {
        if (!Lost)
            GL.DeleteBuffer(buffer);
    }

    public static void DeleteVertexArray(int array)
    {
        if (!Lost)
            GL.DeleteVertexArray(array);
    }

    public static void DeleteProgram(int program)
    {
        if (!Lost)
            GL.DeleteProgram(program);
    }
}
