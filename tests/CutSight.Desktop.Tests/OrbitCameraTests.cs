using CutSight.Desktop.Rendering;
using OpenTK.Mathematics;

namespace CutSight.Desktop.Tests;

/// <summary>How the view turns with the mouse.</summary>
public class OrbitCameraTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void It_goes_over_the_top_all_the_way_round(bool lathe)
    {
        var camera = new OrbitCamera { Lathe = lathe };
        var (forward, up, before) = (camera.Forward, camera.Up, camera.Up);
        camera.BeginOrbit();
        const int steps = 200;
        for (int k = 0; k < steps; k++)
        {
            camera.Orbit(0, 100 * 2 * MathF.PI / steps);
            Assert.True(Vector3.Dot(camera.Up, before) > 0.99f, $"it jumps in step {k}");
            Assert.True(MathF.Abs(Vector3.Dot(camera.Up, camera.Forward)) < 1e-5f && (Vector3.Cross(camera.Right, camera.Forward) - camera.Up).Length < 1e-5f);
            before = camera.Up;
        }
        Assert.True((camera.Forward - forward).Length < 1e-3f && (camera.Up - up).Length < 1e-3f);
    }

    [Fact]
    public void What_it_turns_about_stays_where_it_is()
    {
        var camera = new OrbitCamera { Target = new(10, 20, 30) };
        var middle = new Vector3(40, 15, -20);
        var before = Vector3.TransformPosition(middle, camera.View);
        camera.BeginOrbit();
        for (int k = 0; k < 50; k++)
            camera.Orbit(7, 11, middle);
        Assert.True((Vector3.TransformPosition(middle, camera.View) - before).Length < 0.01f);
    }

    /// <summary>What is in front follows the mouse to the right, also when the view stands on its head.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(300)]
    public void The_front_follows_the_mouse(float over)
    {
        var camera = new OrbitCamera();
        camera.SetView(StandardView.Front);
        camera.BeginOrbit();
        camera.Orbit(0, over);
        var front = -camera.Forward * 10;
        camera.BeginOrbit();
        float before = Vector3.Dot(front, camera.Right);
        camera.Orbit(10, 0);
        Assert.True(Vector3.Dot(front, camera.Right) > before);
    }
}
