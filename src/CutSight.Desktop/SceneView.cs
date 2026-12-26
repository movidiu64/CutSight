using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.OpenGL;
using Avalonia.OpenGL.Controls;
using Avalonia.Rendering;
using CutSight.App.Rendering;
using CutSight.Core.Toolpaths;
using OpenTK.Graphics.OpenGL4;
using Vector3 = OpenTK.Mathematics.Vector3;

namespace CutSight.Desktop;

/// <summary>
/// The 3D view: the same drawing as in the WPF viewer (its folder Rendering), in the OpenGL of Avalonia. What is shown is kept here
/// too, because the drawing is made anew when the graphics card loses it.
/// </summary>
internal sealed class SceneView : OpenGlControlBase, ICustomHitTest
{
    private readonly OrbitCamera _camera = new();
    private ToolpathRenderer _renderer = new();
    private LoadedProgram _program = LoadedProgram.Empty;
    private CutStock? _stock;
    private TimelinePosition? _tool;
    private int _line = -1, _lastLine = -1;
    private bool _fit = true, _moved, _lost; // _moved: turned or shifted by hand since the last fit
    private Point _down, _last;
    private bool _dragged;
    private PointerUpdateKind _button = PointerUpdateKind.Other;

    public SceneView() => (Focusable, ClipToBounds) = (true, true);

    /// <summary>The OpenGL this is drawn with, or null until it is known; empty when there is none.</summary>
    public string? Graphics { get; private set; }

    /// <summary>How long the last picture took, in milliseconds.</summary>
    public double PictureTime { get; private set; }

    public event Action? GraphicsKnown;

    /// <summary>A click on a line of the path: the index of its move among those drawn, and its line in the program.</summary>
    public event Action<int, int>? LinePicked;

    /// <summary>Only drawings of its own are hit by the mouse in Avalonia, and what OpenGL draws is none.</summary>
    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    // ---------------------------------------------------------------- what is shown

    public void Show(LoadedProgram program, bool fit)
    {
        _program = program;
        (_stock, _tool) = (null, null);
        _renderer.ClearSimulation();
        _renderer.SetToolpath(program.Toolpath);
        ShowStock();
        if (_camera.Lathe != program.Toolpath.IsTurning)
        {
            _camera.Lathe = program.Toolpath.IsTurning;
            _camera.SetView(_camera.Lathe ? StandardView.Front : StandardView.Isometric);
        }
        if (fit)
            Fit();
        RequestNextFrameRendering();
    }

    public void Show(CutStock? stock)
    {
        _stock = stock;
        ShowStock();
        RequestNextFrameRendering();
    }

    /// <summary>The tool at a moment of the program; null: the whole path, without a tool.</summary>
    public void Show(TimelinePosition? tool)
    {
        _tool = tool;
        ShowTool();
        RequestNextFrameRendering();
    }

    public void Highlight(int line, int last = -1)
    {
        (_line, _lastLine) = (line, last);
        _renderer.SetHighlight(_program.Toolpath, line, last: last);
        RequestNextFrameRendering();
    }

    public ColourMode Colouring
    {
        get => _renderer.Colouring;
        set
        {
            _renderer.Colouring = value;
            _renderer.SetToolpath(_program.Toolpath);
            ShowTool();
            Highlight(_line, _lastLine);
        }
    }

    public Rgb ToolColour(int tool) => _renderer.ToolColour(tool);

    public void Fit()
    {
        (_fit, _moved) = (true, false);
        RequestNextFrameRendering();
    }

    /// <summary>Until it is moved by hand, the part keeps filling the view when that gets another size, such as in a panel made wider.</summary>
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        _fit |= !_moved;
    }

    public void Turn(StandardView view)
    {
        _camera.SetView(view);
        Fit();
    }

    private void ShowStock()
    {
        _renderer.SetStock(_stock?.Milled);
        _renderer.SetTurned(_stock?.Turned, cutAway: true);
        _renderer.Rest = _stock?.Rest;
    }

    private void ShowTool()
    {
        if (_tool is { } tool)
            _renderer.SetSimulation(_program.Toolpath, tool);
        else
            _renderer.ClearSimulation();
    }

    // ---------------------------------------------------------------- drawing

    protected override void OnOpenGlInit(GlInterface gl)
    {
        GL.LoadBindings(new Bindings(gl));
        Graphics = $"OpenGL {GL.GetString(StringName.Version)}, {GL.GetString(StringName.Renderer)}";
        if (_lost)
        {
            // Nothing of the old drawing is on the graphics card any more.
            var mode = _renderer.Colouring;
            _renderer = new ToolpathRenderer { Colouring = mode };
            _renderer.SetToolpath(_program.Toolpath);
            ShowStock();
            ShowTool();
            _renderer.SetHighlight(_program.Toolpath, _line, last: _lastLine);
            _lost = false;
        }
        GraphicsKnown?.Invoke();
    }

    protected override void OnOpenGlDeinit(GlInterface gl)
    {
        _renderer.Dispose();
        _lost = true;
    }

    protected override void OnOpenGlLost() => _lost = true;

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
        long before = Stopwatch.GetTimestamp();
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        int width = Math.Max(1, (int)(Bounds.Width * scale)), height = Math.Max(1, (int)(Bounds.Height * scale));
        float aspect = (float)width / height;
        if (_fit)
        {
            _fit = false;
            var (min, max) = _renderer.LocalBounds;
            if (_program.Stock is { } stock)
                (min, max) = (Vector3.ComponentMin(min, _renderer.ToLocal(stock.Min)), Vector3.ComponentMax(max, _renderer.ToLocal(stock.Max)));
            _camera.Fit(min, max, aspect);
        }
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer);
        GL.Viewport(0, 0, width, height);
        _renderer.Render(_camera.ViewProjection(aspect), _camera.ViewHeight, -_camera.Forward);
        PictureTime = Stopwatch.GetElapsedTime(before).TotalMilliseconds;
    }

    private sealed class Bindings(GlInterface gl) : OpenTK.IBindingsContext
    {
        public nint GetProcAddress(string name) => gl.GetProcAddress(name);
    }

    // ---------------------------------------------------------------- mouse

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        if (_button != PointerUpdateKind.Other)
            return;
        _down = _last = e.GetPosition(this);
        _button = e.GetCurrentPoint(this).Properties.PointerUpdateKind;
        _dragged = false;
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_button == PointerUpdateKind.Other)
            return;
        var at = e.GetPosition(this);
        var by = at - _last;
        _last = at;
        _dragged |= Math.Abs(at.X - _down.X) + Math.Abs(at.Y - _down.Y) > 3;
        if (!_dragged)
            return;
        if (_button == PointerUpdateKind.LeftButtonPressed && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            _camera.Orbit((float)by.X, (float)by.Y);
        else
            _camera.Pan((float)by.X, (float)by.Y, (float)Bounds.Height);
        _moved = true;
        RequestNextFrameRendering();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        bool click = !_dragged && _button == PointerUpdateKind.LeftButtonPressed;
        _button = PointerUpdateKind.Other;
        if (!click)
            return;
        var at = e.GetPosition(this);
        float width = (float)Bounds.Width, height = (float)Math.Max(1, Bounds.Height);
        if (_renderer.Pick(_camera.ViewProjection(width / height), (float)at.X, (float)at.Y, width, height) is int index)
            LinePicked?.Invoke(_program.Toolpath.LastMoveFor(_renderer.DrawnIndex(index)), _renderer.MoveAt(index).Line);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _button = PointerUpdateKind.Other;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var at = e.GetPosition(this);
        _camera.Zoom(MathF.Pow(1.2f, -(float)e.Delta.Y), (float)(at.X - Bounds.Width / 2), (float)(at.Y - Bounds.Height / 2), (float)Bounds.Height);
        _moved = true;
        RequestNextFrameRendering();
        e.Handled = true;
    }
}
