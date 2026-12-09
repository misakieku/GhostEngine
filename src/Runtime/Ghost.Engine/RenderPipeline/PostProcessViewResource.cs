using Ghost.Core;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Engine.RenderPipeline;

public sealed class PostProcessViewResource : IViewResource<PostProcessViewResource, PostProcessViewResource.Desc>
{
    public const uint COLOR_GRADING_LUT_SIZE = 32u;

    public struct Desc
    {
        public uint2 renderSize;
    }

    private readonly IResourceAllocator _allocator;
    private readonly IResourceDatabase _database;

    public Handle<GPUTexture> TaaHistory { get; private set; }
    public Handle<GPUTexture> ColorGradingLut { get; private set; }
    public uint2 RenderSize { get; private set; }
    public bool HasTaaHistory { get; set; }
    public ulong LastLutHash { get; set; }
    public bool HasValidLut { get; set; }

    public static PostProcessViewResource Create(IResourceAllocator allocator, IResourceDatabase database)
    {
        return new PostProcessViewResource(allocator, database);
    }

    private PostProcessViewResource(IResourceAllocator allocator, IResourceDatabase database)
    {
        _allocator = allocator;
        _database = database;
    }

    public void EnsureColorGradingLut()
    {
        if (ColorGradingLut.IsValid)
        {
            return;
        }

        var lutDesc = new TextureDesc
        {
            Dimension = TextureDimension.Texture3D,
            Width = COLOR_GRADING_LUT_SIZE,
            Height = COLOR_GRADING_LUT_SIZE,
            Slice = (ushort)COLOR_GRADING_LUT_SIZE,
            MipLevels = 1,
            Format = TextureFormat.R16G16B16A16_Float,
            Usage = TextureUsage.ShaderResource | TextureUsage.UnorderedAccess,
        };

        ColorGradingLut = _allocator.CreateTexture(in lutDesc, "PostProcess_ColorGradingLut3D");
        HasValidLut = false;
        LastLutHash = 0;
    }

    public void EnsureResource(in Desc desc)
    {
        if (desc.renderSize.x == 0u || desc.renderSize.y == 0u)
        {
            return;
        }

        if (RenderSize.x == desc.renderSize.x && RenderSize.y == desc.renderSize.y && TaaHistory.IsValid)
        {
            return;
        }

        if (TaaHistory.IsValid)
        {
            _database.ReleaseResource(TaaHistory.AsResource());
            TaaHistory = Handle<GPUTexture>.Invalid;
        }

        var taaDesc = new TextureDesc
        {
            Dimension = TextureDimension.Texture2D,
            Width = desc.renderSize.x,
            Height = desc.renderSize.y,
            MipLevels = 1,
            Slice = 1,
            Format = TextureFormat.R16G16B16A16_Float,
            Usage = TextureUsage.ShaderResource | TextureUsage.UnorderedAccess,
        };

        TaaHistory = _allocator.CreateTexture(in taaDesc, "PostProcess_TaaHistory");
        RenderSize = desc.renderSize;
        HasTaaHistory = false;
    }

    public void OnResize(uint2 newSize)
    {
        if (TaaHistory.IsValid)
        {
            _database.ReleaseResource(TaaHistory.AsResource());
            TaaHistory = Handle<GPUTexture>.Invalid;
        }

        RenderSize = default;
        HasTaaHistory = false;
    }

    public void Dispose()
    {
        if (TaaHistory.IsValid)
        {
            _database.ReleaseResource(TaaHistory.AsResource());
            TaaHistory = Handle<GPUTexture>.Invalid;
        }

        if (ColorGradingLut.IsValid)
        {
            _database.ReleaseResource(ColorGradingLut.AsResource());
            ColorGradingLut = Handle<GPUTexture>.Invalid;
        }

        RenderSize = default;
        HasTaaHistory = false;
        HasValidLut = false;
        LastLutHash = 0;
    }
}
