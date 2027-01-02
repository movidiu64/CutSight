using System.Diagnostics;
using System.IO.Pipes;

namespace CutSight.Core.Bridge;

/// <summary>
/// The viewer's end of the pipe. Accepts one editor at a time and waits for the next one when
/// it disconnects. Events are raised on a thread-pool thread.
/// </summary>
public sealed class BridgeServer : IAsyncDisposable
{
    private const int PipeBufferSize = 1 << 16;

    private readonly string _pipeName;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private StreamWriter? _writer;
    private Task? _loop;
    private volatile bool _connected;

    private volatile bool _disposed;

    public BridgeServer(string pipeName) => _pipeName = pipeName;

    /// <summary>A server on the pipe name of the current Windows session.</summary>
    public static BridgeServer ForCurrentSession()
    {
        using var process = Process.GetCurrentProcess();
        return new BridgeServer(BridgeProtocol.PipeNameForSession(process.SessionId));
    }

    public event Action<BridgeMessage>? MessageReceived;

    public event Action<bool>? ConnectionChanged;

    /// <summary>The pipe could not be created, usually because another CutSight already owns it.</summary>
    public event Action<Exception>? Faulted;

    public bool IsConnected => _connected;

    public string PipeName => _pipeName;

    public void Start() => _loop ??= Task.Run(() => RunAsync(_cts.Token));

    public async Task<bool> SendAsync(BridgeMessage message)
    {
        if (_disposed)
            return false;
        string line = BridgeProtocol.Serialize(message);
        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_writer is null)
                return false;
            await _writer.WriteLineAsync(line).ConfigureAwait(false);
            await _writer.FlushAsync().ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException)
        {
            return false;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>How long to wait before trying again when another viewer has the link.</summary>
    public static TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>How long a message on its way may still take when the link ends.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(1);

    private async Task RunAsync(CancellationToken ct)
    {
        bool faulted = false;
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try
            {
                // Explicit buffers: with size 0, Windows completes a write only when the other side
                // has read it, so a viewer message could block until the editor reads.
                pipe = new NamedPipeServerStream(_pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, PipeBufferSize, PipeBufferSize);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Another viewer has the link: say so once, and try again now and then, so this
                // one connects when the other closes.
                if (!faulted)
                    Raise(() => Faulted?.Invoke(ex));
                faulted = true;
                try
                {
                    await Task.Delay(RetryDelay, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                continue;
            }
            faulted = false;

            await using (pipe.ConfigureAwait(false))
            {
                try
                {
                    await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (IOException)
                {
                    continue;
                }

                using var reader = new StreamReader(pipe, BridgeProtocol.Encoding, false, 1 << 16, leaveOpen: true);
                var writer = new StreamWriter(pipe, BridgeProtocol.Encoding, 1 << 16, leaveOpen: true) { NewLine = "\n" };

                await _writeLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
                _writer = writer;
                _writeLock.Release();
                _connected = true;
                Raise(() => ConnectionChanged?.Invoke(true));

                try
                {
                    while (!ct.IsCancellationRequested)
                    {
                        string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                        if (line is null)
                            break;
                        if (line.Length == 0)
                            continue;
                        var message = BridgeProtocol.Parse(line);
                        if (message is not null)
                            Raise(() => MessageReceived?.Invoke(message));
                    }
                }
                catch (OperationCanceledException)
                {
                }
                catch (IOException)
                {
                }
                finally
                {
                    if (!await _writeLock.WaitAsync(Patience, CancellationToken.None).ConfigureAwait(false))
                    {
                        // The editor does not read, so what is being written never ends by itself; without the pipe it does.
                        await pipe.DisposeAsync().ConfigureAwait(false);
                        await _writeLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
                    }
                    _writer = null;
                    _writeLock.Release();
                    try
                    {
                        await writer.DisposeAsync().ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException)
                    {
                    }
                    _connected = false;
                    Raise(() => ConnectionChanged?.Invoke(false));
                }
            }
        }
    }

    /// <summary>A subscriber that throws must not stop the pipe loop.</summary>
    private static void Raise(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"CutSight bridge subscriber failed: {ex}");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;
        _cts.Cancel();
        if (_loop is not null)
        {
            try
            {
                await _loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
        _cts.Dispose(); // not the lock: a message may still be waiting for it
    }
}
