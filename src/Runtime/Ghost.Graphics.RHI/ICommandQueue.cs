using Ghost.Core;

namespace Ghost.Graphics.RHI;

/// <summary>
/// Command queue interface
/// </summary>
public interface ICommandQueue : IRHIObject
{
    /// <summary>
    /// Type of commands this queue can execute
    /// </summary>
    CommandQueueType Type
    {
        get;
    }

    /// <summary>
    /// Gets the GPU timestamp counter frequency in ticks per second for this queue.
    /// </summary>
    ulong TimestampFrequency
    {
        get;
    }

    /// <summary>
    /// Samples a correlated pair of GPU timestamp and CPU performance-counter ticks for this queue.
    /// </summary>
    bool TryGetClockCalibration(out ulong gpuTimestamp, out ulong cpuTimestamp);

    /// <summary>
    /// Submits a single command buffer for execution
    /// </summary>
    /// <param name="commandBuffer">Command buffer to submit</param>
    void Submit(ICommandBuffer commandBuffer);

    /// <summary>
    /// Submits multiple command buffers for execution
    /// </summary>
    /// <param name="commandBuffers">Command buffers to submit</param>
    void Submit(params ReadOnlySpan<ICommandBuffer> commandBuffers);

    /// <summary>
    /// Signals a fence with the specified Value
    /// </summary>
    /// <remarks>
    /// A native signal failure is unrecoverable because previously submitted GPU work no longer has a provable completion point.
    /// Implementations must terminate the process instead of returning or throwing a recoverable exception.
    /// </remarks>
    /// <param name="fence">Fence to signal</param>
    /// <param name="value">Value to signal</param>
    /// <returns>The fence Value that was signaled</returns>
    ulong Signal(IFence fence, ulong value);

    /// <summary>
    /// Insert a GPU wait on the specified fence and value. The GPU will wait until the fence reaches the specified value before executing any further commands.
    /// </summary>
    /// <remarks>
    /// CPU will return immediately.
    /// </remarks>
    /// <param name="fence">Fence to wait on</param>
    /// <param name="value">Value to wait for</param>
    void Wait(IFence fence, ulong value);

    /// <summary>
    /// Updates virtual-to-physical 64 KB tile mappings for a reserved texture resource on this command queue.
    /// </summary>
    void UpdateTileMappings(Handle<GPUTexture> reservedTexture, ReadOnlySpan<TileMappingUpdate> updates);

    /// <summary>
    /// Updates virtual-to-physical 64 KB tile mappings for a reserved buffer resource on this command queue.
    /// </summary>
    void UpdateTileMappings(Handle<GPUBuffer> reservedBuffer, ReadOnlySpan<TileMappingUpdate> updates);
}