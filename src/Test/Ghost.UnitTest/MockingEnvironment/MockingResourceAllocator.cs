using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Graphics.RHI;

namespace Ghost.UnitTest.MockingEnvironment;

internal class MockingResourceAllocator : IResourceAllocator
{
    private readonly MockingResourceDatabase _database;

    public MockingResourceAllocator(MockingResourceDatabase database)
    {
        _database = database;
    }

    public Handle<GPUResource> Allocate(scoped in AllocationDesc desc, string? name = null)
    {
        // Passing a mock buffer desc for raw allocation representation
        var bufferDesc = new BufferDesc { Size = desc.Size, Usage = BufferUsage.None };
        return _database.AddMockResource(ResourceDesc.Buffer(bufferDesc), name);
    }

    public Handle<GPUBuffer> CreateBuffer(scoped in BufferDesc desc, string? name = null, CreationOptions options = default)
    {
        var handle = _database.AddMockResource(ResourceDesc.Buffer(desc), name);
        return handle.AsBuffer();
    }

    public Identifier<Sampler> CreateSampler(scoped in SamplerDesc desc)
    {
        return _database.AddSampler(in desc, 1);
    }

    public Handle<GPUTexture> CreateTexture(scoped in TextureDesc desc, string? name = null, CreationOptions options = default, AdditionalTextureDesc additionalDesc = default)
    {
        var handle = _database.AddMockResource(ResourceDesc.Texture(desc), name);
        return handle.AsTexture();
    }

    public Handle<GPUTexture> CreateSharedTexture(scoped in TextureDesc desc, out nint sharedNtHandle, string? name = null, AdditionalTextureDesc additionalDesc = default)
    {
        sharedNtHandle = new nint(1);
        var handle = _database.AddMockResource(ResourceDesc.Texture(desc), name);
        return handle.AsTexture();
    }

    public Handle<GPUBuffer> CreateReservedBuffer(scoped in BufferDesc desc, string? name = null)
    {
        var alignedDesc = desc;
        alignedDesc.Size = Math.Max((desc.Size + 65535ul) & ~65535ul, 65536ul);
        var handle = _database.AddMockResource(ResourceDesc.Buffer(alignedDesc), name);
        return handle.AsBuffer();
    }

    public Handle<GPUTexture> CreateReservedTexture(scoped in TextureDesc desc, out ResourceTilingInfo tilingInfo, string? name = null, AdditionalTextureDesc additionalDesc = default)
    {
        var tileW = desc.Format is TextureFormat.BC1_UNorm or TextureFormat.BC1_UNorm_SRGB or TextureFormat.BC4_UNorm or TextureFormat.BC4_SNorm ? 512u : 256u;
        var tileH = 256u;
        var mipCount = desc.MipLevels == 0 ? (uint)(1 + Math.Floor(Math.Log2(Math.Max(desc.Width, desc.Height)))) : desc.MipLevels;
        var arraySize = desc.Dimension == TextureDimension.Texture2DArray ? Math.Max(1u, desc.Slice) : 1u;
        var tilings = new SubresourceTiling[mipCount * arraySize];
        var standardMips = 0u;
        for (var m = 0u; m < mipCount; m++)
        {
            var mw = Math.Max(1u, desc.Width >> (int)m);
            var mh = Math.Max(1u, desc.Height >> (int)m);
            if (mw >= tileW && mh >= tileH)
            {
                standardMips++;
            }
            else
            {
                break;
            }
        }

        var totalTiles = 0u;
        for (var s = 0u; s < arraySize; s++)
        {
            for (var m = 0u; m < standardMips; m++)
            {
                var mw = Math.Max(1u, desc.Width >> (int)m);
                var mh = Math.Max(1u, desc.Height >> (int)m);
                var tw = (mw + tileW - 1u) / tileW;
                var th = (mh + tileH - 1u) / tileH;
                tilings[s * mipCount + m] = new SubresourceTiling
                {
                    WidthInTiles = tw,
                    HeightInTiles = th,
                    DepthInTiles = 1,
                    StartTileIndexInOverallResource = totalTiles,
                };
                totalTiles += tw * th;
            }

            var packedMips = mipCount - standardMips;
            var packedStart = totalTiles;
            var packedTiles = packedMips > 0 ? 1u : 0u;
            for (var m = standardMips; m < mipCount; m++)
            {
                tilings[s * mipCount + m] = new SubresourceTiling
                {
                    WidthInTiles = 0,
                    HeightInTiles = 0,
                    DepthInTiles = 0,
                    StartTileIndexInOverallResource = packedStart,
                };
            }
            totalTiles += packedTiles;
        }

        tilingInfo = new ResourceTilingInfo
        {
            TotalTileCount = totalTiles,
            StandardMipCount = standardMips,
            PackedMipCount = mipCount - standardMips,
            PackedTileCount = mipCount > standardMips ? 1u : 0u,
            StartTileIndexForPackedMips = totalTiles > 0 && mipCount > standardMips ? totalTiles - 1u : 0u,
            TileWidthInTexels = tileW,
            TileHeightInTexels = tileH,
            TileDepthInTexels = 1u,
            SubresourceTilings = tilings,
        };

        var handle = _database.AddMockResource(ResourceDesc.Texture(desc), name);
        return handle.AsTexture();
    }

    public Handle<GPUTexture> CreateSamplerFeedbackTexture(Handle<GPUTexture> targetTexture, uint mipRegionWidth, uint mipRegionHeight, string? name = null)
    {
        var desc = new TextureDesc
        {
            Width = 512,
            Height = 512,
            MipLevels = 1,
            Slice = 1,
            Format = TextureFormat.SamplerFeedbackMinMipOpaque,
            Dimension = TextureDimension.Texture2D,
            Usage = TextureUsage.UnorderedAccess,
        };
        if (_database.GetResourceDescription(targetTexture.AsResource()).IsSuccess)
        {
            var td = _database.GetResourceDescription(targetTexture.AsResource()).Value.TextureDescriptor;
            desc.Width = td.Width;
            desc.Height = td.Height;
            desc.MipLevels = td.MipLevels;
            desc.Slice = td.Slice;
            desc.Dimension = td.Dimension;
        }

        var handle = _database.AddMockResource(ResourceDesc.Texture(desc), name);
        return handle.AsTexture();
    }

    public ResourceSizeInfo GetSizeInfo(ResourceDesc desc)
    {
        return desc.Type switch
        {
            ResourceType.Buffer => new ResourceSizeInfo { Size = desc.BufferDescriptor.Size, Alignment = 256, Offset = 0 },
            ResourceType.Texture => new ResourceSizeInfo { Size = desc.TextureDescriptor.Width * desc.TextureDescriptor.Height * desc.TextureDescriptor.Format.GetBytesPerPixel() * desc.TextureDescriptor.Slice, Alignment = 512, Offset = 0 },
            _ => throw new ArgumentOutOfRangeException(nameof(desc.Type), "Unknown resource type")
        };
    }

    public void Dispose()
    {
    }
}
