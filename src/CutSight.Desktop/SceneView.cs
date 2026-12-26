using Avalonia.OpenGL;
using Avalonia.OpenGL.Controls;
using Avalonia.Rendering;
using OpenTK.Graphics.OpenGL4;

namespace CutSight.Desktop;

/// <summary>The place of the 3D view, in the OpenGL of Avalonia. What is drawn there, and the mouse on it, belong to the <see cref="ViewerControl"/>.</summary>
public sealed class SceneView : OpenGlControlBase, ICustomHitTest
{
    /// <summary>The OpenGL this is drawn with, or null until it is known; empty when there is none.</summary>
    public string? Graphics { get; private set; }

    public event Action? GraphicsKnown;

    /// <summary>This OpenGL ends: what is on the graphics card has to be taken off (false), or is gone already (true). Another one may follow.</summary>
    public event Action<bool>? GraphicsEnds;

    public event Action? Drawing;

    /// <summary>Only drawings of its own are hit by the mouse in Avalonia, and what OpenGL draws is none.</summary>
    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    /// <summary>Asks for a new picture; many times before the next one are as good as once.</summary>
    public void Draw() => RequestNextFrameRendering();

    protected override void OnOpenGlInit(GlInterface gl)
    {
        GL.LoadBindings(new Bindings(gl));
        Graphics = $"OpenGL {GL.GetString(StringName.Version)}, {GL.GetString(StringName.Renderer)}";
        GraphicsKnown?.Invoke();
    }

    protected override void OnOpenGlDeinit(GlInterface gl) => GraphicsEnds?.Invoke(false);

    protected override void OnOpenGlLost() => GraphicsEnds?.Invoke(true);

    /// <summary>Called when the window has had time to start and there is still no OpenGL.</summary>
    public void GiveUpWithoutGraphics()
    {
        if (Graphics is not null)
            return;
        Graphics = "";
        GraphicsKnown?.Invoke();
    }

    protected override void OnOpenGlRender(GlInterface gl, int framebuffer)
    {
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer);
        GL.Viewport(0, 0, Math.Max(1, (int)(Bounds.Width * scale)), Math.Max(1, (int)(Bounds.Height * scale)));
        Drawing?.Invoke();
    }

    private sealed class Bindings(GlInterface gl) : OpenTK.IBindingsContext
    {
        public nint GetProcAddress(string name) => gl.GetProcAddress(name);
    }
}
