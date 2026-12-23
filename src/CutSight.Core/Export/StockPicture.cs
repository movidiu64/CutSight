using CutSight.Core.Geometry;
using CutSight.Core.Machining;

namespace CutSight.Core.Export;

/// <summary>
/// A direction to look from, without perspective, fitted round a box: turns program coordinates into places on a
/// picture. Yaw is the side the eye is on (0 = +X, −90° = the front), pitch how high above the table; both in radians.
/// </summary>
public sealed class PictureView
{
    private readonly Vec3 _centre;

    public PictureView(double yaw, double pitch, Vec3 min, Vec3 max, int width, int height, double margin = 0.04)
    {
        (Width, Height) = (width, height);
        ToEye = new Vec3(Math.Cos(pitch) * Math.Cos(yaw), Math.Cos(pitch) * Math.Sin(yaw), Math.Sin(pitch));
        Right = new Vec3(-Math.Sin(yaw), Math.Cos(yaw), 0);
        Up = new Vec3(ToEye.Y * Right.Z - ToEye.Z * Right.Y, ToEye.Z * Right.X - ToEye.X * Right.Z, ToEye.X * Right.Y - ToEye.Y * Right.X);
        _centre = (min + max) * 0.5;
        var size = max - min;
        double Span(Vec3 axis) => Math.Abs(axis.X) * size.X + Math.Abs(axis.Y) * size.Y + Math.Abs(axis.Z) * size.Z;
        double room = 1 - 2 * margin;
        Scale = Math.Min(width * room / Math.Max(Span(Right), 1e-6), height * room / Math.Max(Span(Up), 1e-6));
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>Pixels for each mm.</summary>
    public double Scale { get; }

    public Vec3 ToEye { get; }

    public Vec3 Right { get; }

    public Vec3 Up { get; }

    /// <summary>Where a point is on the picture, in pixels from its top left corner, and how near the eye (mm).</summary>
    public (double X, double Y, double Near) Place(Vec3 p)
    {
        var d = p - _centre;
        return (Width / 2.0 + Dot(d, Right) * Scale, Height / 2.0 - Dot(d, Up) * Scale, Dot(d, ToEye));
    }

    private static double Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
}

/// <summary>
/// Draws a stock on paper: lit, on white, with its edges as lines. It is made in memory, not taken from the 3D view,
/// so it is sharp in print whatever the size of the window.
/// </summary>
public static class StockPicture
{
    /// <summary>Each pixel of the picture is the mean of this many across and down.</summary>
    private const int Fine = 2;

    private const int Tile = 160;

    /// <param name="colour">Colour of the surface an operation cut, 0 for the stock as it was.</param>
    public static PdfImage Draw(Heightmap map, PictureView view, Func<int, PdfColour> colour, CancellationToken cancel = default)
    {
        int width = view.Width * Fine, height = view.Height * Fine;
        var near = new float[width * height];
        Array.Fill(near, float.NegativeInfinity);
        var normals = new (float X, float Y, float Z)[width * height];
        var cutBy = new byte[width * height];

        for (int j = -1; j < map.Ny; j += Tile)
        {
            // The surface of a row of tiles is made on several threads and drawn on one.
            int j0 = j;
            var tiles = new StockSurface[(map.Nx + Tile) / Tile];
            Parallel.For(0, tiles.Length, new ParallelOptions { CancellationToken = cancel }, t =>
            {
                int i0 = -1 + t * Tile;
                tiles[t] = StockSurface.Tile(map, i0, j0, Math.Min(i0 + Tile, map.Nx), Math.Min(j0 + Tile, map.Ny));
            });
            foreach (var tile in tiles)
                Fill(tile);
        }

        var pixels = new byte[view.Width * view.Height * 3];
        var light = Unit(view.ToEye + view.Up * 0.55 - view.Right * 0.35);
        var colours = Enumerable.Range(0, 256).Select(colour).ToArray();
        Parallel.For(0, view.Height, y =>
        {
            for (int x = 0; x < view.Width; x++)
            {
                double r = 0, g = 0, b = 0;
                for (int k = 0; k < Fine * Fine; k++)
                {
                    var c = Shade(x * Fine + k % Fine, y * Fine + k / Fine);
                    (r, g, b) = (r + c.R, g + c.G, b + c.B);
                }
                int at = (y * view.Width + x) * 3;
                (pixels[at], pixels[at + 1], pixels[at + 2]) = (Byte(r), Byte(g), Byte(b));
            }
        });
        return new PdfImage(view.Width, view.Height, pixels);

        static byte Byte(double sum) => (byte)Math.Clamp(Math.Round(sum * 255 / (Fine * Fine)), 0, 255);

        PdfColour Shade(int x, int y)
        {
            int at = y * width + x;
            float depth = near[at];
            if (IsEdge(x, y))
                return new PdfColour(0.25, 0.28, 0.33);
            if (float.IsNegativeInfinity(depth))
                return PdfColour.White;
            var n = normals[at];
            double lit = 0.5 + 0.5 * Math.Max(0, n.X * light.X + n.Y * light.Y + n.Z * light.Z);
            var c = colours[cutBy[at]];
            return new PdfColour(c.R * lit, c.G * lit, c.B * lit);
        }

        // A line where the surface steps back or turns sharply.
        bool IsEdge(int x, int y)
        {
            int at = y * width + x;
            float depth = near[at];
            foreach (var (dx, dy) in ((int, int)[])[(1, 0), (0, 1), (-1, 0), (0, -1)])
            {
                int nx = x + dx, ny = y + dy;
                if (nx < 0 || ny < 0 || nx >= width || ny >= height)
                    continue;
                int other = ny * width + nx;
                bool here = !float.IsNegativeInfinity(depth), there = !float.IsNegativeInfinity(near[other]);
                if (here != there)
                    return here; // the outline is on the part's side
                if (!here)
                    continue;
                var (a, b) = (normals[at], normals[other]);
                if (a.X * b.X + a.Y * b.Y + a.Z * b.Z < 0.6f && depth >= near[other])
                    return true;
                // A step: farther back than the surface's own slope explains.
                double facing = Math.Max(0.15, Math.Min(Facing(a), Facing(b)));
                if (depth - near[other] > 4 / (view.Scale * Fine) / facing + 1.5 * map.Cell)
                    return true;
            }
            return false;
        }

        double Facing((float X, float Y, float Z) n) => Math.Abs(n.X * view.ToEye.X + n.Y * view.ToEye.Y + n.Z * view.ToEye.Z);

        void Fill(StockSurface surface)
        {
            var points = surface.Points;
            var placed = new (double X, double Y, double Near)[points.Count];
            for (int i = 0; i < placed.Length; i++)
            {
                var (x, y, depth) = view.Place(new Vec3(points[i].X, points[i].Y, points[i].Z));
                placed[i] = (x * Fine, y * Fine, depth);
            }
            var corners = surface.Triangles;
            for (int t = 0; t + 2 < corners.Count; t += 3)
            {
                int ia = corners[t], ib = corners[t + 1], ic = corners[t + 2];
                var (a, b, c) = (placed[ia], placed[ib], placed[ic]);
                double area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
                if (area >= -1e-12)
                    continue; // turned away (y runs down, so those facing the eye are clockwise)
                int x0 = Math.Max(0, (int)Math.Ceiling(Math.Min(a.X, Math.Min(b.X, c.X)) - 0.5)), x1 = Math.Min(width - 1, (int)Math.Floor(Math.Max(a.X, Math.Max(b.X, c.X)) - 0.5));
                int y0 = Math.Max(0, (int)Math.Ceiling(Math.Min(a.Y, Math.Min(b.Y, c.Y)) - 0.5)), y1 = Math.Min(height - 1, (int)Math.Floor(Math.Max(a.Y, Math.Max(b.Y, c.Y)) - 0.5));
                if (x0 > x1 || y0 > y1)
                    continue;
                var (pa, pb, pc) = (points[ia], points[ib], points[ic]);
                for (int y = y0; y <= y1; y++)
                {
                    for (int x = x0; x <= x1; x++)
                    {
                        double px = x + 0.5, py = y + 0.5;
                        double u = ((b.X - px) * (c.Y - py) - (b.Y - py) * (c.X - px)) / area;
                        double v = ((c.X - px) * (a.Y - py) - (c.Y - py) * (a.X - px)) / area;
                        double w = 1 - u - v;
                        if (u < -1e-9 || v < -1e-9 || w < -1e-9)
                            continue;
                        float depth = (float)(u * a.Near + v * b.Near + w * c.Near);
                        int at = y * width + x;
                        if (depth <= near[at])
                            continue;
                        near[at] = depth;
                        var normal = Unit(new Vec3(
                            u * pa.NormalX + v * pb.NormalX + w * pc.NormalX,
                            u * pa.NormalY + v * pb.NormalY + w * pc.NormalY,
                            u * pa.NormalZ + v * pb.NormalZ + w * pc.NormalZ));
                        normals[at] = ((float)normal.X, (float)normal.Y, (float)normal.Z);
                        cutBy[at] = pa.Operation;
                    }
                }
            }
        }
    }

    private static Vec3 Unit(Vec3 v) => v.Length > 1e-12 ? v * (1 / v.Length) : new Vec3(0, 0, 1);
}
