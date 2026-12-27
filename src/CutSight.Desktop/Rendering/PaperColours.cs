namespace CutSight.Desktop.Rendering;

/// <summary>
/// The colours of the path are bright, made for a dark background. On a light one the same colours are written stronger and darker,
/// grey ones are turned round: what is quiet on dark is quiet on light too.
/// </summary>
internal static class PaperColours
{
    /// <summary>The background of the 3D view, dark and light.</summary>
    public static readonly Rgb Dark = new(0.118f, 0.133f, 0.165f), Light = new(0.925f, 0.937f, 0.953f);

    /// <summary>The same as <see cref="OnLight"/>, for the graphics card.</summary>
    public const string Shader = """
        vec3 onLight(vec3 c)
        {
            float most = max(c.r, max(c.g, c.b)), least = min(c.r, min(c.g, c.b));
            vec3 strong = c - 0.7 * least;
            float light = dot(strong, vec3(0.2126, 0.7152, 0.0722));
            strong *= min(1.0, 0.45 / max(light, 0.001));
            vec3 turned = clamp(1.35 - 1.3 * c, 0.0, 1.0);
            return mix(turned, strong, smoothstep(0.15, 0.3, (most - least) / max(most, 0.001)));
        }
        """;

    public static Rgb OnLight(Rgb c)
    {
        float most = Math.Max(c.R, Math.Max(c.G, c.B)), least = Math.Min(c.R, Math.Min(c.G, c.B));
        float r = c.R - 0.7f * least, g = c.G - 0.7f * least, b = c.B - 0.7f * least;
        float k = Math.Min(1, 0.45f / Math.Max(0.2126f * r + 0.7152f * g + 0.0722f * b, 0.001f));
        float t = Math.Clamp(((most - least) / Math.Max(most, 0.001f) - 0.15f) / 0.15f, 0, 1);
        t = t * t * (3 - 2 * t);
        float Part(float own, float strong) => Math.Clamp(1.35f - 1.3f * own, 0, 1) * (1 - t) + strong * k * t;
        return new Rgb(Part(c.R, r), Part(c.G, g), Part(c.B, b));
    }
}
