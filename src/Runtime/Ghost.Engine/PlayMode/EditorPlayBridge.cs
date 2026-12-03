#if DEBUG || GHOST_EDITOR
using System.IO.Pipes;
using System.Threading.Channels;
using Ghost.Core;

namespace Ghost.Engine.PlayMode;

internal sealed class EditorPlayBridge : IDisposable
{
    private readonly NamedPipeClientStream _pipe;
    private readonly CancellationTokenSource _readCts = new CancellationTokenSource();
    private readonly CancellationTokenSource _writeCts = new CancellationTokenSource();
    private readonly Channel<LogMessage> _logChannel = Channel.CreateUnbounded<LogMessage>(new UnboundedChannelOptions
    {
        SingleReader = true,
        SingleWriter = false,
    });
    private readonly Task _readTask;
    private readonly Task _writeTask;
    private readonly Action _onStopRequested;
    private readonly Action<Guid>? _onAssetReimported;
    private int _disposed;

    public static void ParseCommandLineArgs(string[] args, out string? pipeName)
    {
        pipeName = null;
        if (args == null)
        {
            return;
        }

        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--editor-pipe", StringComparison.Ordinal) && i + 1 < args.Length)
            {
                pipeName = args[++i];
            }
        }
    }

    public static EditorPlayBridge? TryConnect(string pipeName, Action onStopRequested, Action<Guid>? onAssetReimported = null, int connectTimeoutMs = 2000)
    {
        if (string.IsNullOrWhiteSpace(pipeName))
        {
            return null;
        }

        var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            pipe.Connect(connectTimeoutMs);
            return new EditorPlayBridge(pipe, onStopRequested, onAssetReimported);
        }
        catch
        {
            pipe.Dispose();
            return null;
        }
    }

    private EditorPlayBridge(NamedPipeClientStream pipe, Action onStopRequested, Action<Guid>? onAssetReimported)
    {
        _pipe = pipe;
        _onStopRequested = onStopRequested;
        _onAssetReimported = onAssetReimported;

        Logger.Impl.OnLogAdded += HandleLogAdded;
        _writeTask = Task.Run(WriteLoopAsync);
        _readTask = Task.Run(ReadLoopAsync);
    }

    private void HandleLogAdded(LogMessage msg)
    {
        _logChannel.Writer.TryWrite(msg);
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (!_readCts.IsCancellationRequested)
            {
                var msg = await PlayModePipeCodec.TryReadMessageAsync(_pipe, _readCts.Token).ConfigureAwait(false);
                if (msg == null)
                {
                    break;
                }

                switch (msg.Value.Type)
                {
                    case PlayModeMessageType.Stop:
                        _onStopRequested();
                        break;
                    case PlayModeMessageType.AssetReimported:
                        _onAssetReimported?.Invoke(msg.Value.AssetGuid);
                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
    }

    private async Task WriteLoopAsync()
    {
        try
        {
            await PlayModePipeCodec.WriteReadyAsync(_pipe, Environment.ProcessId, _writeCts.Token).ConfigureAwait(false);
            await foreach (var log in _logChannel.Reader.ReadAllAsync(_writeCts.Token).ConfigureAwait(false))
            {
                await PlayModePipeCodec.WriteLogAsync(_pipe, log.Level, log.Message, log.StackTrace, _writeCts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Logger.Impl.OnLogAdded -= HandleLogAdded;
        _logChannel.Writer.TryComplete();

        try
        {
            if (!_writeTask.Wait(250))
            {
                _writeCts.Cancel();
                _writeTask.Wait(50);
            }
        }
        catch
        {
        }

        try
        {
            if (_pipe.IsConnected)
            {
                using var exitCts = new CancellationTokenSource(100);
                PlayModePipeCodec.WriteExitingAsync(_pipe, 0, exitCts.Token).GetAwaiter().GetResult();
            }
        }
        catch
        {
        }

        _readCts.Cancel();
        try
        {
            _readTask.Wait(50);
        }
        catch
        {
        }

        _pipe.Dispose();
        _readCts.Dispose();
        _writeCts.Dispose();
    }
}
#endif
