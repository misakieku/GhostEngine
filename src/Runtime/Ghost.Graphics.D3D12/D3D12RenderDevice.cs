using Ghost.Core;
using Ghost.Graphics.D3D12.Utilities;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.LowLevel;
using System.Runtime.InteropServices;
using static Ghost.Aliases.D3D_Alias;
using static Ghost.Aliases.D3D12_Alias;
using static Ghost.Aliases.DXGI_Alias;

namespace Ghost.Graphics.D3D12;

internal unsafe class D3D12RenderDevice : D3D12Object<ID3D12Device14>, IRenderDevice
{
    public ulong AdapterLuid { get; }

    private UniquePtr<IDXGIFactory7> _dxgiFactory;
    private UniquePtr<IDXGIAdapter1> _adapter;

    private readonly D3D12CommandQueue _graphicsQueue;
    private readonly D3D12CommandQueue _computeQueue;
    private readonly D3D12CommandQueue _copyQueue;
    private readonly DeviceFetureSupport _deviceFeatureSupport;

    public ICommandQueue GraphicsQueue => _graphicsQueue;
    public ICommandQueue ComputeQueue => _computeQueue;
    public ICommandQueue CopyQueue => _copyQueue;

    public DeviceFetureSupport DeviceFeture => _deviceFeatureSupport;

    public SharedPtr<IDXGIFactory7> DXGIFactory => _dxgiFactory.Share();
    public SharedPtr<IDXGIAdapter1> Adapter => _adapter.Share();
    public SharedPtr<ID3D12CommandQueue> NativeGraphicsQueue => _graphicsQueue.NativeObject;
    public SharedPtr<ID3D12CommandQueue> NativeComputeQueue => _computeQueue.NativeObject;
    public SharedPtr<ID3D12CommandQueue> NativeCopyQueue => _copyQueue.NativeObject;

    public D3D12RenderDevice() : this(null) { }

    public D3D12RenderDevice(ulong? preferredAdapterLuid)
        : base(CreateDevice(preferredAdapterLuid, out var dxgiFactory, out var adapter, out var luid))
    {
        _dxgiFactory.Attach(dxgiFactory);
        _adapter.Attach(adapter);
        AdapterLuid = luid;

        _graphicsQueue = new D3D12CommandQueue(this, CommandQueueType.Graphics);
        _computeQueue = new D3D12CommandQueue(this, CommandQueueType.Compute);
        _copyQueue = new D3D12CommandQueue(this, CommandQueueType.Copy);

        _deviceFeatureSupport = GetFeatureSupport();
    }

    internal void BindResourceDatabase(D3D12ResourceDatabase resourceDatabase)
    {
        _graphicsQueue.SetResourceDatabase(resourceDatabase);
        _computeQueue.SetResourceDatabase(resourceDatabase);
        _copyQueue.SetResourceDatabase(resourceDatabase);
    }

    private static ID3D12Device14* CreateDevice(ulong? preferredAdapterLuid, out IDXGIFactory7* dxgiFactory, out IDXGIAdapter1* adapter, out ulong luid)
    {
        IDXGIFactory7* pFactory = default;
#if DEBUG
        ThrowIfFailed(CreateDXGIFactory2(DXGI_CREATE_FACTORY_DEBUG, __uuidof(pFactory), (void**)&pFactory));
#else
        ThrowIfFailed(CreateDXGIFactory2(0, __uuidof(pFactory), (void**)&pFactory));
#endif
        dxgiFactory = pFactory;
        adapter = default;
        luid = 0;

        ID3D12Device14* pDevice = default;
        IDXGIAdapter1* pAdapter = default;

        if (preferredAdapterLuid.HasValue)
        {
            for (uint i = 0; pFactory->EnumAdapters1(i, &pAdapter).SUCCEEDED; i++)
            {
                DXGI_ADAPTER_DESC1 desc = default;
                pAdapter->GetDesc1(&desc);
                ulong packedLuid = ((ulong)(uint)desc.AdapterLuid.HighPart << 32) | (ulong)desc.AdapterLuid.LowPart;

                if (packedLuid == preferredAdapterLuid.Value && (desc.Flags & (uint)DXGI_ADAPTER_FLAG_SOFTWARE) == 0)
                {
                    if (D3D12CreateDevice((IUnknown*)pAdapter, D3D_FEATURE_LEVEL_12_0, __uuidof(pDevice), (void**)&pDevice).SUCCEEDED)
                    {
                        adapter = pAdapter;
                        luid = packedLuid;
                        return pDevice;
                    }
                    else
                    {
                        Logger.Warning($"Failed to create device on preferred adapter 0x{packedLuid:X16}.");
                    }
                }
                pAdapter->Release();
            }
            Logger.Warning($"Preferred adapter 0x{preferredAdapterLuid.Value:X16} not found or invalid; falling back to high-performance adapter.");
        }

        for (uint i = 0;
            pFactory->EnumAdapterByGpuPreference(i, DXGI_GPU_PREFERENCE_HIGH_PERFORMANCE, __uuidof(pAdapter), (void**)&pAdapter).SUCCEEDED;
            i++)
        {
            DXGI_ADAPTER_DESC1 desc = default;
            pAdapter->GetDesc1(&desc);
            
            if ((desc.Flags & (uint)DXGI_ADAPTER_FLAG_SOFTWARE) == 0)
            {
                if (D3D12CreateDevice((IUnknown*)pAdapter, D3D_FEATURE_LEVEL_12_0, __uuidof(pDevice), (void**)&pDevice).SUCCEEDED)
                {
                    adapter = pAdapter;
                    luid = ((ulong)(uint)desc.AdapterLuid.HighPart << 32) | (ulong)desc.AdapterLuid.LowPart;
                    return pDevice;
                }
            }
            pAdapter->Release();
        }

        pFactory->Release();
        throw new PlatformNotSupportedException("Cannot create ID3D12Device with feature level 12.0");
    }

    private DeviceFetureSupport GetFeatureSupport()
    {
        var support = FeatureSupport.None;
        var maxGPUVirtualAddressBitsPerResource = 0u;
        var tiledResourcesTier = TiledResourcesTier.NotSupported;
        var samplerFeedbackTier = SamplerFeedbackTier.NotSupported;

        D3D12_FEATURE_DATA_D3D12_OPTIONS options = default;
        if (pNativeObject->CheckFeatureSupport(D3D12_FEATURE_D3D12_OPTIONS, &options, (uint)sizeof(D3D12_FEATURE_DATA_D3D12_OPTIONS)).SUCCEEDED)
        {
            if (options.ResourceBindingTier == D3D12_RESOURCE_BINDING_TIER_3)
            {
                support |= FeatureSupport.BindlessResources;
            }

            if (options.ResourceHeapTier == D3D12_RESOURCE_HEAP_TIER_2)
            {
                support |= FeatureSupport.AliasBuffersAndTextures;
            }

            tiledResourcesTier = options.TiledResourcesTier switch
            {
                D3D12_TILED_RESOURCES_TIER_1 => TiledResourcesTier.Tier1,
                D3D12_TILED_RESOURCES_TIER_2 => TiledResourcesTier.Tier2,
                D3D12_TILED_RESOURCES_TIER_3 => TiledResourcesTier.Tier3,
                D3D12_TILED_RESOURCES_TIER_4 => TiledResourcesTier.Tier4,
                _ => TiledResourcesTier.NotSupported,
            };

            maxGPUVirtualAddressBitsPerResource = options.MaxGPUVirtualAddressBitsPerResource;
        }

        D3D12_FEATURE_DATA_D3D12_OPTIONS1 options1 = default;
        if (pNativeObject->CheckFeatureSupport(D3D12_FEATURE_D3D12_OPTIONS1, &options1, (uint)sizeof(D3D12_FEATURE_DATA_D3D12_OPTIONS1)).SUCCEEDED)
        {
            if (options1.Int64ShaderOps != 0)
            {
                support |= FeatureSupport.Int64Atomics;
            }
        }

        D3D12_FEATURE_DATA_D3D12_OPTIONS5 options5 = default;
        if (pNativeObject->CheckFeatureSupport(D3D12_FEATURE_D3D12_OPTIONS5, &options5, (uint)sizeof(D3D12_FEATURE_DATA_D3D12_OPTIONS5)).SUCCEEDED)
        {
            if (options5.RaytracingTier != D3D12_RAYTRACING_TIER_NOT_SUPPORTED)
            {
                support |= FeatureSupport.RayTracing;
            }
        }

        D3D12_FEATURE_DATA_D3D12_OPTIONS6 options6 = default;
        if (pNativeObject->CheckFeatureSupport(D3D12_FEATURE_D3D12_OPTIONS6, &options6, (uint)sizeof(D3D12_FEATURE_DATA_D3D12_OPTIONS6)).SUCCEEDED)
        {
            if (options6.VariableShadingRateTier != D3D12_VARIABLE_SHADING_RATE_TIER_NOT_SUPPORTED)
            {
                support |= FeatureSupport.VariableRateShading;
            }
        }

        D3D12_FEATURE_DATA_D3D12_OPTIONS7 options7 = default;
        if (pNativeObject->CheckFeatureSupport(D3D12_FEATURE_D3D12_OPTIONS7, &options7, (uint)sizeof(D3D12_FEATURE_DATA_D3D12_OPTIONS7)).SUCCEEDED)
        {
            if (options7.MeshShaderTier != D3D12_MESH_SHADER_TIER_NOT_SUPPORTED)
            {
                support |= FeatureSupport.MeshShaders;
            }

            if (options7.SamplerFeedbackTier != D3D12_SAMPLER_FEEDBACK_TIER_NOT_SUPPORTED)
            {
                support |= FeatureSupport.SamplerFeedback;
                samplerFeedbackTier = options7.SamplerFeedbackTier == D3D12_SAMPLER_FEEDBACK_TIER_1_0
                    ? SamplerFeedbackTier.Tier1_0
                    : SamplerFeedbackTier.Tier0_9;
            }
        }

        D3D12_FEATURE_DATA_D3D12_OPTIONS9 options9 = default;
        if (pNativeObject->CheckFeatureSupport(D3D12_FEATURE_D3D12_OPTIONS9, &options9, (uint)sizeof(D3D12_FEATURE_DATA_D3D12_OPTIONS9)).SUCCEEDED)
        {
            if (options9.AtomicInt64OnTypedResourceSupported != 0)
            {
                support |= FeatureSupport.Int64AtomicsOnTypedResources;
            }
        }

        D3D12_FEATURE_DATA_D3D12_OPTIONS21 options21 = default;
        if (pNativeObject->CheckFeatureSupport(D3D12_FEATURE_D3D12_OPTIONS21, &options21, (uint)sizeof(D3D12_FEATURE_DATA_D3D12_OPTIONS21)).SUCCEEDED)
        {
            if (options21.WorkGraphsTier != D3D12_WORK_GRAPHS_TIER_NOT_SUPPORTED)
            {
                support |= FeatureSupport.WorkGraphs;
            }
        }

        return new DeviceFetureSupport
        {
            SupportedFeatures = support,
            MaxGPUVirtualAddressBitsPerResource = maxGPUVirtualAddressBitsPerResource,
            SamplerFeedbackTier = samplerFeedbackTier,
            TiledResourcesTier = tiledResourcesTier,
        };
    }

    public void DumpInfoQueueMessages()
    {
        ID3D12InfoQueue* pInfoQueue = default;

        if (pNativeObject->QueryInterface(__uuidof(pInfoQueue), (void**)&pInfoQueue).SUCCEEDED)
        {
            var msgCount = pInfoQueue->GetNumStoredMessages();
            for (ulong i = 0; i < msgCount; i++)
            {
                nuint msgLength = 0;
                pInfoQueue->GetMessageA(i, null, &msgLength);
                if (msgLength > 0)
                {
                    var pMsg = (D3D12_MESSAGE*)NativeMemory.Alloc(msgLength);
                    pInfoQueue->GetMessageA(i, pMsg, &msgLength);
                    var msgStr = Marshal.PtrToStringAnsi((nint)pMsg->pDescription);
                    Console.WriteLine($"[D3D12 InfoQueue {pMsg->Severity} {pMsg->Category}] {msgStr}");
                    NativeMemory.Free(pMsg);
                }
            }

            pInfoQueue->ClearStoredMessages();
            pInfoQueue->Release();
        }
    }

    public AccelerationStructurePrebuildInfo GetAccelerationStructurePrebuildInfo(scoped in AccelerationStructureBuildInputs inputs)
    {
        D3D12_BUILD_RAYTRACING_ACCELERATION_STRUCTURE_INPUTS d3d12Inputs = default;
        d3d12Inputs.Type = inputs.type == AccelerationStructureType.TopLevel
            ? D3D12_RAYTRACING_ACCELERATION_STRUCTURE_TYPE_TOP_LEVEL
            : D3D12_RAYTRACING_ACCELERATION_STRUCTURE_TYPE_BOTTOM_LEVEL;
        d3d12Inputs.Flags = (D3D12_RAYTRACING_ACCELERATION_STRUCTURE_BUILD_FLAGS)inputs.flags;
        d3d12Inputs.NumDescs = inputs.numDescs;
        d3d12Inputs.DescsLayout = D3D12_ELEMENTS_LAYOUT_ARRAY;

        D3D12_RAYTRACING_ACCELERATION_STRUCTURE_PREBUILD_INFO prebuildInfo;

        if (inputs.type == AccelerationStructureType.TopLevel)
        {
            d3d12Inputs.InstanceDescs = inputs.instanceDescs;
            NativeObject.Get()->GetRaytracingAccelerationStructurePrebuildInfo(&d3d12Inputs, &prebuildInfo);
        }
        else
        {
            var geomCount = inputs.numDescs;
            var pGeoms = stackalloc D3D12_RAYTRACING_GEOMETRY_DESC[(int)geomCount];

            for (uint i = 0; i < geomCount; i++)
            {
                ref readonly var srcGeom = ref inputs.pGeometries[i];
                pGeoms[i].Type = D3D12_RAYTRACING_GEOMETRY_TYPE_TRIANGLES;
                pGeoms[i].Flags = (D3D12_RAYTRACING_GEOMETRY_FLAGS)srcGeom.flags;
                pGeoms[i].Triangles.Transform3x4 = srcGeom.triangles.transform3x4;
                pGeoms[i].Triangles.IndexFormat = srcGeom.triangles.indexCount > 0
                    ? (srcGeom.triangles.indexFormat == IndexType.UInt16 ? DXGI_FORMAT_R16_UINT : DXGI_FORMAT_R32_UINT)
                    : DXGI_FORMAT_UNKNOWN;
                pGeoms[i].Triangles.VertexFormat = srcGeom.triangles.vertexFormat.ToDXGIFormat();
                pGeoms[i].Triangles.IndexCount = srcGeom.triangles.indexCount;
                pGeoms[i].Triangles.VertexCount = srcGeom.triangles.vertexCount;
                pGeoms[i].Triangles.IndexBuffer = srcGeom.triangles.indexCount > 0 ? srcGeom.triangles.indexBuffer : 0;
                pGeoms[i].Triangles.VertexBuffer.StartAddress = srcGeom.triangles.vertexBuffer;
                pGeoms[i].Triangles.VertexBuffer.StrideInBytes = srcGeom.triangles.vertexStride;
            }

            d3d12Inputs.pGeometryDescs = pGeoms;
            NativeObject.Get()->GetRaytracingAccelerationStructurePrebuildInfo(&d3d12Inputs, &prebuildInfo);
        }

        return new AccelerationStructurePrebuildInfo
        {
            resultDataMaxSizeInBytes = prebuildInfo.ResultDataMaxSizeInBytes,
            scratchDataSizeInBytes = prebuildInfo.ScratchDataSizeInBytes,
            updateScratchDataSizeInBytes = prebuildInfo.UpdateScratchDataSizeInBytes
        };
    }

    public string? GetDeviceRemovedReason()
    {
        var hr = NativeObject.Get()->GetDeviceRemovedReason();
        return hr == S_OK ? null : hr.ToString();
    }

    protected override void Dispose(bool disposing)
    {
        _graphicsQueue.Dispose();
        _computeQueue.Dispose();
        _copyQueue.Dispose();

        _dxgiFactory.Dispose();
        _adapter.Dispose();
    }
}
