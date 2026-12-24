using System.Text;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Parts;

namespace CutSight.Core.Tests;

public class PartComparisonTests
{
    // A 40 × 40 plate with its top at Z-5 and a 20 × 20 boss on it up to Z0.
    private static readonly (Vec3, Vec3, Vec3)[] Part =
    [
        (new(0, 0, -5), new(40, 0, -5), new(40, 40, -5)),
        (new(0, 0, -5), new(40, 40, -5), new(0, 40, -5)),
        (new(10, 10, 0), new(30, 10, 0), new(30, 30, 0)),
        (new(10, 10, 0), new(30, 30, 0), new(10, 30, 0)),
        (new(10, 10, 0), new(10, 10, -5), new(30, 10, -5)), // a wall: adds nothing from above
    ];

    private static string Ascii()
    {
        var sb = new StringBuilder("solid part\n");
        foreach (var (a, b, c) in Part)
        {
            sb.Append("facet normal 0 0 1\n outer loop\n");
            foreach (var v in new[] { a, b, c })
                sb.Append(System.FormattableString.Invariant($"  vertex {v.X} {v.Y} {v.Z}\n"));
            sb.Append(" endloop\nendfacet\n");
        }
        return sb.Append("endsolid part\n").ToString();
    }

    private static byte[] Binary()
    {
        var bytes = new List<byte>(new byte[80]);
        bytes.AddRange(BitConverter.GetBytes((uint)Part.Length));
        foreach (var (a, b, c) in Part)
        {
            foreach (var v in new[] { new Vec3(0, 0, 1), a, b, c })
            {
                bytes.AddRange(BitConverter.GetBytes((float)v.X));
                bytes.AddRange(BitConverter.GetBytes((float)v.Y));
                bytes.AddRange(BitConverter.GetBytes((float)v.Z));
            }
            bytes.AddRange(new byte[2]);
        }
        return bytes.ToArray();
    }

    [Fact]
    public void Reads_ascii_and_binary_alike()
    {
        var ascii = StlMesh.Read(Encoding.ASCII.GetBytes(Ascii()));
        var binary = StlMesh.Read(Binary());
        Assert.Equal(5, ascii.Triangles.Count);
        Assert.Equal(5, binary.Triangles.Count);
        Assert.Equal(new Vec3(0, 0, -5), ascii.Bounds.Min);
        Assert.Equal(new Vec3(40, 40, 0), binary.Bounds.Max);
    }

    [Fact]
    public void Stock_is_compared_with_the_part_from_above()
    {
        var part = StlMesh.Read(Encoding.ASCII.GetBytes(Ascii()));
        // A Ø6 slot at Z-6 along X2: 1 mm into the plate.
        var tp = Interpreter.Run(string.Join("\n", "(T1 D6 FLAT)", "T1 M6", "G0 X2. Y-5. Z5.", "G1 Z-6. F500", "Y45."));
        var stock = new StockBox(new Vec3(0, 0, -10), new Vec3(40, 40, 0));
        var (map, _) = MaterialSimulation.RunAll(tp, stock, 200);
        var top = PartTop.Build(part, map);

        var summary = top.Compare(map, 0.05);
        Assert.Equal(1, summary.DeepestGouge, 2);
        Assert.Equal(5, summary.MostLeft, 2);
        // The boss (a quarter of the area) is in tolerance; the slot (about 6 of 40 mm) is gouged.
        Assert.InRange(summary.InTolerance / (double)summary.Cells, 0.22, 0.28);
        Assert.InRange(summary.Gouged / (double)summary.Cells, 0.10, 0.17);
        Assert.Equal(0, top.Deviation(map, map.Nx / 2, map.Ny / 2), 3);
    }

    [Theory] // The boss of 20 x 20 with a wall that is off to the side: the tolerance counts there too, not the depth of the wall.
    [InlineData(0.04, false)]
    [InlineData(-0.04, false)]
    [InlineData(0.12, true)]
    [InlineData(-0.12, true)]
    public void A_wall_is_off_when_it_is_farther_away_than_the_tolerance(double off, bool told)
    {
        var part = StlMesh.Read(Encoding.ASCII.GetBytes(Ascii()));
        string x = (30 + 3 + off).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var tp = Interpreter.Run(string.Join("\n", "(T1 D6 FLAT)", "T1 M6", $"G0 X{x} Y-5. Z5.", "G1 Z-5. F500", "Y45."));
        var (map, _) = MaterialSimulation.RunAll(tp, new StockBox(new Vec3(28, 12, -10), new Vec3(32, 16, 0)), 201);
        var summary = PartTop.Build(part, map).Compare(map, 0.05);
        Assert.Equal(told && off < 0, summary.Gouged > 0);
        Assert.Equal(told && off > 0, summary.Left > 0);
    }

    [Fact] // On a slope the height is measured as before: its cells do not hide behind their neighbours.
    public void A_slope_is_measured_by_its_height()
    {
        var part = StlMesh.Read(Encoding.ASCII.GetBytes(Slope()));
        var map = new Heightmap(new StockBox(new Vec3(0, 0, -10), new Vec3(10, 10, 5)), 100);
        var top = PartTop.Build(part, map);
        double before = top.Deviation(map, 30, 50);
        top.Allow(0.05);
        Assert.Equal(before, top.Deviation(map, 30, 50), 6);

        static string Slope() => "solid s\n"
            + "facet normal 0 0 1\n outer loop\n vertex 0 0 0\n vertex 10 0 -10\n vertex 10 10 -10\n endloop\nendfacet\n"
            + "facet normal 0 0 1\n outer loop\n vertex 0 0 0\n vertex 10 10 -10\n vertex 0 10 0\n endloop\nendfacet\n"
            + "endsolid s\n";
    }

    [Fact]
    public void Stock_can_be_a_mesh()
    {
        var blank = StlMesh.Read(Encoding.ASCII.GetBytes(Ascii()));
        var stock = StockBox.FromMesh(blank);
        Assert.True(stock.IsValid);
        var map = new Heightmap(stock, 200);
        // The boss stands at Z0, the plate around it at Z-5; the bottom is Z-5, so the plate is no material.
        double? boss = map.HeightAt(20, 20);
        Assert.NotNull(boss);
        Assert.Equal(0, boss!.Value, 3);
        int outside = 0;
        for (int j = 0; j < map.Ny; j++)
            for (int i = 0; i < map.Nx; i++)
                if (map.IsOutside(i, j)) outside++;
        Assert.InRange(outside / (double)(map.Nx * map.Ny), 0.70, 0.80);
    }
}
