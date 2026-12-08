using System.IO.Pipes;
using System.Text;

namespace LiteWebApp.Runner.Host;

/// <summary>
/// Single-instance Named Pipe IPC so multiple Start Menu web apps share one
/// lightweight Runner process and one CoreWebView2Environment (1 Browser/GPU/Network process).
/// </summary>
internal sealed class SingleInstanceIpc : IDisposable
{
    private readonly string _pipeName;
    private readonly Mutex _mutex;
    private readonly CancellationTokenSource _cts = new();

    public bool IsPrimaryInstance { get; }

    private SingleInstanceIpc(string pipeName, Mutex mutex, bool isPrimary)
    {
        _pipeName = pipeName;
        _mutex = mutex;
        IsPrimaryInstance = isPrimary;
    }

    public static SingleInstanceIpc Acquire(bool disableGpuMode)
    {
        var suffix = disableGpuMode ? "NoGpu" : "Default";
        var pipeName = $"LiteWebAppMaker_Runner_Pipe_{suffix}_{Environment.UserName}";
        var mutexName = $@"Local\LiteWebAppMaker_Runner_Mutex_{suffix}_{Environment.UserName}";

        var mutex = new Mutex(initiallyOwned: true, mutexName, out bool createdNew);
        return new SingleInstanceIpc(pipeName, mutex, createdNew);
    }

    public async Task<bool> TrySendLaunchRequestAsync(string payload, int timeoutMs = 2000)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.Out, PipeOptions.Asynchronous);
            await client.ConnectAsync(timeoutMs);
            var bytes = Encoding.UTF8.GetBytes(payload + "\n");
            await client.WriteAsync(bytes);
            await client.FlushAsync();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void StartListening(Action<string> onMessageReceived)
    {
        _ = Task.Run(async () =>
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(
                        _pipeName,
                        PipeDirection.In,
                        NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);

                    await server.WaitForConnectionAsync(_cts.Token);
                    using var reader = new StreamReader(server, Encoding.UTF8);
                    var line = await reader.ReadLineAsync(_cts.Token);
                    if (!string.IsNullOrWhiteSpace(line))
                    {
                        onMessageReceived(line.Trim());
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    await Task.Delay(100);
                }
            }
        });
    }

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
        if (IsPrimaryInstance)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch
            {
                // Ignore if already released on another thread
            }
        }
        _mutex.Dispose();
    }
}
