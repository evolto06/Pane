using System.IO;
using System.IO.Pipes;

namespace SearchWin.Shell;

/// <summary>
/// Ensures a single browser instance using a named Mutex and NamedPipe channel.
/// Second launches forward their URL argument to the primary instance and exit.
/// </summary>
public sealed class SingleInstanceCoordinator : IDisposable
{
    public const string DefaultChannelName = "SearchWin_SingleInstance_v1";

    private readonly string _channelName;
    private Mutex? _mutex;
    private bool _ownsMutex;
    private CancellationTokenSource? _cts;
    private Task? _listenTask;

    public event Action<string>? MessageReceived;

    public SingleInstanceCoordinator(string channelName = DefaultChannelName)
    {
        _channelName = channelName;
    }

    public bool IsPrimary => _ownsMutex;

    /// <summary>
    /// Tries to become the primary instance. If another instance already owns the mutex,
    /// sends <paramref name="args"/> over the pipe and returns false (caller should exit).
    /// </summary>
    public async Task<bool> TryStartOrRedirectAsync(string[] args, TimeSpan? connectTimeout = null)
    {
        _mutex = new Mutex(initiallyOwned: true, name: $@"Local\{_channelName}_Mutex", out _ownsMutex);
        if (_ownsMutex)
        {
            StartServer();
            return true;
        }

        var payload = ExtractLaunchArgument(args);
        await SendToPrimaryAsync(payload, connectTimeout ?? TimeSpan.FromMilliseconds(1500));
        return false;
    }

    public static string ExtractLaunchArgument(string[] args)
    {
        foreach (var arg in args)
        {
            if (string.IsNullOrWhiteSpace(arg) || arg.StartsWith("--", StringComparison.Ordinal))
                continue;
            return arg.Trim();
        }
        return "--activate";
    }

    private void StartServer()
    {
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _listenTask = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        _channelName,
                        PipeDirection.In,
                        maxNumberOfServerInstances: 4,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);

                    await server.WaitForConnectionAsync(token);
                    using var reader = new StreamReader(server);
                    var line = await reader.ReadLineAsync(token);
                    if (!string.IsNullOrWhiteSpace(line))
                    {
                        MessageReceived?.Invoke(line.Trim());
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    // Keep listening after transient pipe errors.
                }
            }
        }, token);
    }

    private async Task SendToPrimaryAsync(string message, TimeSpan timeout)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", _channelName, PipeDirection.Out, PipeOptions.Asynchronous);
            using var cts = new CancellationTokenSource(timeout);
            await client.ConnectAsync(cts.Token);
            using var writer = new StreamWriter(client) { AutoFlush = true };
            await writer.WriteLineAsync(message);
        }
        catch
        {
            // Primary may be shutting down.
        }
    }

    public void Dispose()
    {
        _cts?.Cancel();
        try { _listenTask?.Wait(200); } catch { }
        _cts?.Dispose();
        if (_ownsMutex)
        {
            try { _mutex?.ReleaseMutex(); } catch { }
        }
        _mutex?.Dispose();
    }
}
