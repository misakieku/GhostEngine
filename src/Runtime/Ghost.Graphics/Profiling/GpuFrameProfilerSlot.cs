using Ghost.Core;
using Ghost.Core.Profiling;
using Ghost.Graphics.RHI;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Ghost.Graphics.Profiling;

/// <summary>
/// Manages per-frame GPU timestamp query heaps, readback buffers, and QPC calibration for <see cref="EngineProfiler"/>.
/// </summary>
internal sealed unsafe class GpuFrameProfilerSlot : IDisposable
{
    public const uint MAX_TIMESTAMPS = 1024u;

    private const int GPU_GRAPHICS_TRACK_ID = -100;
    private const int GPU_COMPUTE_TRACK_ID = -101;

    private readonly struct RecordedGpuPass
    {
        public readonly string Name;
        public readonly CommandQueueType QueueType;
        public readonly uint BeginSlot;
        public readonly uint EndSlot;

        public RecordedGpuPass(string name, CommandQueueType queueType, uint beginSlot, uint endSlot)
        {
            Name = name;
            QueueType = queueType;
            BeginSlot = beginSlot;
            EndSlot = endSlot;
        }
    }

    private struct QueueCalibration
    {
        public ulong frequency;
        public ulong gpuOrigin;
        public ulong cpuOrigin;
        public bool isValid;
    }

    private readonly IResourceDatabase _database;
    private readonly IGpuQueryHeap _queryHeap;
    private readonly List<RecordedGpuPass> _passes = new(128);
    private readonly List<GpuScopeSample> _graphicsSamples = new(128);
    private readonly List<GpuScopeSample> _computeSamples = new(64);

    private Handle<GPUBuffer> _readbackBuffer;
    private QueueCalibration _graphicsCalibration;
    private QueueCalibration _computeCalibration;
    private ulong _frameIndex;
    private uint _nextSlot;
    private bool _hasPendingData;
    private bool _disposed;

    public uint CurrentSlot => _nextSlot;

    public GpuFrameProfilerSlot(IGraphicsEngine graphicsEngine, int slotIndex)
    {
        _database = graphicsEngine.ResourceDatabase;
        _queryHeap = graphicsEngine.CreateTimestampQueryHeap(MAX_TIMESTAMPS);

        var readbackDesc = new BufferDesc
        {
            Size = MAX_TIMESTAMPS * sizeof(ulong),
            Stride = sizeof(ulong),
            Usage = BufferUsage.None,
            HeapType = HeapType.Readback,
        };

        _readbackBuffer = graphicsEngine.ResourceAllocator.CreateBuffer(in readbackDesc, $"GpuProfiler_Readback_{slotIndex}");
    }

    public void BeginFrame(ulong frameIndex)
    {
        _frameIndex = frameIndex;
        _nextSlot = 0;
        _passes.Clear();
        _hasPendingData = false;
        _graphicsCalibration = default;
        _computeCalibration = default;
    }

    public void CancelFrame()
    {
        _nextSlot = 0;
        _passes.Clear();
        _hasPendingData = false;
    }

    public bool TryBeginPass(ICommandBuffer cmd, out uint beginSlot)
    {
        if (_disposed || !_readbackBuffer.IsValid || _nextSlot + 2u > MAX_TIMESTAMPS)
        {
            beginSlot = 0;
            return false;
        }

        beginSlot = _nextSlot;
        _nextSlot += 2u;
        cmd.EndTimestamp(_queryHeap, beginSlot);
        return true;
    }

    public void EndPass(ICommandBuffer cmd, string name, CommandQueueType queueType, uint beginSlot)
    {
        if (_disposed || !_readbackBuffer.IsValid)
        {
            return;
        }

        var endSlot = beginSlot + 1u;
        cmd.EndTimestamp(_queryHeap, endSlot);
        _passes.Add(new RecordedGpuPass(name, queueType, beginSlot, endSlot));
        _hasPendingData = true;
    }

    public void ResolveRange(ICommandBuffer cmd, uint startSlot)
    {
        if (_disposed || !_readbackBuffer.IsValid || _nextSlot <= startSlot)
        {
            return;
        }

        var count = _nextSlot - startSlot;
        cmd.ResolveTimestamps(_queryHeap, startSlot, count, _readbackBuffer, startSlot * sizeof(ulong));
    }

    public void CaptureCalibration(IRenderDevice device)
    {
        _graphicsCalibration = SampleQueueCalibration(device.GraphicsQueue, default);
        _computeCalibration = SampleQueueCalibration(device.ComputeQueue, _graphicsCalibration);
    }

    public void FlushCompletedResults()
    {
        if (_disposed || !_hasPendingData || _passes.Count == 0 || !_readbackBuffer.IsValid)
        {
            _hasPendingData = false;
            _passes.Clear();
            _nextSlot = 0;
            return;
        }

        try
        {
            if (!EngineProfiler.Enabled)
            {
                return;
            }

            var pTimestamps = (ulong*)_database.MapResource(_readbackBuffer.AsResource(), 0, null);
            if (pTimestamps == null)
            {
                return;
            }

            try
            {
                BuildAndSubmitQueueTrack(pTimestamps, CommandQueueType.Graphics, in _graphicsCalibration, GPU_GRAPHICS_TRACK_ID, "GPU Graphics", _graphicsSamples);
                BuildAndSubmitQueueTrack(pTimestamps, CommandQueueType.Compute, in _computeCalibration, GPU_COMPUTE_TRACK_ID, "GPU Compute", _computeSamples);
            }
            finally
            {
                _database.UnmapResource(_readbackBuffer.AsResource(), 0, null);
            }
        }
        finally
        {
            _hasPendingData = false;
            _passes.Clear();
            _nextSlot = 0;
        }
    }

    private void BuildAndSubmitQueueTrack(ulong* pTimestamps, CommandQueueType queueType, in QueueCalibration calibration, int trackId, string trackName, List<GpuScopeSample> samples)
    {
        if (!calibration.isValid || calibration.frequency == 0)
        {
            return;
        }

        samples.Clear();
        var minStartTick = long.MaxValue;
        var maxEndTick = long.MinValue;
        var qpcPerGpuTick = (double)Stopwatch.Frequency / calibration.frequency;

        // Reserve slot 0 for the root GPU.Frame summary bar.
        samples.Add(default);

        for (var i = 0; i < _passes.Count; i++)
        {
            var pass = _passes[i];
            if (pass.QueueType != queueType || pass.EndSlot >= _nextSlot)
            {
                continue;
            }

            var rawStart = pTimestamps[pass.BeginSlot];
            var rawEnd = pTimestamps[pass.EndSlot];
            if (rawStart == 0 && rawEnd == 0)
            {
                continue;
            }

            if (rawEnd < rawStart)
            {
                rawEnd = rawStart;
            }

            var startTick = ConvertGpuTickToQpc(rawStart, in calibration, qpcPerGpuTick);
            var endTick = ConvertGpuTickToQpc(rawEnd, in calibration, qpcPerGpuTick);
            if (endTick < startTick)
            {
                endTick = startTick;
            }

            if (startTick < minStartTick)
            {
                minStartTick = startTick;
            }

            if (endTick > maxEndTick)
            {
                maxEndTick = endTick;
            }

            samples.Add(new GpuScopeSample
            {
                Name = pass.Name,
                StartTick = startTick,
                EndTick = endTick,
                Depth = 1,
            });
        }

        if (samples.Count <= 1 || minStartTick == long.MaxValue)
        {
            samples.Clear();
            return;
        }

        samples[0] = new GpuScopeSample
        {
            Name = "GPU.Frame",
            StartTick = minStartTick,
            EndTick = maxEndTick >= minStartTick ? maxEndTick : minStartTick,
            Depth = 0,
        };

        EngineProfiler.RecordGpuScopes(trackId, trackName, _frameIndex, CollectionsMarshal.AsSpan(samples));
    }

    private static QueueCalibration SampleQueueCalibration(ICommandQueue queue, QueueCalibration fallback)
    {
        var freq = queue.TimestampFrequency;
        if (freq == 0)
        {
            return fallback;
        }

        if (queue.TryGetClockCalibration(out var gpuTick, out var cpuTick))
        {
            return new QueueCalibration
            {
                frequency = freq,
                gpuOrigin = gpuTick,
                cpuOrigin = cpuTick,
                isValid = true,
            };
        }

        return fallback;
    }

    private static long ConvertGpuTickToQpc(ulong gpuTick, in QueueCalibration calibration, double qpcPerGpuTick)
    {
        var deltaGpuTicks = unchecked((long)(gpuTick - calibration.gpuOrigin));
        var deltaQpc = (long)Math.Round(deltaGpuTicks * qpcPerGpuTick);
        return unchecked((long)calibration.cpuOrigin + deltaQpc);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _passes.Clear();
        _graphicsSamples.Clear();
        _computeSamples.Clear();

        if (_readbackBuffer.IsValid)
        {
            _database.ReleaseResource(_readbackBuffer.AsResource());
            _readbackBuffer = Handle<GPUBuffer>.Invalid;
        }

        _queryHeap.Dispose();
    }
}
