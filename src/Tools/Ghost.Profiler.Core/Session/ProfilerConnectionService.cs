using Ghost.Core;
using Ghost.Core.Profiling;
using System.Buffers.Binary;
using System.IO.Pipes;

namespace Ghost.Profiler.Core;

public enum ProfilerConnectionState
{
    Stopped = 0,
    Listening = 1,
    Connected = 2,
}

public sealed class ProfilerConnectionService : IDisposable
{
    private readonly ProfilerTraceSession _session;
    private readonly Lock _writeLock = new();
    private CancellationTokenSource? _cts;
    private Thread? _listenerThread;
    private NamedPipeServerStream? _activeServer;
    private volatile bool _paused;

    public string PipeName { get; private set; } = ProfilerBinaryFormat.DEFAULT_PIPE_NAME;
    public ProfilerConnectionState State { get; private set; } = ProfilerConnectionState.Stopped;
    public bool IsConnected => State == ProfilerConnectionState.Connected;

    public bool Paused
    {
        get => _paused;
        set => _paused = value;
    }

    public event Action<ProfilerConnectionState>? StateChanged;
    public event Action? SessionUpdated;
    public event Action? RenderGraphRegistryUpdated;
    public event Action<RenderGraphSnapshot>? RenderGraphCaptured;

    public ProfilerConnectionService(ProfilerTraceSession session)
    {
        _session = session;
    }

    public Result RequestRenderGraphCapture(int targetGraphId = -1)
    {
        lock (_writeLock)
        {
            if (_activeServer == null || !_activeServer.IsConnected)
            {
                return Result.Failure("Profiler is not connected to an engine instance.");
            }

            try
            {
                Span<byte> packet = stackalloc byte[5];
                packet[0] = (byte)ProfilerCommandType.RequestRenderGraphCapture;
                BinaryPrimitives.WriteInt32LittleEndian(packet.Slice(1), targetGraphId);
                _activeServer.Write(packet);
                _activeServer.Flush();
                return Result.Success();
            }
            catch (Exception ex)
            {
                return Result.Failure($"Failed to send RenderGraph capture request: {ex.Message}");
            }
        }
    }

    public void StartListening(string pipeName = ProfilerBinaryFormat.DEFAULT_PIPE_NAME)
    {
        Stop();

        PipeName = string.IsNullOrWhiteSpace(pipeName) ? ProfilerBinaryFormat.DEFAULT_PIPE_NAME : pipeName;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        _listenerThread = new Thread(() => ListenLoop(PipeName, ct))
        {
            IsBackground = true,
            Name = "Ghost.Profiler Pipe Listener",
        };
        _listenerThread.Start();
    }

    public void Stop()
    {
        var cts = _cts;
        var thread = _listenerThread;
        _cts = null;
        _listenerThread = null;

        if (cts != null)
        {
            cts.Cancel();
        }

        thread?.Join(1500);
        cts?.Dispose();
        SetState(ProfilerConnectionState.Stopped);
    }

    public void Dispose()
    {
        Stop();
    }

    private void ListenLoop(string pipeName, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            SetState(ProfilerConnectionState.Listening);

            try
            {
                using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                server.WaitForConnectionAsync(ct).GetAwaiter().GetResult();

                if (ct.IsCancellationRequested)
                {
                    break;
                }

                lock (_writeLock)
                {
                    _activeServer = server;
                }

                SetState(ProfilerConnectionState.Connected);

                _session.IngestStream(
                    server,
                    ct,
                    () => SessionUpdated?.Invoke(),
                    () => !_paused,
                    () => RenderGraphRegistryUpdated?.Invoke(),
                    snapshot => RenderGraphCaptured?.Invoke(snapshot));

                SessionUpdated?.Invoke();
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                if (!ct.IsCancellationRequested)
                {
                    Thread.Sleep(150);
                }
            }
            finally
            {
                lock (_writeLock)
                {
                    _activeServer = null;
                }
            }
        }

        SetState(ProfilerConnectionState.Stopped);
    }

    private void SetState(ProfilerConnectionState state)
    {
        if (State == state)
        {
            return;
        }

        State = state;
        StateChanged?.Invoke(state);
    }
}
