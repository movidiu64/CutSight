namespace CutSight.Core.Parts;

/// <summary>A model of a part, a stock or a fixture: STL or STEP, by the name of the file. In mm, in program coordinates.</summary>
public static class ModelFile
{
    public static bool IsModel(string? path) => StepFile.IsStep(path) || Path.GetExtension(path)?.ToLowerInvariant() == ".stl";

    /// <summary>A STEP file takes a while the first time: <see cref="StepFile.Load"/>.</summary>
    public static StlMesh Load(string path) => StepFile.IsStep(path) ? StepFile.Load(path).Mesh : StlMesh.Load(path);
}
