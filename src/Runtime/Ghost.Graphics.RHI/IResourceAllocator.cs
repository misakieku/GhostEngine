using Ghost.Core;

namespace Ghost.Graphics.RHI;

[Flags]
public enum ResourceAllocationFlags
{
    Default = 0,
    Suballocation = 1 << 0,
    Committed = 1 << 1,
    NoneZeroed = 1 << 2,
}

public struct CreationOptions
{
    public ResourceAllocationFlags Flags
    {
        get; set;
    }

    public Handle<GPUResource> Heap
    {
        get; set;
    }

    public ulong Offset
    {
        get; set;
    }
}

[Flags]
public enum TextureViewCreationFlags : uint
{
    None = 0,
    CreatePerMipSrv = 1 << 0,
    CreatePerMipRtv = 1 << 1,
    CreatePerSliceSrv = 1 << 2,
    CreatePerSliceRtv = 1 << 3,
}

public ref struct AdditionalTextureDesc
{
    public ReadOnlySpan<TextureFormat> CastableFormat
    {
        get; set;
    }

    public TextureViewCreationFlags ViewCreationFlags
    {
        get; set;
    }
}

public enum HeapType
{
    Default,
    Upload,
    Readback
}

public enum HeapFlags
{
    None,
    Shared,
    AllowOnlyBuffers,
    AllowOnlyTextures,
    AllowOnlyRTAndDS,
    AllowAllBufferAndTexture,
}

public struct AllocationDesc
{
    public ulong Size
    {
        get; set;
    }

    public ulong Alignment
    {
        get; set;
    }

    public HeapType HeapType
    {
        get; set;
    }

    public HeapFlags HeapFlags
    {
        get; set;
    }
}

public readonly struct ResourceSizeInfo
{
    public ulong Size
    {
        get; init;
    }

    public ulong Alignment
    {
        get; init;
    }

    public ulong Offset
    {
        get; init;
    }
}

public interface IResourceAllocator : IDisposable
{
    ResourceSizeInfo GetSizeInfo(ResourceDesc desc);

    /// <summary>
    /// Creates a committed shared texture resource and exports an OS-level shared NT handle for cross-API or cross-process interop.
    /// The caller owns <paramref name="sharedNtHandle"/> and must close it after the consumer has imported and released the texture.
    /// </summary>
    Handle<GPUTexture> CreateSharedTexture(scoped in TextureDesc desc, out nint sharedNtHandle, string? name = null, AdditionalTextureDesc additionalDesc = default);

    /// <summary>
    /// Allocates a block of memory on the GPU
    /// </summary>
    /// <param name="desc">Allocation description</param>
    /// <param name="name">Debug name of the allocation</param>
    /// <returns>An <see cref="Handle{GPUResource}"/> point to the allocated memory</returns>
    Handle<GPUResource> Allocate(scoped in AllocationDesc desc, string? name = null);

    /// <summary>
    /// Creates a texture resource
    /// </summary>
    /// <param name="desc">Texture description</param>
    /// <param name="name">Debug name of the resource</param>
    /// <param name="options">Additional options of the resource allocation</param>
    /// <param name="additionalDesc">Additional texture description for some specific texture types</param>
    /// <returns>An <see cref="Handle{Texture}"/> point to the resource</returns>
    Handle<GPUTexture> CreateTexture(scoped in TextureDesc desc, string? name = null, CreationOptions options = default, AdditionalTextureDesc additionalDesc = default);

    /// <summary>
    /// Creates a buffer resource
    /// </summary>
    /// <param name="desc">Buffer description</param>
    /// <param name="name">Debug name of the resource</param>
    /// <param name="options">Additional options of the resource allocation</param>
    /// <returns>An <see cref="Handle{GraphicsBuffer}"/> point to the resource</returns>
    Handle<GPUBuffer> CreateBuffer(scoped in BufferDesc desc, string? name = null, CreationOptions options = default);

    /// <summary>
    /// Creates a new sampler object using the specified sampler description.
    /// </summary>
    /// <param name="desc">A read-only reference to a <see cref="SamplerDesc"/> structure that defines the properties of the sampler to be created.</param>
    /// <returns>An <see cref="Identifier{Sampler}"/> that uniquely identifies the created sampler object.</returns>
    Identifier<Sampler> CreateSampler(scoped in SamplerDesc desc);

    /// <summary>
    /// Creates a D3D12 reserved (tiled) buffer resource backed by 64 KB tiles without physical memory committed at creation.
    /// </summary>
    Handle<GPUBuffer> CreateReservedBuffer(scoped in BufferDesc desc, string? name = null);

    /// <summary>
    /// Creates a D3D12 reserved (tiled) texture resource backed by 64 KB tiles without physical memory committed at creation.
    /// </summary>
    Handle<GPUTexture> CreateReservedTexture(scoped in TextureDesc desc, out ResourceTilingInfo tilingInfo, string? name = null, AdditionalTextureDesc additionalDesc = default);

    /// <summary>
    /// Creates a sampler feedback MinMip map texture paired with <paramref name="targetTexture"/> and binds its sampler feedback UAV.
    /// </summary>
    Handle<GPUTexture> CreateSamplerFeedbackTexture(Handle<GPUTexture> targetTexture, uint mipRegionWidth, uint mipRegionHeight, string? name = null);
}
