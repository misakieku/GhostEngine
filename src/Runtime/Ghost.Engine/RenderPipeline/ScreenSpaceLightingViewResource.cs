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
    public Handle<GPUTexture> PrevHdrColor { get; private set; }
    public Handle<GPUTexture> SsrHistory { get; private set; }
    public Handle<GPUTexture> PrevSsrDepth { get; private set; }
    public Handle<GPUTexture> PrevSsrHZB { get; private set; }
    public uint2 RenderSize { get; private set; }
    public uint2 PrevSsrHzbSize { get; private set; }
    public uint PrevSsrHzbMipCount { get; private set; }
    public bool HasSsaoHistory { get; set; }
    public bool HasPrevHdrColor { get; set; }
    public bool HasSsrHistory { get; set; }
    public bool HasPrevSsrDepth { get; set; }

    public static ScreenSpaceLightingViewResource Create(IResourceAllocator allocator, IResourceDatabase database)
    {
        return new ScreenSpaceLightingViewResource(allocator, database);
    }

    private ScreenSpaceLightingViewResource(IResourceAllocator allocator, IResourceDatabase database)
    {
        _allocator = allocator;
        _database = database;
    }

    private void ReleaseTexture(ref Handle<GPUTexture> handle)
    {
        if (handle.IsValid)
        {
            _database.ReleaseResource(handle.AsResource());
            handle = Handle<GPUTexture>.Invalid;
        }
    }

    private void ReleaseResources()
    {
        var ssao = SsaoHistory;
        ReleaseTexture(ref ssao);
        SsaoHistory = ssao;

        var ssaoDepth = SsaoDepthHistory;
        ReleaseTexture(ref ssaoDepth);
        SsaoDepthHistory = ssaoDepth;

        var prevHdr = PrevHdrColor;
        ReleaseTexture(ref prevHdr);
        PrevHdrColor = prevHdr;

        var ssrHist = SsrHistory;
        ReleaseTexture(ref ssrHist);
        SsrHistory = ssrHist;

        var prevSsrDepth = PrevSsrDepth;
        ReleaseTexture(ref prevSsrDepth);
        PrevSsrDepth = prevSsrDepth;

        var prevSsrHzb = PrevSsrHZB;
        ReleaseTexture(ref prevSsrHzb);
        PrevSsrHZB = prevSsrHzb;

        RenderSize = default;
        PrevSsrHzbSize = default;
        PrevSsrHzbMipCount = 0u;
        HasSsaoHistory = false;
        HasPrevHdrColor = false;
        HasSsrHistory = false;
        HasPrevSsrDepth = false;
    }

    public void EnsureResource(in Desc desc)
    {
        if (desc.renderSize.x == 0u || desc.renderSize.y == 0u)
        {
            return;
        }

        if (RenderSize.x == desc.renderSize.x && RenderSize.y == desc.renderSize.y && SsaoHistory.IsValid && SsaoDepthHistory.IsValid && PrevHdrColor.IsValid && SsrHistory.IsValid)
        {
            return;
        }

        ReleaseResources();

        var colorHdrDesc = new TextureDesc
        {
            Dimension = TextureDimension.Texture2D,
            Width = desc.renderSize.x,
            Height = desc.renderSize.y,
            MipLevels = 1,
            Slice = 1,
            Format = TextureFormat.R16G16B16A16_Float,
            Usage = TextureUsage.ShaderResource | TextureUsage.UnorderedAccess,
        };

        var colorPyramidDesc = new TextureDesc
        {
            Dimension = TextureDimension.Texture2D,
            Width = desc.renderSize.x,
            Height = desc.renderSize.y,
            MipLevels = 5,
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

        SsaoHistory = _allocator.CreateTexture(in colorHdrDesc, "ScreenSpaceLighting_SsaoHistory");
        SsaoDepthHistory = _allocator.CreateTexture(in depthDesc, "ScreenSpaceLighting_SsaoDepthHistory");
        PrevHdrColor = _allocator.CreateTexture(in colorPyramidDesc, "ScreenSpaceLighting_PrevHdrColor");
        SsrHistory = _allocator.CreateTexture(in colorHdrDesc, "ScreenSpaceLighting_SsrHistory");
        RenderSize = desc.renderSize;
        HasSsaoHistory = false;
        HasPrevHdrColor = false;
        HasSsrHistory = false;
        HasPrevSsrDepth = false;
    }

    public void EnsurePrevSsrHzbResource(uint2 renderSize)
    {
        if (renderSize.x == 0u || renderSize.y == 0u)
        {
            return;
        }

        if (RenderSize.x == renderSize.x && RenderSize.y == renderSize.y && PrevSsrDepth.IsValid && PrevSsrHZB.IsValid && PrevSsrHzbMipCount > 0u)
        {
            return;
        }

        var prevSsrDepth = PrevSsrDepth;
        ReleaseTexture(ref prevSsrDepth);
        PrevSsrDepth = prevSsrDepth;

        var prevSsrHzb = PrevSsrHZB;
        ReleaseTexture(ref prevSsrHzb);
        PrevSsrHZB = prevSsrHzb;

        HasPrevSsrDepth = false;

        var depthDesc = new TextureDesc
        {
            Dimension = TextureDimension.Texture2D,
            Width = renderSize.x,
            Height = renderSize.y,
            MipLevels = 1,
            Slice = 1,
            Format = TextureFormat.R32_Float,
            Usage = TextureUsage.ShaderResource | TextureUsage.UnorderedAccess,
        };

        HzbViewResource.ComputeHZBDimensions(renderSize, out var hzbSize, out var hzbMipCount);
        var hzbDesc = new TextureDesc
        {
            Dimension = TextureDimension.Texture2D,
            Width = hzbSize.x,
            Height = hzbSize.y,
            MipLevels = (ushort)hzbMipCount,
            Slice = 1,
            Format = TextureFormat.R32G32_Float,
            Usage = TextureUsage.ShaderResource | TextureUsage.UnorderedAccess,
        };

        PrevSsrDepth = _allocator.CreateTexture(in depthDesc, "ScreenSpaceLighting_PrevSsrDepth");
        PrevSsrHZB = _allocator.CreateTexture(in hzbDesc, "ScreenSpaceLighting_PrevSsrHZB");
        PrevSsrHzbSize = hzbSize;
        PrevSsrHzbMipCount = hzbMipCount;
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
