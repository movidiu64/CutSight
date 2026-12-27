using System.Diagnostics;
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

    /// <summary>The next picture is about to be drawn: the time to place what lies over it, so that the window shows both together.</summary>
    public event Action? Preparing;

    public event Action? Drawing;

    /// <summary>A picture is done: what it took in all, and of that the wait for the graphics card, in milliseconds.</summary>
    public event Action<double, double>? Drawn;

    /// <summary>In pixels of the screen.</summary>
    public PixelSize PictureSize => _size;

    private long _done;
    private double _cardTook;

    /// <summary>
    /// The graphics card has just had a long picture (a large window with a fine stock): the next one waits a little, so that Windows and the
    /// other programs, which draw with the same card, have their turn too.
    /// </summary>
    public bool Rests => _cardTook > LongForCard && Stopwatch.GetElapsedTime(_done).TotalMilliseconds < Math.Min(_cardTook / 2, LongestRest);

    private const double LongForCard = 12, LongestRest = 50; // ms

    private bool _asked;

    // Drawn here first, and copied into the picture of Avalonia when complete: see OnOpenGlRender.
    private int _framebuffer, _colour, _depth;
    private PixelSize _size;

    /// <summary>Only drawings of its own are hit by the mouse in Avalonia, and what OpenGL draws is none.</summary>
    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    /// <summary>
    /// Asks for a new picture; many times before the next one are as good as once. Avalonia draws OpenGL after it has laid out and drawn the
    /// controls: what is changed on them there is seen one picture later, or never while the view keeps turning. So they have their turn before.
    /// </summary>
    public void Draw()
    {
        if (_asked || TopLevel.GetTopLevel(this) is not { } window)
            return; // without a window: when it gets one
        _asked = true;
        window.RequestAnimationFrame(_ =>
        {
            _asked = false;
            Preparing?.Invoke();
            RequestNextFrameRendering();
        });
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _asked = false; // a window that is gone does not answer any more
        Draw();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty)
            Draw();
    }

    protected override void OnOpenGlInit(GlInterface gl)
    {
        GL.LoadBindings(new Bindings(gl));
        Graphics = $"OpenGL {GL.GetString(StringName.Version)}, {GL.GetString(StringName.Renderer)}";
        GraphicsKnown?.Invoke();
    }

    protected override void OnOpenGlDeinit(GlInterface gl)
    {
        GraphicsEnds?.Invoke(false);
        DropPicture();
    }

    protected override void OnOpenGlLost()
    {
        GraphicsEnds?.Invoke(true);
        (_framebuffer, _colour, _depth, _size) = (0, 0, 0, default);
    }

    /// <summary>Called when the window has had time to start and there is still no OpenGL.</summary>
    public void GiveUpWithoutGraphics()
    {
        if (Graphics is not null)
            return;
        Graphics = "";
        GraphicsKnown?.Invoke();
    }

    /// <summary>
    /// The window takes the picture with an OpenGL context of its own, and nothing makes that wait for this one: it may take a picture that the
    /// graphics card has not finished, or that is being drawn over already. So the picture is drawn aside, copied in one piece, and
    /// given away only when the card is done with it.
    /// </summary>
    protected override void OnOpenGlRender(GlInterface gl, int framebuffer)
    {
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var size = new PixelSize(Math.Max(1, (int)(Bounds.Width * scale)), Math.Max(1, (int)(Bounds.Height * scale)));
        long start = Stopwatch.GetTimestamp();
        MakePicture(size);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _framebuffer);
        GL.Viewport(0, 0, size.Width, size.Height);
        Drawing?.Invoke();
        GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, _framebuffer);
        GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, framebuffer);
        GL.BlitFramebuffer(0, 0, size.Width, size.Height, 0, 0, size.Width, size.Height, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Nearest);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer);
        long sent = Stopwatch.GetTimestamp();
        GL.Finish();
        _done = Stopwatch.GetTimestamp();
        _cardTook = Stopwatch.GetElapsedTime(sent, _done).TotalMilliseconds;
        if (GL.GetError() is var error && error != OpenTK.Graphics.OpenGL4.ErrorCode.NoError)
            Log.WriteOnce($"OpenGL error while drawing: {error}");
        Drawn?.Invoke(Stopwatch.GetElapsedTime(start, _done).TotalMilliseconds, _cardTook);
    }

    /// <summary>What the graphics card has and what is free of it, where its driver tells (NVIDIA and AMD); else empty. Only while its OpenGL is current.</summary>
    public string VideoMemory()
    {
        const int total = 0x9048, free = 0x9049; // GL_NVX_gpu_memory_info, in kB
        const int freeForTextures = 0x87FC;      // GL_ATI_meminfo, four numbers in kB
        for (int i = GL.GetInteger(GetPName.NumExtensions) - 1; i >= 0; i--)
        {
            string name = GL.GetString(StringNameIndexed.Extensions, i);
            if (name == "GL_NVX_gpu_memory_info")
                return $", video memory {Log.Megabytes(1024L * GL.GetInteger((GetPName)free))} free of {Log.Megabytes(1024L * GL.GetInteger((GetPName)total))}";
            if (name == "GL_ATI_meminfo")
            {
                int[] numbers = new int[4];
                GL.GetInteger((GetPName)freeForTextures, numbers);
                return $", video memory {Log.Megabytes(1024L * numbers[0])} free";
            }
        }
        return "";
    }

    private void MakePicture(PixelSize size)
    {
        if (_framebuffer != 0 && size == _size)
            return;
        DropPicture();
        _size = size;
        _framebuffer = GL.GenFramebuffer();
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _framebuffer);
        _colour = GL.GenRenderbuffer();
        GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, _colour);
        GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer, RenderbufferStorage.Rgba8, size.Width, size.Height);
        GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, RenderbufferTarget.Renderbuffer, _colour);
        _depth = GL.GenRenderbuffer();
        GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, _depth);
        GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer, RenderbufferStorage.Depth24Stencil8, size.Width, size.Height);
        GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthStencilAttachment, RenderbufferTarget.Renderbuffer, _depth);
        GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, 0);
    }

    private void DropPicture()
    {
        if (_framebuffer == 0)
            return;
        GL.DeleteFramebuffer(_framebuffer);
        GL.DeleteRenderbuffer(_colour);
        GL.DeleteRenderbuffer(_depth);
        (_framebuffer, _colour, _depth, _size) = (0, 0, 0, default);
    }

    private sealed class Bindings(GlInterface gl) : OpenTK.IBindingsContext
    {
        public nint GetProcAddress(string name) => gl.GetProcAddress(name);
    }
}
