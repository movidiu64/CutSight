using CutSight.Core.Export;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;

namespace CutSight.Core.Tests;

/// <summary>Flats of some hundredths with a rounded rim: the rim is near to both levels, and neither may be taken for the other.</summary>
public class StockExportShallowTests
{
    internal static byte[] Written(StockFormat format, int cells, out StockExportResult result, params string[] program)
    {
        var path = Interpreter.Run(string.Join('\n', program));
        var box = path.Settings!.Stock!;
        var file = new MemoryStream();
        result = StockExport.Write(file, format, StockProbe.ForAll(path, MaterialSimulation.RunAll(path, box, cells).Result), "Part", null, default);
        return file.ToArray();
    }

    internal static List<(Vec3 A, Vec3 B, Vec3 C)> Triangles(out StockExportResult result, params string[] program)
    {
        using var from = new BinaryReader(new MemoryStream(Written(StockFormat.Stl, 300, out result, program)));
        from.ReadBytes(80);
        var found = new List<(Vec3, Vec3, Vec3)>(new (Vec3, Vec3, Vec3)[from.ReadUInt32()]);
        for (int k = 0; k < found.Count; k++)
        {
            Place();
            found[k] = (Place(), Place(), Place());
            from.ReadUInt16();
        }
        return found;

        Vec3 Place() => new(from.ReadSingle(), from.ReadSingle(), from.ReadSingle());
    }

    /// <summary>The top of the part over a place.</summary>
    internal static double TopAt(List<(Vec3 A, Vec3 B, Vec3 C)> triangles, double x, double y)
    {
        double top = double.NegativeInfinity;
        foreach (var (a, b, c) in triangles)
        {
            double all = Turn(a, b, c.X, c.Y), one = Turn(b, c, x, y) / all, two = Turn(c, a, x, y) / all, three = 1 - one - two;
            if (Math.Abs(all) > 1e-12 && one >= -1e-9 && two >= -1e-9 && three >= -1e-9)
                top = Math.Max(top, one * a.Z + two * b.Z + three * c.Z);
        }
        return top;

        static double Turn(Vec3 a, Vec3 b, double x, double y) => (b.X - a.X) * (y - a.Y) - (b.Y - a.Y) * (x - a.X);
    }

    private static string[] Flat(double diameter, double radius, double depth) =>
    [
        "(CUTSIGHT STOCK X0 Y0 Z-10 X60 Y50 Z0)", FormattableString.Invariant($"(CUTSIGHT T1 D{diameter} R{radius} FL60)"), "G21 G90 G17", "T1 M6", "S3000 M3",
        "G0 X10 Y15 Z5", FormattableString.Invariant($"G1 Z{-depth:0.###} F200"), "X45", "G0 Z50", "M30",
    ];

    [Theory]
    [InlineData(8, 1, 0.05)]
    [InlineData(6, 0.5, 0.03)]
    [InlineData(10, 1, 0.08)]
    [InlineData(12, 2, 0.04)]
    public void A_shallow_flat_cut_with_a_corner_radius_is_in_the_file(double diameter, double radius, double depth)
    {
        var triangles = Triangles(out _, Flat(diameter, radius, depth));
        double flat = diameter / 2 - radius, rim = flat + Math.Sqrt(2 * radius * depth - depth * depth);
        foreach (double x in new[] { 10.3, 17.7, 28.1, 39.9, 44.6 })
        {
            foreach (double y in new[] { 15.1, 15 - flat + 0.3, 15 + flat - 0.3 })
                Assert.Equal(-depth, TopAt(triangles, x, y), 0.006);
            foreach (double y in new[] { 15 - rim - 0.3, 15 + rim + 0.3 })
                Assert.Equal(0, TopAt(triangles, x, y), 0.006);
        }
    }

    [Fact]
    public void It_is_a_face_of_the_solid_too()
    {
        Written(StockFormat.Step, 300, out var result, Flat(8, 1, 0.05));
        Assert.True(result.Faces > 6);
    }

    [Fact]
    public void What_is_only_nearly_right_is_told_with_triangles_as_well()
    {
        // Rows of a ball mill beside each other all over the top, which are taken as one face.
        string[] rows = [.. Enumerable.Range(0, 88).SelectMany(k => new[] { FormattableString.Invariant($"Y{-10 + 0.8 * k:0.0}"), k % 2 == 0 ? "X75" : "X-15" })];
        string[] program = ["(CUTSIGHT STOCK X0 Y0 Z-10 X60 Y50 Z0)", "(CUTSIGHT T1 D10 BALL FL30)", "G21 G90 G17", "T1 M6", "S3000 M3", "G0 X-15 Y-10 Z5", "G1 Z-0.8 F200", .. rows, "G0 Z50", "M30"];
        Written(StockFormat.Step, 200, out var solid, program);
        string told = Assert.Single(solid.Notes, n => n.English.Contains("only nearly")).English;
        foreach (var format in new[] { StockFormat.Stl, StockFormat.ThreeMf, StockFormat.Obj })
        {
            Written(format, 200, out var mesh, program);
            Assert.Contains(mesh.Notes, n => n.English == told);
        }
    }
}
