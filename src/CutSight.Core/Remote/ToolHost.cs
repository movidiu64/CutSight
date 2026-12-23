using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace CutSight.Core.Remote;

/// <summary>
/// CutSight.exe --mcp: a server of the Model Context Protocol on the standard input and output of the process, started by an AI
/// program on the same computer. It passes the tools on to the viewer on screen.
/// </summary>
/// <param name="allowed">The user has allowed it in the settings of the viewer.</param>
/// <param name="start">Starts a viewer.</param>
public sealed class ToolHost(RemoteClient viewer, Version version, Func<bool> allowed, Action start)
{
    /// <summary>How long a viewer that has just been started is waited for.</summary>
    public TimeSpan StartTime { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How long one that should be there is waited for: it may be busy with another tool.</summary>
    public TimeSpan ConnectTime { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>Serves until the input ends.</summary>
    public async Task RunAsync(Stream input, Stream output, CancellationToken cancel = default)
    {
        var options = new McpServerOptions
        {
            ServerInfo = new Implementation { Name = "cutsight", Title = "CutSight", Version = version.ToString(3) },
            ServerInstructions = ViewerTools.Instructions,
            Handlers = new McpServerHandlers
            {
                ListToolsHandler = (_, _) => ValueTask.FromResult(new ListToolsResult { Tools = [.. ViewerTools.All] }),
                CallToolHandler = async (request, stop) => Result(await CallAsync(request.Params!, stop).ConfigureAwait(false)),
            },
        };
        await using var transport = new StreamServerTransport(input, output, "cutsight");
        await using var server = McpServer.Create(transport, options);
        await server.RunAsync(cancel).ConfigureAwait(false);
    }

    private async Task<RemoteAnswer> CallAsync(CallToolRequestParams call, CancellationToken cancel)
    {
        if (ViewerTools.All.All(t => t.Name != call.Name))
            throw new McpProtocolException($"Unknown tool: {call.Name}", McpErrorCode.InvalidParams);
        if (!allowed())
            return RemoteAnswer.Fail("CutSight does not take requests from AI programs. The person can allow it in CutSight: Settings, AI programs.");

        var arguments = new JsonObject((call.Arguments ?? new Dictionary<string, JsonElement>()).Select(a => KeyValuePair.Create(a.Key, JsonNode.Parse(a.Value.GetRawText()))));
        var request = new RemoteRequest(call.Name, JsonSerializer.SerializeToElement(arguments));
        if (call.Name == ViewerTools.SettingsHelp) // the same with and without a viewer
            return SettingsHelp.For(request.Text("word")) is { } help ? new RemoteAnswer(help)
                : RemoteAnswer.Fail($"There is no such CUTSIGHT comment. They start with: {SettingsHelp.Words}.");
        if (await viewer.CallAsync(request, ConnectTime, cancel).ConfigureAwait(false) is { } answer)
            return answer;
        if (call.Name != ViewerTools.Open)
            return RemoteAnswer.Fail("CutSight is not open. open_program starts it.");
        start();
        return await viewer.CallAsync(request, StartTime, cancel).ConfigureAwait(false) ?? RemoteAnswer.Fail("CutSight did not start.");
    }

    private static CallToolResult Result(RemoteAnswer answer)
    {
        var content = new List<ContentBlock>();
        if (answer.Picture is { } picture)
            content.Add(ImageContentBlock.FromBytes(picture, "image/png"));
        if (answer.Text.Length > 0)
            content.Add(new TextContentBlock { Text = answer.Text });
        return new CallToolResult { Content = content, IsError = answer.Failed };
    }
}
