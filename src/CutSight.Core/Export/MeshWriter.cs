using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;
using CutSight.Core.Geometry;
using CutSight.Core.Solids;

namespace CutSight.Core.Export;

/// <summary>Writes triangles as STL, OBJ and 3MF, in millimetres. Only 3MF says so itself.</summary>
public static class MeshWriter
{
    /// <summary>Binary STL.</summary>
    public static void Stl(Stream stream, SolidTriangles mesh)
    {
        using var to = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        // Not "solid" at the beginning: that is how an STL as text begins.
        to.Write(Encoding.ASCII.GetBytes("Stock cut by a program, from CutSight, mm".PadRight(80)));
        to.Write((uint)mesh.Triangles.Count);
        foreach (var (a, b, c) in mesh.Triangles)
        {
            var (p, q, r) = (mesh.Points[a], mesh.Points[b], mesh.Points[c]);
            Put(Vec3.Cross(q - p, r - p).Unit());
            Put(p);
            Put(q);
            Put(r);
            to.Write((ushort)0);
        }

        void Put(Vec3 v)
        {
            to.Write((float)v.X);
            to.Write((float)v.Y);
            to.Write((float)v.Z);
        }
    }

    public static void Obj(TextWriter to, SolidTriangles mesh, string name)
    {
        var i = CultureInfo.InvariantCulture;
        to.NewLine = "\n";
        to.WriteLine("# Stock cut by a program, from CutSight, mm");
        to.WriteLine($"o {string.Concat(name.Select(c => char.IsWhiteSpace(c) || char.IsControl(c) ? '_' : c))}");
        foreach (var p in mesh.Points)
            to.WriteLine(string.Create(i, $"v {p.X:0.######} {p.Y:0.######} {p.Z:0.######}"));
        foreach (var (a, b, c) in mesh.Triangles)
            to.WriteLine(string.Create(i, $"f {a + 1} {b + 1} {c + 1}"));
    }

    /// <summary>3MF core: a ZIP with the model as XML.</summary>
    public static void ThreeMf(Stream stream, SolidTriangles mesh, string name)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
        Add("[Content_Types].xml", to => to.Write("""
            <?xml version="1.0" encoding="UTF-8"?>
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="model" ContentType="application/vnd.ms-package.3dmanufacturing-3dmodel+xml"/></Types>
            """));
        Add("_rels/.rels", to => to.Write("""
            <?xml version="1.0" encoding="UTF-8"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Target="/3D/3dmodel.model" Id="rel0" Type="http://schemas.microsoft.com/3dmanufacturing/2013/01/3dmodel"/></Relationships>
            """));
        Add("3D/3dmodel.model", to =>
        {
            var i = CultureInfo.InvariantCulture;
            string plain = SecurityElement.Escape(string.Concat(name.Where(c => !char.IsControl(c) && !char.IsSurrogate(c))));
            to.WriteLine("""<?xml version="1.0" encoding="UTF-8"?>""");
            to.WriteLine("""<model unit="millimeter" xml:lang="en-US" xmlns="http://schemas.microsoft.com/3dmanufacturing/core/2015/02">""");
            to.WriteLine("""<metadata name="Application">CutSight</metadata>""");
            to.WriteLine($"""<resources><object id="1" type="model" name="{plain}"><mesh><vertices>""");
            foreach (var p in mesh.Points)
                to.WriteLine(string.Create(i, $"""<vertex x="{p.X:0.######}" y="{p.Y:0.######}" z="{p.Z:0.######}"/>"""));
            to.WriteLine("</vertices><triangles>");
            foreach (var (a, b, c) in mesh.Triangles)
                to.WriteLine(string.Create(i, $"""<triangle v1="{a}" v2="{b}" v3="{c}"/>"""));
            to.WriteLine("""</triangles></mesh></object></resources><build><item objectid="1"/></build></model>""");
        });

        void Add(string path, Action<TextWriter> write)
        {
            using var to = new StreamWriter(zip.CreateEntry(path, CompressionLevel.Optimal).Open(), new UTF8Encoding(false)) { NewLine = "\n" };
            write(to);
        }
    }
}
