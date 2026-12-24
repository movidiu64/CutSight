using System.IO.Pipelines;
using System.Text.Json;
using System.Text.Json.Nodes;
using CutSight.Core.Remote;

namespace CutSight.Core.Tests;

/// <summary>The tools for AI programs: the pipe to the viewer and the protocol in front of it.</summary>
[Collection("Bridge")] // beside the tests that take all processors a pipe may not answer for many seconds
public class RemoteTests
{
    private const int Limit = 30_000;

    private static string NewPipe() => "CutSight.Test." + Guid.NewGuid().ToString("N");

    private static RemoteRequest Request(string tool, string arguments = "{}")
    {
        using var json = JsonDocument.Parse(arguments);
        return new RemoteRequest(tool, json.RootElement.Clone());
    }

    [Fact(Timeout = Limit)]
    public async Task The_viewer_answers_one_tool_after_the_other()
    {
        string pipe = NewPipe();
        var picture = new byte[3_000_000]; // larger than the buffer of the pipe
        Random.Shared.NextBytes(picture);
        await using var server = new RemoteServer(pipe, r => r.Tool switch
        {
            "picture" => Task.FromResult(new RemoteAnswer("", picture)),
            "broken" => throw new InvalidOperationException("no part"),
            _ => Task.FromResult(new RemoteAnswer($"{r.Text("path")} {r.Whole("line")} {r.Flag("stock")} {r.Text("line") ?? "none"}")),
        });
        var client = new RemoteClient(pipe);
        var wait = TimeSpan.FromSeconds(10);

        var answer = await client.CallAsync(Request("a", """{"path":"C:\\ș\\1.nc","line":12,"stock":true}"""), wait);
        Assert.Equal(@"C:\ș\1.nc 12 True none", answer?.Text);
        Assert.Equal(picture, (await client.CallAsync(Request("picture"), wait))?.Picture);
        var failed = await client.CallAsync(Request("broken"), wait);
        Assert.True(failed is { Failed: true } && failed.Text.Contains("no part"));
        Assert.False((await client.CallAsync(Request("a"), wait))?.Failed);
    }

    [Fact(Timeout = Limit)]
    public async Task Without_a_viewer_there_is_no_answer() =>
        Assert.Null(await new RemoteClient(NewPipe()).CallAsync(Request("status"), TimeSpan.FromMilliseconds(100)));

    [Fact]
    public void Every_tool_says_what_it_takes()
    {
        Assert.Equal(ViewerTools.All.Count, ViewerTools.All.Select(t => t.Name).Distinct().Count());
        Assert.All(ViewerTools.All, t =>
        {
            Assert.Equal("object", t.InputSchema.GetProperty("type").GetString());
            Assert.False(t.InputSchema.GetProperty("additionalProperties").GetBoolean());
            Assert.False(string.IsNullOrWhiteSpace(t.Description));
        });
    }

    /// <summary>An AI program at the other end of the standard input and output.</summary>
    private sealed class Asker : IAsyncDisposable
    {
        private readonly Pipe _to = new(), _from = new();
        private readonly StreamReader _reader;
        private readonly Task _run;
        private int _id;

        public Asker(ToolHost host)
        {
            _reader = new StreamReader(_from.Reader.AsStream());
            _run = host.RunAsync(_to.Reader.AsStream(), _from.Writer.AsStream());
        }

        public async Task<JsonNode> AskAsync(string method, string parameters)
        {
            await SendAsync($$"""{"jsonrpc":"2.0","id":{{++_id}},"method":"{{method}}","params":{{parameters}}}""");
            while (true)
            {
                var answer = JsonNode.Parse((await _reader.ReadLineAsync())!)!;
                if ((int?)answer["id"] == _id)
                    return answer;
            }
        }

        public async Task SendAsync(string line) => await _to.Writer.WriteAsync(System.Text.Encoding.UTF8.GetBytes(line + "\n"));

        public async ValueTask DisposeAsync()
        {
            await _to.Writer.CompleteAsync();
            await _run.WaitAsync(TimeSpan.FromSeconds(10)); // it ends with its input
        }
    }

    private static async Task StartAsync(Asker asker)
    {
        var hello = await asker.AskAsync("initialize", """{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1"}}""");
        Assert.Equal("cutsight", (string?)hello["result"]!["serverInfo"]!["name"]);
        await asker.SendAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
    }

    [Fact(Timeout = Limit)]
    public async Task An_AI_program_lists_and_calls_the_tools()
    {
        string pipe = NewPipe();
        await using var viewer = new RemoteServer(pipe, r => Task.FromResult(new RemoteAnswer("line " + r.Whole("line"), [1, 2, 3])));
        await using var asker = new Asker(new ToolHost(new RemoteClient(pipe), new Version(1, 2, 3), () => true, () => Assert.Fail("started")) { ConnectTime = TimeSpan.FromSeconds(10) });
        await StartAsync(asker);

        var tools = await asker.AskAsync("tools/list", "{}");
        Assert.Equal(ViewerTools.All.Select(t => t.Name), tools["result"]!["tools"]!.AsArray().Select(t => (string)t!["name"]!));

        var result = (await asker.AskAsync("tools/call", """{"name":"simulate","arguments":{"line":7}}"""))["result"]!;
        Assert.Equal("image/png", (string?)result["content"]![0]!["mimeType"]);
        Assert.Equal("AQID", (string?)result["content"]![0]!["data"]);
        Assert.Equal("line 7", (string?)result["content"]![1]!["text"]);

        Assert.NotNull((await asker.AskAsync("tools/call", """{"name":"delete_everything","arguments":{}}"""))["error"]);
    }

    [Fact(Timeout = Limit)]
    public async Task The_comments_are_explained_without_a_viewer()
    {
        await using var asker = new Asker(new ToolHost(new RemoteClient(NewPipe()), new Version(1, 0, 0), () => true, () => Assert.Fail("started")));
        await StartAsync(asker);
        var vise = (await asker.AskAsync("tools/call", """{"name":"settings_help","arguments":{"word":"vise"}}"""))["result"]!;
        Assert.Contains("VISE Y Z-12", (string?)vise["content"]![0]!["text"]);
        var none = (await asker.AskAsync("tools/call", """{"name":"settings_help","arguments":{"word":"turret"}}"""))["result"]!;
        Assert.True((bool?)none["isError"]);
        Assert.Contains("STOCK, FIXTURE, VISE", (string?)none["content"]![0]!["text"]);
    }

    [Fact(Timeout = Limit)]
    public async Task Nothing_is_done_until_the_user_allows_it()
    {
        string pipe = NewPipe();
        bool allowed = false;
        RemoteServer? viewer = null;
        int starts = 0;
        var host = new ToolHost(new RemoteClient(pipe), new Version(1, 0, 0), () => allowed, () =>
        {
            starts++;
            viewer = new RemoteServer(pipe, r => Task.FromResult(new RemoteAnswer("opened " + r.Text("path"))));
        }) { ConnectTime = TimeSpan.FromMilliseconds(100) };
        await using (var asker = new Asker(host))
        {
            await StartAsync(asker);
            const string open = """{"name":"open_program","arguments":{"path":"C:\\1.nc"}}""";

            Assert.True((bool?)(await asker.AskAsync("tools/call", open))["result"]!["isError"]);
            Assert.Equal(0, starts);
            allowed = true;
            Assert.True((bool?)(await asker.AskAsync("tools/call", """{"name":"status"}"""))["result"]!["isError"]);
            Assert.Equal(0, starts); // only opening a program starts a viewer
            var opened = (await asker.AskAsync("tools/call", open))["result"]!;
            Assert.Equal(@"opened C:\1.nc", (string?)opened["content"]![0]!["text"]);
            Assert.Equal(1, starts);
        }
        await viewer!.DisposeAsync();
    }
}
