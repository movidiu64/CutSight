using System.Diagnostics;
using System.IO.Pipes;

namespace CutSight.Core.Remote;

/// <summary>
/// The viewer's end: takes tools one after the other and answers them. Only programs of the same Windows user reach the pipe,
/// and nothing listens on the network.
/// </summary>
public sealed class RemoteServer : IAsyncDisposable
{
    private const int PipeBufferSize = 1 << 16;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    private readonly string _pipeName;
    private readonly Func<RemoteRequest, Task<RemoteAnswer>> _run;
    private readonly CancellationTokenSource _cancel = new();
    private readonly Task _loop;

    /// <param name="run">Runs a tool; called on a thread of the pool.</param>
    public RemoteServer(string pipeName, Func<RemoteRequest, Task<RemoteAnswer>> run)
    {
        (_pipeName, _run) = (pipeName, run);
        _loop = Task.Run(() => RunAsync(_cancel.Token));
    }

    /// <summary>The pipe of the current Windows session. On Linux that of the user: there each terminal is a session, and an AI program is in another than the viewer.</summary>
    public static string PipeName
    {
        get
        {
            if (!OperatingSystem.IsWindows())
                return $"CutSight.Remote.v1.{Environment.UserName}";
            using var process = Process.GetCurrentProcess();
            return $"CutSight.Remote.v1.{process.SessionId}";
        }
    }

    private async Task RunAsync(CancellationToken cancel)
    {
        while (!cancel.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(_pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, PipeBufferSize, PipeBufferSize);
                // The same pipe for all of them, so that there is no moment without one.
                while (true)
                {
                    await pipe.WaitForConnectionAsync(cancel).ConfigureAwait(false);
                    try
                    {
                        await AnswerAsync(pipe, cancel).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is IOException or OperationCanceledException && !cancel.IsCancellationRequested)
                    {
                        // The other side has gone, or it connected and said nothing.
                    }
                    pipe.Disconnect();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                // Another viewer has the pipe: this one takes it when that one closes.
                await Task.Delay(500, cancel).ContinueWith(_ => { }, TaskScheduler.Default).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task AnswerAsync(NamedPipeServerStream pipe, CancellationToken cancel)
    {
        using var reader = new StreamReader(pipe, RemoteProtocol.Encoding, false, PipeBufferSize, leaveOpen: true);
        string? line = await ReadAsync(reader, cancel).ConfigureAwait(false);
        if (line is null)
            return;

        RemoteAnswer answer;
        try
        {
            answer = RemoteProtocol.ReadRequest(line) is { } request
                ? await _run(request).WaitAsync(cancel).ConfigureAwait(false)
                : RemoteAnswer.Fail("The request could not be read.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancel.IsCancellationRequested)
        {
            answer = RemoteAnswer.Fail("CutSight could not do it: " + ex.Message); // a tool that fails does not end the link
        }
        await pipe.WriteAsync(RemoteProtocol.Encoding.GetBytes(RemoteProtocol.Write(answer) + "\n"), cancel).ConfigureAwait(false);
        await pipe.FlushAsync(cancel).ConfigureAwait(false);
        await ReadAsync(reader, cancel).ConfigureAwait(false); // closing the pipe before the other side does would lose what it has not read
    }

    private static async Task<string?> ReadAsync(StreamReader reader, CancellationToken cancel)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        patience.CancelAfter(Patience);
        return await reader.ReadLineAsync(patience.Token).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_cancel.IsCancellationRequested)
            return;
        await _cancel.CancelAsync().ConfigureAwait(false);
        await _loop.ConfigureAwait(false);
    }
}

/// <summary>The other end, in the process that the AI program starts.</summary>
public sealed class RemoteClient(string pipeName)
{
    /// <summary>Runs a tool in the viewer, or returns null when no viewer listens.</summary>
    /// <param name="wait">How long a viewer that is still starting, or busy with another tool, is waited for.</param>
    public async Task<RemoteAnswer?> CallAsync(RemoteRequest request, TimeSpan wait, CancellationToken cancel = default)
    {
        await using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.ConnectAsync(wait, cancel).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
        try
        {
            await pipe.WriteAsync(RemoteProtocol.Encoding.GetBytes(RemoteProtocol.Write(request) + "\n"), cancel).ConfigureAwait(false);
            using var reader = new StreamReader(pipe, RemoteProtocol.Encoding, false, 1 << 16, leaveOpen: true);
            return await reader.ReadLineAsync(cancel).ConfigureAwait(false) is { } line
                ? RemoteProtocol.ReadAnswer(line)
                : RemoteAnswer.Fail("CutSight was closed before it answered.");
        }
        catch (IOException)
        {
            return RemoteAnswer.Fail("CutSight was closed before it answered.");
        }
    }
}
