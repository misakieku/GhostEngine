using Ghost.Core;
using Ghost.Core.Graphics;

namespace Ghost.Graphics.RHI;

public readonly struct GraphicsEngineDesc
{
    public string? PipelineLibraryPath { get; init; }
    public ulong? PreferredAdapterLuid { get; init; }
}

public interface IGraphicsEngine : IDisposable
{
    IFence CreateSharedFence(ulong initialValue, out nint sharedNtHandle);

    IRenderDevice Device
    {
        get;
    }

    IPipelineLibrary PipelineLibrary
    {
        get;
    }

    IResourceDatabase ResourceDatabase
    {
        get;
    }

    IResourceAllocator ResourceAllocator
    {
        get;
    }

    /// <summary>
    /// Creates a new command allocator for the specified command buffer space.
    /// </summary>
    /// <param name="type">The space of command buffer for which to create the allocator. The default is CommandBufferType.Graphics.</param>
    /// <returns>An <see cref="ICommandAllocator"/> instance configured for the specified command buffer space.</returns>
    ICommandAllocator CreateCommandAllocator(CommandBufferType type = CommandBufferType.Graphics);

    /// <summary>
    /// Creates a command buffer for recording rendering commands
    /// </summary>
    /// <param name="type">Type of command buffer to create</param>
    /// <returns>A new command buffer instance</returns>
    ICommandBuffer CreateCommandBuffer(CommandBufferType type = CommandBufferType.Graphics);

    /// <summary>
    /// Creates an indirect command signature compatible with the engine root signature.
    /// </summary>
    /// <param name="desc">The indirect argument layout and byte stride.</param>
    /// <param name="pipelineKey">The pipeline key used when the platform requires pipeline-specific signature validation.</param>
    ICommandSignature CreateCommandSignature(scoped in CommandSignatureDesc desc, Key128<PipelineState> pipelineKey);

    /// <summary>
    /// Creates a D3D12 work graph program from compiled DXIL library bytecode.
    /// </summary>
    /// <param name="bytecode">Compiled DXIL library bytecode.</param>
    /// <param name="programName">The name of the work graph defined in HLSL.</param>
    IWorkGraphProgram CreateWorkGraphProgram(ReadOnlySpan<byte> bytecode, string programName);

    /// <summary>
    /// Gets a command buffer from the pool for recording rendering commands.
    /// </summary>
    /// <param name="type">Type of command buffer to get from the pool</param>
    /// <returns>A command buffer instance from the pool</returns>
    ICommandBuffer GetPooledCommandBuffer(CommandBufferType type = CommandBufferType.Graphics);

    /// <summary>
    /// Returns command-buffer ownership to the graphics engine for deferred reuse or disposal.
    /// </summary>
    /// <remarks>
    /// Implementations must discard a command buffer that is still recording instead of making it available for reuse.
    /// </remarks>
    /// <param name="commandBuffer">The command buffer whose ownership is returned.</param>
    void ReturnPooledCommandBuffer(ICommandBuffer commandBuffer);

    /// <summary>
    /// Creates a swap chain for presentation
    /// </summary>
    /// <param name="desc">Swap chain description</param>
    /// <param name="frameBufferCount">Number of frame buffers in the swap chain</param>
    /// <returns>A new swap chain instance</returns>
    ISwapChain CreateSwapChain(SwapChainDesc desc, uint frameBufferCount);

    /// <summary>
    /// Creates a fence for GPU synchronization with an optional initial value.
    /// </summary>
    /// <param name="initialValue">The initial value for the fence</param>
    /// <returns>The created fence instance</returns>
    IFence CreateFence(ulong initialValue = 0);

    /// <summary>
    /// Creates a timestamp query heap for GPU profiling.
    /// </summary>
    /// <param name="count">The number of timestamp query slots to allocate.</param>
    IGpuQueryHeap CreateTimestampQueryHeap(uint count);

    /// <summary>
    /// Begin the current frame.
    /// </summary>
    /// <param name="submittedFrame">Submitted frame value for synchronization</param>
    /// <returns>Result of the begin frame operation</returns>
    void BeginFrame(ulong submittedFrame);

    /// <summary>
    /// End the current frame.
    /// </summary>
    /// <param name="completedFrame">Completed frame value for synchronization</param>
    /// <returns>Result of the end frame operation</returns>
    void EndFrame(ulong completedFrame);
}
