using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace CutSight.Desktop.Rendering;

/// <summary>A linked vertex + fragment shader pair.</summary>
internal sealed class ShaderProgram : IDisposable
{
    private readonly int _handle;

    public ShaderProgram(string vertexSource, string fragmentSource)
    {
        int vs = Compile(ShaderType.VertexShader, vertexSource);
        int fs = Compile(ShaderType.FragmentShader, fragmentSource);
        _handle = GL.CreateProgram();
        GL.AttachShader(_handle, vs);
        GL.AttachShader(_handle, fs);
        GL.LinkProgram(_handle);
        GL.GetProgram(_handle, GetProgramParameterName.LinkStatus, out int ok);
        if (ok == 0)
            throw new InvalidOperationException("Shader link failed: " + GL.GetProgramInfoLog(_handle));
        GL.DetachShader(_handle, vs);
        GL.DetachShader(_handle, fs);
        GL.DeleteShader(vs);
        GL.DeleteShader(fs);
    }

    public void Use() => GL.UseProgram(_handle);

    public void Set(string name, Matrix4 value) => GL.UniformMatrix4(GL.GetUniformLocation(_handle, name), false, ref value);

    public void Set(string name, float value) => GL.Uniform1(GL.GetUniformLocation(_handle, name), value);

    public void Set(string name, Vector3 value) => GL.Uniform3(GL.GetUniformLocation(_handle, name), value);

    public void Dispose() => Graphics.DeleteProgram(_handle);

    private static int Compile(ShaderType type, string source)
    {
        int shader = GL.CreateShader(type);
        // GLSL is ASCII only, and the source length goes to the driver in characters: a character of
        // two bytes (µ, °, Ø in a comment) would cut the end off the shader. Replace any such character.
        if (source.Any(c => c > 127))
            source = new string(source.Select(c => c > 127 ? ' ' : c).ToArray());
        GL.ShaderSource(shader, source);
        GL.CompileShader(shader);
        GL.GetShader(shader, ShaderParameter.CompileStatus, out int ok);
        if (ok == 0)
            throw new InvalidOperationException($"{type} compile failed: " + GL.GetShaderInfoLog(shader));
        return shader;
    }
}
