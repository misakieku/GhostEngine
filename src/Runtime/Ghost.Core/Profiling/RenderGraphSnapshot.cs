using System.Text.Json.Serialization;

namespace Ghost.Core.Profiling;

public enum RGPassKind : byte
{
    Raster = 0,
    Compute = 1,
    Unsafe = 2,
}

public enum RGResourceKind : byte
{
    Texture = 0,
    Buffer = 1,
}

public enum RGQueueKind : byte
{
    Graphics = 0,
    Compute = 1,
    Copy = 2,
}

public enum RGQueueDecisionKind : byte
{
    AsyncNotRequested = 0,
    IneligiblePassType = 1,
    Culled = 2,
    AsyncComputeSelected = 3,
    NoLegalOverlapWindow = 4,
}

public readonly record struct RenderGraphDescriptor(int Id, string Name);

public readonly record struct RenderGraphSyncBoundarySnapshot
{
    public RGQueueKind SourceQueue { get; init; }
    public RGQueueKind DestinationQueue { get; init; }
    public int[] ProducerCommandBufferIds { get; init; }
    public RGQueueKind[] ProducerQueues { get; init; }
}

public readonly record struct RenderGraphPassSnapshot
{
    public int Index { get; init; }
    public int NativePassIndex { get; init; }
    public string Name { get; init; }
    public RGPassKind Kind { get; init; }
    public bool IsCulled { get; init; }
    public bool AsyncCompute { get; init; }
    public bool AsyncRequested { get; init; }
    public bool AllowAsyncComputeOverlap { get; init; }
    public RGQueueKind? EffectiveQueue { get; init; }
    public RGQueueDecisionKind QueueDecision { get; init; }
    public RenderGraphSyncBoundarySnapshot? SyncBoundaryBefore { get; init; }
    public RenderGraphSyncBoundarySnapshot? SyncBoundaryAfter { get; init; }
    public int[] ResourceReads { get; init; }
    public int[] ResourceWrites { get; init; }
    public int[] ResourceCreates { get; init; }
}

public readonly record struct RenderGraphResourceSnapshot
{
    public int LogicalResourceId { get; init; }
    public ulong BackingResourceHandle { get; init; }
    public string Name { get; init; }
    public RGResourceKind Kind { get; init; }
    public ulong SizeInBytes { get; init; }
    public bool IsImported { get; init; }
    public bool IsExtracted { get; init; }
    public ulong HeapOffset { get; init; }
    public int FirstUsePass { get; init; }
    public int LastUsePass { get; init; }
    public int ScheduledFirstUseIndex { get; init; }
    public int ScheduledLastUseIndex { get; init; }
    public int[] ProducerPasses { get; init; }
    public int[] ConsumerPasses { get; init; }
    public int[] AliasedWithResources { get; init; }
}

public readonly record struct RenderGraphHeapBlockSnapshot
{
    public ulong Offset { get; init; }
    public ulong Size { get; init; }
    public bool IsFree { get; init; }
    public int[] AliasedLogicalResources { get; init; }
}

public sealed class RenderGraphCommandSnapshot
{
    public int InstructionIndex { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Action { get; init; } = string.Empty;
    public RenderGraphCommandSnapshot[]? SubCommands { get; init; }
}

public sealed class RenderGraphSnapshot
{
    public int GraphId { get; init; }
    public string GraphName { get; init; } = string.Empty;
    public ulong FrameIndex { get; init; }
    public long CaptureTimestampUtcTicks { get; init; }
    public ulong GraphHash { get; init; }
    public bool IsCacheHit { get; init; }
    public uint ViewportWidth { get; init; }
    public uint ViewportHeight { get; init; }
    public uint ActualWidth { get; init; }
    public uint ActualHeight { get; init; }
    public ulong TotalHeapSize { get; init; }
    public ulong SizeWithoutAliasing { get; init; }
    public RenderGraphPassSnapshot[] Passes { get; init; } = Array.Empty<RenderGraphPassSnapshot>();
    public RenderGraphResourceSnapshot[] Resources { get; init; } = Array.Empty<RenderGraphResourceSnapshot>();
    public RenderGraphHeapBlockSnapshot[] MemoryBlocks { get; init; } = Array.Empty<RenderGraphHeapBlockSnapshot>();
    public RenderGraphCommandSnapshot[] CommandStream { get; init; } = Array.Empty<RenderGraphCommandSnapshot>();
}

[JsonSerializable(typeof(RenderGraphSnapshot))]
[JsonSourceGenerationOptions(WriteIndented = false)]
public partial class RenderGraphSnapshotJsonContext : JsonSerializerContext
{
}
