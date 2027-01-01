using System.IO.Pipes;
using CutSight.Core.Bridge;

namespace CutSight.Core.Tests;

public class BridgeProtocolTests
{
    [Fact]
    public void Messages_round_trip()
    {
        BridgeMessage[] messages =
        [
            new HelloMessage("notepad++", 1),
            new DocumentMessage(@"C:\Programe CNC\O1001.nc", "G1 X1\r\n(ț \"quoted\" \\ tab\t)\nM30"),
            new DocumentMessage("large.nc", "", TooLarge: true),
            new CaretMessage(42),
            new SelectionMessage(0, 7),
            new GotoMessage(7),
            new GotoMessage(8, Follow: true),
            new EditMessage(@"C:\NC\O1001.nc", "0\tN10 G0 X+5 (ț\tx)\n12\t\n", 7),
            new EditMessage("a.nc", "0\n", 8, Answer: true),
            new EditedMessage(8),
            new EditedMessage(9, "readonly"),
            new OperationMessage(@"C:\NC\O1001.nc", 3, 80, 0xFF8000, "Operation 1 of 4: T1 Ø10 flat, 1:20", 7),
            new OperationMessage(@"C:\NC\O1001.nc", -1, -1, 0, "", 7),
            new OpenMessage(@"C:\NC\Proiecte ț\Notepad++\O1001.nc"),
        ];

        foreach (var message in messages)
        {
            string line = BridgeProtocol.Serialize(message);
            Assert.DoesNotContain("\n", line);
            Assert.Equal(message, BridgeProtocol.Parse(line));
        }
    }

    [Fact]
    public void Edit_lists_its_lines_in_order()
    {
        var message = EditMessage.For("a.nc", new Dictionary<int, string> { [12] = "G1\tX5", [3] = "N10 G0" }, 7);
        Assert.Equal("3\tN10 G0\n12\tG1\tX5\n", message.Text);
        Assert.Equal(7, message.Revision);
    }

    [Fact]
    public void Diagnostics_round_trip_including_revision_and_empty_list()
    {
        var document = new DocumentMessage("part.nc", "G1", Revision: 9);
        Assert.Equal(document, BridgeProtocol.Parse(BridgeProtocol.Serialize(document)));
        var item = new EditorDiagnostic(3, "warning", "Feed missing · \"F\"\nCheck it");
        var message = new DiagnosticsMessage(document.Path, [item], 9);
        var decoded = Assert.IsType<DiagnosticsMessage>(BridgeProtocol.Parse(BridgeProtocol.Serialize(message)));
        Assert.Equal(document.Path, decoded.Path);
        Assert.Equal(9L, decoded.Revision);
        Assert.Equal(item, Assert.Single(decoded.Items));
        var clear = new DiagnosticsMessage(document.Path, []);
        Assert.Empty(Assert.IsType<DiagnosticsMessage>(BridgeProtocol.Parse(BridgeProtocol.Serialize(clear))).Items);
    }

    [Fact]
    public void Raw_utf8_from_the_editor_is_accepted()
    {
        // The C++ plugin writes non-ASCII characters unescaped.
        var message = BridgeProtocol.Parse("{\"type\":\"document\",\"path\":\"a.nc\",\"text\":\"(Șablon)\"}");
        Assert.Equal(new DocumentMessage("a.nc", "(Șablon)"), message);
    }

    [Theory]
    [InlineData("{\"type\":\"selection\",\"first\":5,\"last\":2}")]
    [InlineData("{\"type\":\"selection\",\"last\":8}")]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    [InlineData("{\"type\":\"future\",\"x\":1}")]
    [InlineData("{\"line\":3}")]
    public void Unknown_or_malformed_lines_are_ignored(string line)
    {
        Assert.Null(BridgeProtocol.Parse(line));
    }
}

/// <summary>By themselves: beside the tests that keep every thread busy, the pipe waits past its time.</summary>
[CollectionDefinition("Bridge", DisableParallelization = true)]
public sealed class BridgeCollection;

[Collection("Bridge")]
public class BridgeServerTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact(Timeout = 30_000)]
    public async Task Editor_sends_document_and_viewer_sends_goto()
    {
        string name = "CutSight.Test." + Guid.NewGuid().ToString("N");
        await using var server = new BridgeServer(name);
        var received = new TaskCompletionSource<DocumentMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        server.MessageReceived += m =>
        {
            if (m is DocumentMessage d) received.TrySetResult(d);
        };
        server.ConnectionChanged += c =>
        {
            if (c) connected.TrySetResult();
        };
        server.Start();

        await using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync((int)Timeout.TotalMilliseconds);
        using var reader = new StreamReader(client, BridgeProtocol.Encoding, false, 4096, leaveOpen: true);
        await using var writer = new StreamWriter(client, BridgeProtocol.Encoding, 4096, leaveOpen: true) { NewLine = "\n", AutoFlush = true };

        await connected.Task.WaitAsync(Timeout);
        var document = new DocumentMessage("O1001.nc", "G0 X0 Y0\nG1 X10 F100");
        await writer.WriteLineAsync(BridgeProtocol.Serialize(document));
        Assert.Equal(document, await received.Task.WaitAsync(Timeout));

        // The viewer must not wait for the editor to read: send first, read afterwards.
        Assert.True(await server.SendAsync(new GotoMessage(12)).WaitAsync(Timeout));
        string? line = await reader.ReadLineAsync().WaitAsync(Timeout);
        Assert.Equal(new GotoMessage(12), BridgeProtocol.Parse(line!));
    }

    [Fact(Timeout = 30_000)]
    public async Task A_second_viewer_takes_the_link_when_the_first_closes()
    {
        string name = "CutSight.Test." + Guid.NewGuid().ToString("N");
        var saved = BridgeServer.RetryDelay;
        BridgeServer.RetryDelay = TimeSpan.FromMilliseconds(200);
        try
        {
            var first = new BridgeServer(name);
            first.Start();
            await using var second = new BridgeServer(name);
            var faulted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            second.Faulted += _ => faulted.TrySetResult();
            second.ConnectionChanged += c =>
            {
                if (c) connected.TrySetResult();
            };
            await Task.Delay(300); // the first one creates its pipe
            second.Start();
            await faulted.Task.WaitAsync(Timeout);

            await first.DisposeAsync();
            await first.DisposeAsync(); // twice is harmless
            await using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            await client.ConnectAsync((int)Timeout.TotalMilliseconds);
            await connected.Task.WaitAsync(Timeout);
        }
        finally
        {
            BridgeServer.RetryDelay = saved;
        }
    }

    [Fact(Timeout = 30_000)]
    public async Task Send_without_an_editor_returns_false()
    {
        await using var server = new BridgeServer("CutSight.Test." + Guid.NewGuid().ToString("N"));
        server.Start();
        Assert.False(await server.SendAsync(new GotoMessage(1)));
    }

    [Fact(Timeout = 30_000)]
    public async Task Viewer_accepts_a_new_editor_after_a_disconnect()
    {
        string name = "CutSight.Test." + Guid.NewGuid().ToString("N");
        await using var server = new BridgeServer(name);
        int connections = 0;
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        server.ConnectionChanged += c =>
        {
            if (c && Interlocked.Increment(ref connections) == 2) second.TrySetResult();
        };
        server.Start();

        await using (var first = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            await first.ConnectAsync((int)Timeout.TotalMilliseconds);
        }

        // On Linux the pipe is a socket, where the next editor may still reach the old one while it goes: then it asks again, as the plugin does.
        for (var end = DateTime.UtcNow + Timeout; !second.Task.IsCompleted; )
        {
            Assert.True(DateTime.UtcNow < end, "the second editor got no link");
            await using var again = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            await again.ConnectAsync((int)Timeout.TotalMilliseconds);
            await Task.WhenAny(second.Task, Task.Delay(1000));
        }
    }

    [Fact]
    public async Task The_link_ends_when_the_editor_does_not_read()
    {
        string name = "CutSight.Test." + Guid.NewGuid().ToString("N");
        var server = new BridgeServer(name);
        var connected = new TaskCompletionSource();
        server.ConnectionChanged += on => { if (on) connected.TrySetResult(); };
        server.Start();
        using var editor = new System.IO.Pipes.NamedPipeClientStream(".", name, System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous);
        await editor.ConnectAsync(5000);
        await connected.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var send = server.SendAsync(new EditMessage("a", new string('x', 4_000_000), 1));
        await server.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(await send.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(await server.SendAsync(new GotoMessage(1)));
    }
}
