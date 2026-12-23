using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CutSight.Core.Remote;

/// <summary>What the viewer answers to a tool.</summary>
/// <param name="Text">For the program that asked, in English.</param>
/// <param name="Picture">A PNG, or null.</param>
/// <param name="Failed">The tool did nothing; the text says why.</param>
public sealed record RemoteAnswer(string Text, byte[]? Picture = null, bool Failed = false)
{
    public static RemoteAnswer Fail(string reason) => new(reason, Failed: true);
}

/// <summary>A tool that the viewer is asked to run.</summary>
public sealed record RemoteRequest(string Tool, JsonElement Arguments)
{
    /// <summary>A text argument, or null when it is missing or of another kind.</summary>
    public string? Text(string name) => Value(name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    public double? Number(string name) => Value(name) is { ValueKind: JsonValueKind.Number } v && v.TryGetDouble(out double d) && double.IsFinite(d) ? d : null;

    /// <summary>A whole number that fits; one with decimals is rounded.</summary>
    public int? Whole(string name) => Number(name) is double d ? (int)Math.Clamp(Math.Round(d), int.MinValue, int.MaxValue) : null;

    public bool? Flag(string name) => Value(name) is { ValueKind: JsonValueKind.True or JsonValueKind.False } v ? v.GetBoolean() : null;

    private JsonElement? Value(string name) =>
        Arguments.ValueKind == JsonValueKind.Object && Arguments.TryGetProperty(name, out var value) ? value : null;
}

/// <summary>
/// The pipe between the process that an AI program starts (CutSight.exe --mcp) and the viewer on screen: one connection for each
/// tool, a line of JSON each way, UTF-8. See docs/ai-tools.md.
/// </summary>
internal static class RemoteProtocol
{
    public static readonly Encoding Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    public static string Write(RemoteRequest request) =>
        new JsonObject
        {
            ["tool"] = request.Tool,
            ["arguments"] = request.Arguments.ValueKind == JsonValueKind.Object ? JsonObject.Create(request.Arguments) : new JsonObject(),
        }.ToJsonString();

    public static string Write(RemoteAnswer answer)
    {
        var json = new JsonObject { ["text"] = answer.Text };
        if (answer.Picture is { } picture)
            json["picture"] = Convert.ToBase64String(picture);
        if (answer.Failed)
            json["failed"] = true;
        return json.ToJsonString();
    }

    /// <summary>The request in a line, or null when it is none.</summary>
    public static RemoteRequest? ReadRequest(string line)
    {
        try
        {
            using var json = JsonDocument.Parse(line);
            return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("tool", out var tool) && tool.ValueKind == JsonValueKind.String
                ? new RemoteRequest(tool.GetString()!, json.RootElement.TryGetProperty("arguments", out var arguments) ? arguments.Clone() : default)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static RemoteAnswer ReadAnswer(string line)
    {
        try
        {
            using var json = JsonDocument.Parse(line);
            var root = json.RootElement;
            return new RemoteAnswer(root.GetProperty("text").GetString() ?? "",
                root.TryGetProperty("picture", out var picture) ? picture.GetBytesFromBase64() : null,
                root.TryGetProperty("failed", out var failed) && failed.ValueKind == JsonValueKind.True);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return RemoteAnswer.Fail("The answer of CutSight could not be read. Is it the same version?");
        }
    }
}
