using Ghost.Core;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Engine.RenderPipeline;

/// <summary>
/// Persistent per-view history textures for screen-space lighting passes (GTAO and SSR).
/// </summary>
public sealed class ScreenSpaceLightingViewResource : IViewResource<ScreenSpaceLightingViewResource, ScreenSpaceLightingViewResource.Desc>
{
    public struct Desc
    {
        public uint2 renderSize;
    }

    private readonly IResourceAllocator _allocator;
    private readonly IResourceDatabase _database;

    public Handle<GPUTexture> SsaoHistory { get; private set; }
    public Handle<GPUTexture> SsaoDepthHistory { get; private set; }
    public uint2 RenderSize { get; private set; }
    public bool HasSsaoHistory { get; set; }

    public static ScreenSpaceLightingViewResource Create(IResourceAllocator allocator, IResourceDatabase database)
    {
        return new ScreenSpaceLightingViewResource(allocator, database);
    }

    private ScreenSpaceLightingViewResource(IResourceAllocator allocator, IResourceDatabase database)
    {
        _allocator = allocator;
        _database = database;
    }

    private void ReleaseResources()
    {
        if (SsaoHistory.IsValid)
        {
            _database.ReleaseResource(SsaoHistory.AsResource());
            SsaoHistory = Handle<GPUTexture>.Invalid;
        }

        if (SsaoDepthHistory.IsValid)
        {
            _database.ReleaseResource(SsaoDepthHistory.AsResource());
            SsaoDepthHistory = Handle<GPUTexture>.Invalid;
        }

        RenderSize = default;
        HasSsaoHistory = false;
    }

    public void EnsureResource(in Desc desc)
    {
        if (desc.renderSize.x == 0u || desc.renderSize.y == 0u)
        {
            return;
        }

        if (RenderSize.x == desc.renderSize.x && RenderSize.y == desc.renderSize.y && SsaoHistory.IsValid && SsaoDepthHistory.IsValid)
        {
            return;
        }

        ReleaseResources();

        var ssaoDesc = new TextureDesc
        {
            Dimension = TextureDimension.Texture2D,
            Width = desc.renderSize.x,
            Height = desc.renderSize.y,
            MipLevels = 1,
            Slice = 1,
            Format = TextureFormat.R16G16B16A16_Float,
            Usage = TextureUsage.ShaderResource | TextureUsage.UnorderedAccess,
        };

        var depthDesc = new TextureDesc
        {
            Dimension = TextureDimension.Texture2D,
            Width = desc.renderSize.x,
            Height = desc.renderSize.y,
            MipLevels = 1,
            Slice = 1,
            Format = TextureFormat.R32_Float,
            Usage = TextureUsage.ShaderResource | TextureUsage.UnorderedAccess,
        };

        SsaoHistory = _allocator.CreateTexture(in ssaoDesc, "ScreenSpaceLighting_SsaoHistory");
        SsaoDepthHistory = _allocator.CreateTexture(in depthDesc, "ScreenSpaceLighting_SsaoDepthHistory");
        RenderSize = desc.renderSize;
        HasSsaoHistory = false;
    }

    public void OnResize(uint2 newSize)
    {
        ReleaseResources();
    }

    public void Dispose()
    {
        ReleaseResources();
    }
}
