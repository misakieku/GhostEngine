using Ghost.Graphics.Profiling;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;

namespace Ghost.Graphics.RenderGraphModule;

/// <summary>
/// Provides the runtime services and frame allocators used to execute a compiled render graph.
/// </summary>
/// <remarks>
/// The context is render-thread-only. It contains runtime ownership services and is never retained by the compilation cache.
/// </remarks>
public readonly struct RenderGraphExecutionContext
{
    /// <summary>
    /// Gets the graphics engine that owns pooled command buffers.
    /// </summary>
    public IGraphicsEngine GraphicsEngine
    {
        get;
    }

    /// <summary>
    /// Gets the frame scheduler that receives ended command buffers.
    /// </summary>
    public FrameScheduler FrameScheduler
    {
        get;
    }

    /// <summary>
    /// Gets the current frame's Graphics command allocator.
    /// </summary>
    public ICommandAllocator GraphicsCommandAllocator
    {
        get;
    }

    /// <summary>
    /// Gets the current frame's Compute command allocator.
    /// </summary>
    public ICommandAllocator ComputeCommandAllocator
    {
        get;
    }

    /// <summary>
    /// Optional action invoked on the final Graphics command buffer before it is closed and submitted.
    /// Used for recording epilogue present barriers directly without allocating an isolated command buffer.
    /// </summary>
    public Action<ICommandBuffer>? OnFinalGraphicsCommandBuffer
    {
        get; init;
    }

    /// <summary>
    /// Gets the ring-slot index for the current frame's GPU upload allocations.
    /// </summary>
    public int FrameSlotIndex
    {
        get; init;
    }

    /// <summary>
    /// Gets the total number of in-flight frame slots.
    /// </summary>
    public int FrameSlotCount
    {
        get; init;
    }

    /// <summary>
    /// Optional monotonic logical frame number used to avoid resetting the same slot multiple times within one frame.
    /// </summary>
    public ulong? FrameNumber
    {
        get; init;
    }

    /// <summary>
    /// Optional per-frame GPU timestamp profiler slot for recording RenderGraph pass durations.
    /// </summary>
    internal GpuFrameProfilerSlot? GpuProfiler
    {
        get; init;
    }

    /// <summary>
    /// Creates a render-graph execution context for the current frame.
    /// </summary>
    public RenderGraphExecutionContext(IGraphicsEngine graphicsEngine, FrameScheduler frameScheduler, ICommandAllocator graphicsCommandAllocator, ICommandAllocator computeCommandAllocator)
    {
        ArgumentNullException.ThrowIfNull(graphicsEngine);
        ArgumentNullException.ThrowIfNull(frameScheduler);
        ArgumentNullException.ThrowIfNull(graphicsCommandAllocator);
        ArgumentNullException.ThrowIfNull(computeCommandAllocator);

        GraphicsEngine = graphicsEngine;
        FrameScheduler = frameScheduler;
        GraphicsCommandAllocator = graphicsCommandAllocator;
        ComputeCommandAllocator = computeCommandAllocator;
        FrameSlotCount = 1;
    }
}
