using Ghost.Core;
using Ghost.Graphics.RHI;
using System.Diagnostics;

namespace Ghost.UnitTest.MockingEnvironment;

public enum QueueOpType
{
    Signal,
    Submit,
    Wait
}

public readonly struct RecordedQueueOp
{
    public CommandQueueType QueueType { get; }
    public QueueOpType OpType { get; }
    public ulong Value { get; }
    public bool? CommandBufferWasRecording { get; }
    public int BatchSize { get; }
    public ulong[]? BatchCommandBufferIds { get; }

    public RecordedQueueOp(CommandQueueType queueType, QueueOpType opType, ulong value = 0, bool? commandBufferWasRecording = null, int batchSize = 1, ulong[]? batchCommandBufferIds = null)
    {
        QueueType = queueType;
        OpType = opType;
        Value = value;
        CommandBufferWasRecording = commandBufferWasRecording;
        BatchSize = batchSize;
        BatchCommandBufferIds = batchCommandBufferIds;
    }

    public override string ToString()
    {
        var recordingState = CommandBufferWasRecording.HasValue
            ? $", Recording: {CommandBufferWasRecording.Value}"
            : string.Empty;
        return $"{QueueType}:{OpType}({Value}{recordingState})";
    }
}

internal class MockingCommandQueue : ICommandQueue
{
    private readonly bool _validateCommandBufferState;

#if GHOST_UNITTEST
    public static List<RecordedQueueOp> GlobalRecordedOps { get; } = new();
    public List<(Handle<GPUTexture> texture, TileMappingUpdate[] updates)> RecordedTileMappings { get; } = new();
    public List<(Handle<GPUBuffer> buffer, TileMappingUpdate[] updates)> RecordedBufferTileMappings { get; } = new();
#endif

    public CommandQueueType Type
    {
        get;
    }

    public ulong TimestampFrequency => 10_000_000UL;

    public bool TryGetClockCalibration(out ulong gpuTimestamp, out ulong cpuTimestamp)
    {
        gpuTimestamp = 0;
        cpuTimestamp = 0;
        return true;
    }

    public string Name
    {
        get; set;
    } = "MockCommandQueue";

    public MockingCommandQueue(CommandQueueType type, bool validateCommandBufferState = true)
    {
        Type = type;
        _validateCommandBufferState = validateCommandBufferState;
    }

    public ulong Signal(IFence fence, ulong value)
    {
#if GHOST_UNITTEST
        lock (GlobalRecordedOps)
        {
            GlobalRecordedOps.Add(new RecordedQueueOp(Type, QueueOpType.Signal, value));
        }
#endif
        var mockingFence = fence as MockingFence;
        Debug.Assert(mockingFence != null);

        mockingFence.Signal(value);
        return value;
    }

    public void Submit(ICommandBuffer commandBuffer)
    {
        var wasRecording = commandBuffer.State.IsRecording;
#if GHOST_UNITTEST
        var commandBufferId = commandBuffer is MockingCommandBuffer mockingCommandBuffer
            ? (ulong)mockingCommandBuffer.InstanceId
            : (ulong)commandBuffer.Type;
        lock (GlobalRecordedOps)
        {
            GlobalRecordedOps.Add(new RecordedQueueOp(Type, QueueOpType.Submit, commandBufferId, wasRecording, 1, [commandBufferId]));
        }
#endif
        ValidateCommandBufferState(wasRecording);
    }

    public void Submit(params scoped ReadOnlySpan<ICommandBuffer> commandBuffers)
    {
        if (commandBuffers.IsEmpty)
        {
            return;
        }

        var wasRecording = false;
        var batchIds = new ulong[commandBuffers.Length];
        for (var i = 0; i < commandBuffers.Length; i++)
        {
            wasRecording |= commandBuffers[i].State.IsRecording;
            batchIds[i] = commandBuffers[i] is MockingCommandBuffer mc
                ? (ulong)mc.InstanceId
                : (ulong)commandBuffers[i].Type;
        }
#if GHOST_UNITTEST
        var commandBufferId = batchIds[0];
        lock (GlobalRecordedOps)
        {
            GlobalRecordedOps.Add(new RecordedQueueOp(Type, QueueOpType.Submit, commandBufferId, wasRecording, commandBuffers.Length, batchIds));
        }
#endif
        ValidateCommandBufferState(wasRecording);
    }

    private void ValidateCommandBufferState(bool wasRecording)
    {
        if (_validateCommandBufferState && wasRecording)
        {
            throw new InvalidOperationException("Cannot submit a command buffer while it is recording.");
        }
    }

    public void Wait(IFence fence, ulong value)
    {
#if GHOST_UNITTEST
        lock (GlobalRecordedOps)
        {
            GlobalRecordedOps.Add(new RecordedQueueOp(Type, QueueOpType.Wait, value));
        }
#endif
    }

    public void UpdateTileMappings(Handle<GPUTexture> reservedTexture, ReadOnlySpan<TileMappingUpdate> updates)
    {
#if GHOST_UNITTEST
        RecordedTileMappings.Add((reservedTexture, updates.ToArray()));
#endif
    }

    public void UpdateTileMappings(Handle<GPUBuffer> reservedBuffer, ReadOnlySpan<TileMappingUpdate> updates)
    {
#if GHOST_UNITTEST
        RecordedBufferTileMappings.Add((reservedBuffer, updates.ToArray()));
#endif
    }

    public void Dispose()
    {
    }
}
