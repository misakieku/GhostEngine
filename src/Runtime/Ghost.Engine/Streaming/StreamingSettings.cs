using Ghost.Core;
using Ghost.Core.Graphics;

namespace Ghost.Engine.Streaming;

/// <summary>
/// Pipeline-independent GPU pool, upload budget, and CPU page-cache settings for asset streaming.
/// </summary>
public class StreamingSettings
{
    public const uint DEFAULT_MESHLET_POOL_SIZE_MB = 512u;
    public const uint DEFAULT_MAX_STREAMING_REQUESTS_PER_FRAME = 16_384u;
    public const int DEFAULT_MAX_STREAMING_PAGES_PER_FRAME = 64;
    public const uint DEFAULT_VIRTUAL_TEXTURE_POOL_SIZE_MB = 1024u;
    public const int DEFAULT_MAX_VIRTUAL_TEXTURE_TILES_PER_FRAME = 64;
    public const int DEFAULT_MAX_VIRTUAL_TEXTURE_RESOLVES_PER_FRAME = 64;
    public const uint DEFAULT_PAGE_CACHE_BUDGET_MB = 128u;

    /// <summary>
    /// Size of the GPU meshlet page pool in megabytes. Default is 512 MB. Acceptable range is 128 MB to 2048 MB.
    /// </summary>
    [InspectorGroup("Meshlet Streaming")]
    [Slider(128, 2048)]
    [Tooltip("Size of the GPU meshlet page pool in megabytes.")]
    public uint MeshletStreamingPoolSizeMB
    {
        get;
        init => field = Math.Clamp(value, 128u, 2048u);
    } = DEFAULT_MESHLET_POOL_SIZE_MB;

    /// <summary>
    /// Maximum number of meshlet page streaming requests emitted by the GPU per frame. Default is 16,384. Acceptable range is 1,024 to 65,536.
    /// </summary>
    [InspectorGroup("Meshlet Streaming")]
    [Min(1024)]
    [Max(65_536)]
    [Tooltip("Maximum meshlet page streaming requests emitted by the GPU per frame.")]
    public virtual uint MaxStreamingRequestsPerFrame
    {
        get;
        init => field = Math.Clamp(value, 1024u, 65_536u);
    } = DEFAULT_MAX_STREAMING_REQUESTS_PER_FRAME;

    /// <summary>
    /// Maximum number of 128 KB meshlet pages uploaded per frame. Default is 64 (8 MB/frame). Acceptable range is 8 to 128.
    /// </summary>
    [InspectorGroup("Meshlet Streaming")]
    [Slider(8, 128)]
    [Tooltip("Maximum 128 KB meshlet pages uploaded per frame.")]
    public virtual int MaxStreamingPagesPerFrame
    {
        get;
        init => field = Math.Clamp(value, 8, 128);
    } = DEFAULT_MAX_STREAMING_PAGES_PER_FRAME;

    /// <summary>
    /// Total memory size in megabytes for the GPU virtual texture physical tile pool (64 KB tiles). Default is 1024 MB. Acceptable range is 64 MB to 4096 MB.
    /// </summary>
    [InspectorGroup("Virtual Texturing")]
    [Slider(64, 4096)]
    [Tooltip("Size of the GPU virtual texture physical tile pool in megabytes.")]
    public uint VirtualTexturePoolSizeMB
    {
        get;
        init => field = Math.Clamp(value, 64u, 4096u);
    } = DEFAULT_VIRTUAL_TEXTURE_POOL_SIZE_MB;

    /// <summary>
    /// Maximum number of 64 KB virtual texture tiles uploaded per frame. Default is 64 (4 MB/frame). Acceptable range is 8 to 128.
    /// </summary>
    [InspectorGroup("Virtual Texturing")]
    [Slider(8, 128)]
    [Tooltip("Maximum 64 KB virtual texture tiles uploaded per frame.")]
    public virtual int MaxVirtualTextureTilesPerFrame
    {
        get;
        init => field = Math.Clamp(value, 8, 128);
    } = DEFAULT_MAX_VIRTUAL_TEXTURE_TILES_PER_FRAME;

    /// <summary>
    /// Maximum number of sampler feedback textures resolved and read back per frame. Default is 64. Acceptable range is 8 to 256.
    /// </summary>
    [InspectorGroup("Virtual Texturing")]
    [Slider(8, 256)]
    [Tooltip("Maximum sampler feedback textures resolved and read back per frame.")]
    public virtual int MaxVirtualTextureResolvesPerFrame
    {
        get;
        init => field = Math.Clamp(value, 8, 256);
    } = DEFAULT_MAX_VIRTUAL_TEXTURE_RESOLVES_PER_FRAME;

    /// <summary>
    /// Maximum system RAM budget in megabytes for the CPU page/tile read cache. Default is 128 MB. Set to 0 to disable caching.
    /// </summary>
    [InspectorGroup("CPU Cache")]
    [Slider(0, 4096)]
    [Tooltip("Maximum system RAM budget in MB for the CPU page/tile read cache (0 disables).")]
    public uint PageCacheBudgetMB
    {
        get;
        init => field = Math.Clamp(value, 0u, 4096u);
    } = DEFAULT_PAGE_CACHE_BUDGET_MB;

    /// <summary>
    /// Total number of 128 KB physical page slots available in the GPU meshlet page pool.
    /// </summary>
    public virtual uint GetPagePoolSlotCount()
    {
        return MeshletStreamingPoolSizeMB * 1024u * 1024u / MeshletPageConstants.PAGE_SIZE;
    }

    /// <summary>
    /// Total number of 64 KB physical tile slots available in the virtual texture tile pool.
    /// </summary>
    public virtual uint GetVirtualTextureTilePoolSlotCount()
    {
        return VirtualTexturePoolSizeMB * 1024u * 1024u / VirtualTextureConstants.TILE_SIZE_BYTES;
    }

    /// <summary>
    /// Maximum system RAM budget in bytes for the CPU page/tile read cache.
    /// </summary>
    public long GetPageCacheBudgetBytes()
    {
        return PageCacheBudgetMB * 1024L * 1024L;
    }
}
