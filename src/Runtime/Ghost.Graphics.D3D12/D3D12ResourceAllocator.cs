using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Graphics.D3D12.Utilities;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.LowLevel;
using System.Diagnostics;
using System.Runtime.CompilerServices;

using static Ghost.Aliases.D3D12_Alias;
using static Ghost.Aliases.D3D12MA_Alias;

namespace Ghost.Graphics.D3D12;

internal sealed partial class D3D12ResourceAllocator
{
    private const uint MAX_TEXTURE2D_DIMENSION = 16384u;
    private const uint MAX_TEXTURE3D_DIMENSION = 2048u;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void CheckTexture2DSize(uint width, uint height)
    {
        if (width > MAX_TEXTURE2D_DIMENSION || height > MAX_TEXTURE2D_DIMENSION)
        {
            throw new InvalidOperationException($"ERROR: Texture size too large for DirectX 12 (width {width}, height {height})");
        }
    }

    private static D3D12MA_ALLOCATION_FLAGS GetAllocationFlags(ResourceAllocationFlags flags)
    {
        var d3d12maFlags = D3D12MA_ALLOCATION_FLAG_NONE;
        if (flags.HasFlag(ResourceAllocationFlags.Committed))
        {
            d3d12maFlags |= D3D12MA_ALLOCATION_FLAG_COMMITTED;
        }

        return d3d12maFlags;
    }
}

internal sealed unsafe partial class D3D12ResourceAllocator : IResourceAllocator
{
    private const uint UPLOAD_BATCH_SIZE = 64 * 1024 * 1024; // 64 MB
    private const uint MAX_RESOURCE_SIZE_TO_FIT_IN_UPLOAD_BATCH = 16 * 1024 * 1024; // 16 MB

    private UniquePtr<D3D12MA_Allocator> _d3d12MA;

    private readonly D3D12RenderDevice _device;
    private readonly D3D12DescriptorAllocator _descriptorAllocator;
    private readonly D3D12ResourceDatabase _resourceDatabase;
    private readonly D3D12PipelineLibrary _pipelineLibrary;

    private bool _disposed;

    public D3D12ResourceAllocator(D3D12RenderDevice device, D3D12DescriptorAllocator descriptorAllocator, D3D12ResourceDatabase resourceDatabase, D3D12PipelineLibrary pipelineLibrary)
    {
        var desc = new D3D12MA_ALLOCATOR_DESC
        {
            pAdapter = (IDXGIAdapter*)device.Adapter.Get(),
            pDevice = (ID3D12Device*)device.NativeObject.Get(),
            Flags = D3D12MA_ALLOCATOR_FLAG_DEFAULT_POOLS_NOT_ZEROED | D3D12MA_ALLOCATOR_FLAG_MSAA_TEXTURES_ALWAYS_COMMITTED,
        };

        D3D12MA_Allocator* pAllocator = default;
        ThrowIfFailed(CreateAllocator(&desc, &pAllocator));
        _d3d12MA.Attach(pAllocator);

        _device = device;
        _descriptorAllocator = descriptorAllocator;
        _resourceDatabase = resourceDatabase;
        _pipelineLibrary = pipelineLibrary;
    }

    ~D3D12ResourceAllocator()
    {
        Dispose();
    }

    [Conditional("DEBUG")]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void CheckBufferSize(ulong sizeInBytes)
    {
        if (sizeInBytes > (1ul << (int)_device.DeviceFeture.MaxGPUVirtualAddressBitsPerResource))
        {
            throw new InvalidOperationException($"ERROR: Resource size too large for DirectX 12 (size {sizeInBytes})");
        }
    }

    private HRESULT CreateResource(D3D12MA_ALLOCATION_DESC* pAllocationDesc, D3D12_RESOURCE_DESC1* pResourceDesc, D3D12_BARRIER_LAYOUT initialLayout, CreationOptions options, Color128 clearColor,
        uint numCapatableFormats, DXGI_FORMAT* pCastableFormats, Guid* riid, void** ppv)
    {
        HRESULT hr;

        if (options.Flags.HasFlag(ResourceAllocationFlags.Suballocation))
        {
            // pAllocation should be the render graph Heap. ppvResource should be the out resource.
            var result = _resourceDatabase.GetResourceRecord(options.Heap);
            if (result.IsFailure)
            {
                return E_NOTFOUND;
            }

            D3D12_CLEAR_VALUE* pClearValue = null;
            D3D12_CLEAR_VALUE clearValue;

            if (pResourceDesc->Flags.HasFlag(D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET))
            {
                clearValue = new D3D12_CLEAR_VALUE(pResourceDesc->Format, (float*)&clearColor);
                pClearValue = &clearValue;
            }

            hr = _d3d12MA.Get()->CreateAliasingResource2(result.Value.resource.allocation.Get(), options.Offset, pResourceDesc, initialLayout,
                pClearValue, numCapatableFormats, pCastableFormats, riid, ppv);
        }
        else
        {
            Logger.DebugAssert(*riid == *__uuidof<D3D12MA_Allocation>());

            var iid_null = IID_NULL;
            hr = _d3d12MA.Get()->CreateResource3(pAllocationDesc, pResourceDesc, initialLayout, null,
                numCapatableFormats, pCastableFormats, (D3D12MA_Allocation**)ppv, &iid_null, null);
        }

        return hr;
    }

    // TODO: Should we move this to device?
    public ResourceSizeInfo GetSizeInfo(ResourceDesc desc)
    {
        D3D12_RESOURCE_DESC1 d3d12Desc;
        if (desc.Type == ResourceType.Texture)
        {
            d3d12Desc = desc.TextureDescriptor.ToD3D12ResourceDesc1();
        }
        else
        {
            d3d12Desc = desc.BufferDescriptor.ToD3D12ResourceDesc1();
        }

        D3D12_RESOURCE_ALLOCATION_INFO1 info1;
        var info = _device.NativeObject.Get()->GetResourceAllocationInfo2(0, 1, &d3d12Desc, &info1);
        return new ResourceSizeInfo
        {
            Size = info.SizeInBytes,
            Alignment = info.Alignment,
            Offset = info1.Offset,
        };
    }

    public Handle<GPUResource> Allocate(scoped in AllocationDesc desc, string? name = null)
    {
        var allocDesc = new D3D12MA_ALLOCATION_DESC
        {
            HeapType = desc.HeapType.ToD3D12HeapType(),
            Flags = D3D12MA_ALLOCATION_FLAG_COMMITTED,
            ExtraHeapFlags = desc.HeapFlags.ToD3D12HeapFlags()
        };

        // SizeInBytes must be aligned to 64KB for committed resources
        var allocInfo = new D3D12_RESOURCE_ALLOCATION_INFO
        {
            SizeInBytes = desc.Size + 65535 & ~65535ul,
            Alignment = desc.Alignment
        };

        D3D12MA_Allocation* alloc = default;
        if (_d3d12MA.Get()->AllocateMemory(&allocDesc, &allocInfo, &alloc).FAILED)
        {
            return Handle<GPUResource>.Invalid;
        }

        var resourceDesc = ResourceDesc.Buffer(new BufferDesc { Size = desc.Size, HeapType = desc.HeapType, Stride = 1, Usage = BufferUsage.Raw });
        return _resourceDatabase.AddAllocation(alloc, ResourceViewGroup.Invalid, resourceDesc, name);
    }

    public Handle<GPUTexture> CreateTexture(scoped in TextureDesc desc, string? name = null, CreationOptions options = default, AdditionalTextureDesc additionalDesc = default)
    {
        Logger.DebugAssert(!_disposed);

        CheckTexture2DSize(desc.Width, desc.Height);

        var resourceDesc = desc.ToD3D12ResourceDesc1();
        var allocationDesc = new D3D12MA_ALLOCATION_DESC
        {
            HeapType = D3D12_HEAP_TYPE_DEFAULT,
            Flags = GetAllocationFlags(options.Flags),
        };

        var isSubAllocation = options.Heap.IsValid && options.Flags.HasFlag(ResourceAllocationFlags.Suballocation);
        D3D12MA_Allocation* pAllocation = default;
        ID3D12Resource* pResource = default;
        HRESULT hr;

        var pCastableFormats = stackalloc DXGI_FORMAT[additionalDesc.CastableFormat.Length];
        for (var i = 0; i < additionalDesc.CastableFormat.Length; i++)
        {
            pCastableFormats[i] = additionalDesc.CastableFormat[i].ToDXGIFormat();
        }

        if (isSubAllocation)
        {
            hr = CreateResource(&allocationDesc, &resourceDesc, D3D12_BARRIER_LAYOUT_COMMON, options, desc.ClearColor,
                (uint)additionalDesc.CastableFormat.Length, pCastableFormats,
                __uuidof(pResource), (void**)&pResource);
        }
        else
        {
            hr = CreateResource(&allocationDesc, &resourceDesc, D3D12_BARRIER_LAYOUT_COMMON, options, desc.ClearColor,
                (uint)additionalDesc.CastableFormat.Length, pCastableFormats,
                __uuidof(pAllocation), (void**)&pAllocation);

            if (hr.SUCCEEDED)
            {
                pResource = pAllocation->GetResource();
            }
        }

        ThrowIfFailed(hr);

        var resourceDescriptor = D3D12Utility.CreateResourceDescriptor(_device, _descriptorAllocator, ResourceDesc.Texture(desc), pResource, viewCreationFlags: additionalDesc.ViewCreationFlags);

        Handle<GPUResource> resource;
        if (isSubAllocation)
        {
            resource = _resourceDatabase.ImportExternalResource(pResource, resourceDescriptor, ResourceDesc.Texture(desc), name);
        }
        else
        {
            resource = _resourceDatabase.AddAllocation(pAllocation, resourceDescriptor, ResourceDesc.Texture(desc), name);
        }

        return resource.AsTexture();
    }

    public Handle<GPUTexture> CreateSharedTexture(scoped in TextureDesc desc, out nint sharedNtHandle, string? name = null, AdditionalTextureDesc additionalDesc = default)
    {
        Logger.DebugAssert(!_disposed);

        CheckTexture2DSize(desc.Width, desc.Height);

        var resourceDesc = desc.ToD3D12ResourceDesc1();

        var allocationDesc = new D3D12MA_ALLOCATION_DESC
        {
            HeapType = D3D12_HEAP_TYPE_DEFAULT,
            Flags = D3D12MA_ALLOCATION_FLAG_COMMITTED,
            ExtraHeapFlags = D3D12_HEAP_FLAG_SHARED,
        };

        var pCastableFormats = stackalloc DXGI_FORMAT[additionalDesc.CastableFormat.Length];
        for (var i = 0; i < additionalDesc.CastableFormat.Length; i++)
        {
            pCastableFormats[i] = additionalDesc.CastableFormat[i].ToDXGIFormat();
        }

        D3D12MA_Allocation* pAllocation = default;
        var hr = CreateResource(&allocationDesc, &resourceDesc, D3D12_BARRIER_LAYOUT_COMMON, default, desc.ClearColor,
            (uint)additionalDesc.CastableFormat.Length, pCastableFormats,
            __uuidof(pAllocation), (void**)&pAllocation);
        ThrowIfFailed(hr);

        var pResource = pAllocation->GetResource();
        var resourceDescriptor = D3D12Utility.CreateResourceDescriptor(_device, _descriptorAllocator, ResourceDesc.Texture(desc), pResource, viewCreationFlags: additionalDesc.ViewCreationFlags);
        var resource = _resourceDatabase.AddAllocation(pAllocation, resourceDescriptor, ResourceDesc.Texture(desc), name);

        void* rawHandle = null;
        var shareHr = _device.NativeObject.Get()->CreateSharedHandle((ID3D12DeviceChild*)pResource, null, 0x10000000u, null, &rawHandle);
        if (shareHr.FAILED)
        {
            _resourceDatabase.ReleaseResourceImmediately(resource);
            ThrowIfFailed(shareHr);
        }

        sharedNtHandle = (nint)rawHandle;
        return resource.AsTexture();
    }

    public Handle<GPUBuffer> CreateBuffer(scoped in BufferDesc desc, string? name = null, CreationOptions options = default)
    {
        Logger.DebugAssert(!_disposed);
        CheckBufferSize(desc.Size);

        var resourceDesc = desc.ToD3D12ResourceDesc1();
        var isRaw = desc.Usage.HasFlag(BufferUsage.Raw);

        var allocationDesc = new D3D12MA_ALLOCATION_DESC
        {
            HeapType = desc.HeapType.ToD3D12HeapType(),
            Flags = GetAllocationFlags(options.Flags),
        };

        var isSubAllocation = options.Heap.IsValid && options.Flags.HasFlag(ResourceAllocationFlags.Suballocation);
        D3D12MA_Allocation* pAllocation = default;
        ID3D12Resource* pResource = default;
        HRESULT hr;

        if (isSubAllocation)
        {
            hr = CreateResource(&allocationDesc, &resourceDesc, D3D12_BARRIER_LAYOUT_UNDEFINED, options, default,
                0u, null,
                __uuidof(pResource), (void**)&pResource);
        }
        else
        {
            hr = CreateResource(&allocationDesc, &resourceDesc, D3D12_BARRIER_LAYOUT_UNDEFINED, options, default,
                0u, null,
                __uuidof(pAllocation), (void**)&pAllocation);

            if (hr.SUCCEEDED)
            {
                pResource = pAllocation->GetResource();
            }
        }

        ThrowIfFailed(hr);

        var resourceDescriptor = D3D12Utility.CreateResourceDescriptor(_device, _descriptorAllocator, ResourceDesc.Buffer(desc), pResource);
        Handle<GPUResource> resource;
        if (isSubAllocation)
        {
            resource = _resourceDatabase.ImportExternalResource(pResource, resourceDescriptor, ResourceDesc.Buffer(desc), name);
        }
        else
        {
            resource = _resourceDatabase.AddAllocation(pAllocation, resourceDescriptor, ResourceDesc.Buffer(desc), name);
        }

        return resource.AsBuffer();
    }

    public Identifier<Sampler> CreateSampler(scoped in SamplerDesc desc)
    {
        Logger.DebugAssert(!_disposed);

        if (_resourceDatabase.TryGetSampler(in desc, out var id))
        {
            return id;
        }

        var samplerDesc = new D3D12_SAMPLER_DESC
        {
            Filter = desc.FilterMode.ToD3D12Filter(desc.ComparisonFunc),
            AddressU = desc.AddressU.ToD3D12TextureAddressMode(),
            AddressV = desc.AddressV.ToD3D12TextureAddressMode(),
            AddressW = desc.AddressW.ToD3D12TextureAddressMode(),
            MipLODBias = desc.MipLODBias,
            MaxAnisotropy = desc.MaxAnisotropy,
            ComparisonFunc = desc.ComparisonFunc.ToD3D12ComparisonFunc(),
            MinLOD = desc.MinLOD,
            MaxLOD = desc.MaxLOD,
        };

        var samplerDescriptor = _descriptorAllocator.AllocateSampler();
        var cpuHandle = _descriptorAllocator.GetCpuHandle(samplerDescriptor);
        _device.NativeObject.Get()->CreateSampler(&samplerDesc, cpuHandle);

        return _resourceDatabase.AddSampler(in desc, samplerDescriptor.Value);
    }

    public Handle<GPUBuffer> CreateReservedBuffer(scoped in BufferDesc desc, string? name = null)
    {
        Logger.DebugAssert(!_disposed);
        CheckBufferSize(desc.Size);

        var alignedSize = (desc.Size + 65535ul) & ~65535ul;
        var alignedDesc = desc;
        alignedDesc.Size = Math.Max(alignedSize, 65536ul);

        var resourceDesc = alignedDesc.ToD3D12ResourceDesc();
        resourceDesc.Layout = D3D12_TEXTURE_LAYOUT_ROW_MAJOR;

        ID3D12Resource* pResource = default;
        var hr = _device.NativeObject.Get()->CreateReservedResource2(
            &resourceDesc,
            D3D12_BARRIER_LAYOUT_UNDEFINED,
            null,
            null,
            0u,
            null,
            __uuidof(pResource),
            (void**)&pResource);
        ThrowIfFailed(hr);

        var resourceDescriptor = D3D12Utility.CreateResourceDescriptor(_device, _descriptorAllocator, ResourceDesc.Buffer(alignedDesc), pResource);
        var resource = _resourceDatabase.ImportExternalResource(pResource, resourceDescriptor, ResourceDesc.Buffer(alignedDesc), name);
        return resource.AsBuffer();
    }

    public Handle<GPUTexture> CreateReservedTexture(scoped in TextureDesc desc, out ResourceTilingInfo tilingInfo, string? name = null, AdditionalTextureDesc additionalDesc = default)
    {
        Logger.DebugAssert(!_disposed);
        CheckTexture2DSize(desc.Width, desc.Height);

        var resourceDesc = desc.ToD3D12ResourceDesc();
        resourceDesc.Layout = D3D12_TEXTURE_LAYOUT_64KB_UNDEFINED_SWIZZLE;

        var pCastableFormats = stackalloc DXGI_FORMAT[additionalDesc.CastableFormat.Length];
        for (var i = 0; i < additionalDesc.CastableFormat.Length; i++)
        {
            pCastableFormats[i] = additionalDesc.CastableFormat[i].ToDXGIFormat();
        }

        ID3D12Resource* pResource = default;
        var hr = _device.NativeObject.Get()->CreateReservedResource2(
            &resourceDesc,
            D3D12_BARRIER_LAYOUT_COMMON,
            null,
            null,
            (uint)additionalDesc.CastableFormat.Length,
            additionalDesc.CastableFormat.Length > 0 ? pCastableFormats : null,
            __uuidof(pResource),
            (void**)&pResource);
        ThrowIfFailed(hr);

        var mipLevels = resourceDesc.MipLevels;
        var arraySize = desc.Dimension == TextureDimension.Texture2DArray ? desc.Slice : 1u;
        var totalSubresources = mipLevels * arraySize;

        uint totalTiles = 0;
        D3D12_PACKED_MIP_INFO packedMipInfo = default;
        D3D12_TILE_SHAPE tileShape = default;
        var numSubresourceTilings = totalSubresources;
        var pNativeTilings = stackalloc D3D12_SUBRESOURCE_TILING[(int)numSubresourceTilings];
        _device.NativeObject.Get()->GetResourceTiling(pResource, &totalTiles, &packedMipInfo, &tileShape, &numSubresourceTilings, 0, pNativeTilings);

        var subresourceTilings = new SubresourceTiling[numSubresourceTilings];
        for (var i = 0; i < (int)numSubresourceTilings; i++)
        {
            subresourceTilings[i] = new SubresourceTiling
            {
                WidthInTiles = pNativeTilings[i].WidthInTiles,
                HeightInTiles = pNativeTilings[i].HeightInTiles,
                DepthInTiles = pNativeTilings[i].DepthInTiles,
                StartTileIndexInOverallResource = pNativeTilings[i].StartTileIndexInOverallResource,
            };
        }

        tilingInfo = new ResourceTilingInfo
        {
            TotalTileCount = totalTiles,
            StandardMipCount = packedMipInfo.NumStandardMips,
            PackedMipCount = packedMipInfo.NumPackedMips,
            PackedTileCount = packedMipInfo.NumTilesForPackedMips,
            StartTileIndexForPackedMips = packedMipInfo.StartTileIndexInOverallResource,
            TileWidthInTexels = tileShape.WidthInTexels,
            TileHeightInTexels = tileShape.HeightInTexels,
            TileDepthInTexels = tileShape.DepthInTexels,
            SubresourceTilings = subresourceTilings,
        };

        var resourceDescriptor = D3D12Utility.CreateResourceDescriptor(_device, _descriptorAllocator, ResourceDesc.Texture(desc), pResource, viewCreationFlags: additionalDesc.ViewCreationFlags);
        var resource = _resourceDatabase.ImportExternalResource(pResource, resourceDescriptor, ResourceDesc.Texture(desc), name);
        return resource.AsTexture();
    }

    public Handle<GPUTexture> CreateSamplerFeedbackTexture(Handle<GPUTexture> targetTexture, uint mipRegionWidth, uint mipRegionHeight, string? name = null)
    {
        Logger.DebugAssert(!_disposed);
        Logger.DebugAssert(_device.DeviceFeture.SupportedFeatures.HasFlag(FeatureSupport.SamplerFeedback), "Sampler Feedback is not supported by this device.");

        var targetRecordResult = _resourceDatabase.GetResourceRecord(targetTexture.AsResource());
        if (targetRecordResult.IsFailure || !targetRecordResult.Value.Allocated || targetRecordResult.Value.desc.Type != ResourceType.Texture)
        {
            return Handle<GPUTexture>.Invalid;
        }

        ref readonly var targetDesc = ref targetRecordResult.Value.desc.TextureDescriptor;
        var pTargetResource = targetRecordResult.Value.ResourcePtr.Get();
        var mipLevels = targetDesc.MipLevels == 0
            ? (ushort)(1 + Math.Floor(Math.Log2(Math.Max(targetDesc.Width, targetDesc.Height))))
            : (ushort)targetDesc.MipLevels;
        var arraySize = targetDesc.Dimension == TextureDimension.Texture2DArray ? (ushort)targetDesc.Slice : (ushort)1;

        var feedbackDesc1 = new D3D12_RESOURCE_DESC1
        {
            Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D,
            Alignment = 0,
            Width = targetDesc.Width,
            Height = targetDesc.Height,
            DepthOrArraySize = arraySize,
            MipLevels = mipLevels,
            Format = TextureFormat.SamplerFeedbackMinMipOpaque.ToDXGIFormat(),
            SampleDesc = new DXGI_SAMPLE_DESC(1, 0),
            Layout = D3D12_TEXTURE_LAYOUT_UNKNOWN,
            Flags = D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS,
            SamplerFeedbackMipRegion = new D3D12_MIP_REGION { Width = mipRegionWidth, Height = mipRegionHeight, Depth = 1 },
        };

        var allocationDesc = new D3D12MA_ALLOCATION_DESC
        {
            HeapType = D3D12_HEAP_TYPE_DEFAULT,
            Flags = D3D12MA_ALLOCATION_FLAG_NONE,
        };

        D3D12MA_Allocation* pAllocation = default;
        var iidNull = IID_NULL;
        var hr = _d3d12MA.Get()->CreateResource3(&allocationDesc, &feedbackDesc1, D3D12_BARRIER_LAYOUT_UNORDERED_ACCESS, null, 0, null, &pAllocation, &iidNull, null);
        ThrowIfFailed(hr);

        var pFeedbackResource = pAllocation->GetResource();
        var uavDescriptor = _descriptorAllocator.AllocateCbvSrvUav();
        var cpuHandle = _descriptorAllocator.GetCpuHandle(uavDescriptor);
        _device.NativeObject.Get()->CreateSamplerFeedbackUnorderedAccessView(pTargetResource, pFeedbackResource, cpuHandle);

        // ClearUnorderedAccessViewUint requires a CPU handle in a non-shader-visible heap.
        var cpuUavDescriptor = _descriptorAllocator.AllocateCpuCbvSrvUav();
        var cpuOnlyHandle = _descriptorAllocator.GetCpuOnlyHandle(cpuUavDescriptor);
        _device.NativeObject.Get()->CreateSamplerFeedbackUnorderedAccessView(pTargetResource, pFeedbackResource, cpuOnlyHandle);

        var viewGroup = new ResourceViewGroup
        {
            uav = uavDescriptor,
            cpuUav = cpuUavDescriptor,
            uavCount = 1,
        };

        var feedbackRhiDesc = new TextureDesc
        {
            Width = targetDesc.Width,
            Height = targetDesc.Height,
            MipLevels = mipLevels,
            Slice = arraySize,
            Format = TextureFormat.SamplerFeedbackMinMipOpaque,
            Dimension = targetDesc.Dimension,
            Usage = TextureUsage.UnorderedAccess,
        };

        var resource = _resourceDatabase.AddAllocation(pAllocation, viewGroup, ResourceDesc.Texture(feedbackRhiDesc), name);
        return resource.AsTexture();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _d3d12MA.Dispose();

        _disposed = true;
        GC.SuppressFinalize(this);
    }
}
