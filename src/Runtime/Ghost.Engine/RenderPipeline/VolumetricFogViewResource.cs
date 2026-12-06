using Ghost.Core;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Engine.RenderPipeline;

public sealed class VolumetricFogViewResource : IViewResource<VolumetricFogViewResource, VolumetricFogViewResource.Desc>
{
    public struct Desc
    {
        public uint3 volumeSize;
    }

    private readonly IResourceAllocator _allocator;
    private readonly IResourceDatabase _database;

    public Handle<GPUTexture> History0 { get; private set; }
    public Handle<GPUTexture> History1 { get; private set; }
    public uint3 VolumeSize { get; private set; }
    public int HistoryIndex { get; private set; }
    public bool HasHistory { get; private set; }

    public static VolumetricFogViewResource Create(IResourceAllocator allocator, IResourceDatabase database)
    {
        return new VolumetricFogViewResource(allocator, database);
    }

    private VolumetricFogViewResource(IResourceAllocator allocator, IResourceDatabase database)
    {
        _allocator = allocator;
        _database = database;
    }

    public Handle<GPUTexture> GetReadHistory()
    {
        return HistoryIndex == 0 ? History0 : History1;
    }

    public Handle<GPUTexture> GetWriteHistory()
    {
        return HistoryIndex == 0 ? History1 : History0;
    }

    public void AdvanceFrame()
    {
        HistoryIndex ^= 1;
        HasHistory = true;
    }

    public void EnsureResource(in Desc desc)
    {
        if (desc.volumeSize.x == 0u || desc.volumeSize.y == 0u || desc.volumeSize.z == 0u)
        {
            return;
        }

        if (History0.IsValid && History1.IsValid && VolumeSize.x == desc.volumeSize.x && VolumeSize.y == desc.volumeSize.y && VolumeSize.z == desc.volumeSize.z)
        {
            return;
        }

        Reset();

        VolumeSize = desc.volumeSize;

        var texDesc = new TextureDesc
        {
            Dimension = TextureDimension.Texture3D,
            Width = VolumeSize.x,
            Height = VolumeSize.y,
            Slice = (ushort)VolumeSize.z,
            MipLevels = 1,
            Format = TextureFormat.R16G16B16A16_Float,
            Usage = TextureUsage.ShaderResource | TextureUsage.UnorderedAccess,
        };

        History0 = _allocator.CreateTexture(in texDesc, "VolumetricFogHistory0");
        History1 = _allocator.CreateTexture(in texDesc, "VolumetricFogHistory1");
        HistoryIndex = 0;
        HasHistory = false;
    }

    public void OnResize(uint2 newSize)
    {
        Reset();
    }

    public void Reset()
    {
        if (History0.IsValid)
        {
            _database.ReleaseResource(History0.AsResource());
            History0 = Handle<GPUTexture>.Invalid;
        }

        if (History1.IsValid)
        {
            _database.ReleaseResource(History1.AsResource());
            History1 = Handle<GPUTexture>.Invalid;
        }

        VolumeSize = default;
        HistoryIndex = 0;
        HasHistory = false;
    }

    public void Dispose()
    {
        Reset();
    }
}
