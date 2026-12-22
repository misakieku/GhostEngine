using Ghost.Core;
using Ghost.Graphics.RHI;
using System.Diagnostics;

using static Ghost.Aliases.D3D12_Alias;

namespace Ghost.Graphics.D3D12;

/// <summary>
/// D3D12 implementation of command queue interface
/// </summary>
internal unsafe class D3D12CommandQueue : D3D12Object<ID3D12CommandQueue>, ICommandQueue
{
    private readonly ID3D12Device14* _pDevice;
    private readonly ulong _timestampFrequency;
    private D3D12ResourceDatabase? _resourceDatabase;

    public CommandQueueType Type
    {
        get;
    }

    public ulong TimestampFrequency => _timestampFrequency;

    private static ID3D12CommandQueue* CreateCommandQueue(ID3D12Device14* device, CommandQueueType type)
    {
        var queueDesc = new D3D12_COMMAND_QUEUE_DESC
        {
            Type = ConvertCommandQueueType(type),
            Priority = (int)D3D12_COMMAND_QUEUE_PRIORITY.D3D12_COMMAND_QUEUE_PRIORITY_NORMAL,
            Flags = D3D12_COMMAND_QUEUE_FLAGS.D3D12_COMMAND_QUEUE_FLAG_NONE,
        };

        ID3D12CommandQueue* pQueue = default;
        ThrowIfFailed(device->CreateCommandQueue(&queueDesc, __uuidof(pQueue), (void**)&pQueue));
        return pQueue;
    }

    public D3D12CommandQueue(D3D12RenderDevice device, CommandQueueType type)
        : base(CreateCommandQueue(device.NativeObject, type))
    {
        _pDevice = device.NativeObject.Get();
        Type = type;

        ulong freq = 0;
        if (type != CommandQueueType.Copy && pNativeObject->GetTimestampFrequency(&freq).SUCCEEDED)
        {
            _timestampFrequency = freq;
        }
    }

    public bool TryGetClockCalibration(out ulong gpuTimestamp, out ulong cpuTimestamp)
    {
        AssertNotDisposed();

        ulong gpu = 0;
        ulong cpu = 0;
        if (pNativeObject->GetClockCalibration(&gpu, &cpu).SUCCEEDED)
        {
            gpuTimestamp = gpu;
            cpuTimestamp = cpu;
            return true;
        }

        gpuTimestamp = 0;
        cpuTimestamp = 0;
        return false;
    }

    private static D3D12_COMMAND_LIST_TYPE ConvertCommandQueueType(CommandQueueType type)
    {
        return type switch
        {
            CommandQueueType.Graphics => D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT,
            CommandQueueType.Compute => D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_COMPUTE,
            CommandQueueType.Copy => D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_COPY,
            _ => throw new ArgumentException($"Unknown command queue type: {type}")
        };
    }

    public void Submit(ICommandBuffer commandBuffer)
    {
        AssertNotDisposed();

        if (commandBuffer.State.CommandCount == 0
            || commandBuffer.State.Error.IsFailure)
        {
            return;
        }

        if (commandBuffer is not D3D12CommandBuffer d3d12CommandBuffer)
        {
            throw new ArgumentException("Command buffer must be a D3D12CommandBuffer", nameof(commandBuffer));
        }

        var commandList = d3d12CommandBuffer.NativeObject;
        var commandListPtr = (ID3D12CommandList*)commandList.Get();
        pNativeObject->ExecuteCommandLists(1, &commandListPtr);
    }

    public void Submit(params ReadOnlySpan<ICommandBuffer> commandBuffers)
    {
        AssertNotDisposed();

        var ppCommandLists = stackalloc ID3D12CommandList*[commandBuffers.Length];

        var currentIndex = 0u;
        for (var i = 0; i < commandBuffers.Length; i++)
        {
            var cmb = commandBuffers[i];
            if (cmb.State.CommandCount == 0
                || cmb.State.Error.IsFailure)
            {
                continue;
            }

            if (cmb is not D3D12CommandBuffer d3d12CommandBuffer)
            {
                throw new ArgumentException("Command buffer must be a D3D12CommandBuffer", nameof(commandBuffers));
            }

            ppCommandLists[currentIndex] = (ID3D12CommandList*)d3d12CommandBuffer.NativeObject.Get();
            currentIndex++;
        }

        if (currentIndex == 0)
        {
            return;
        }

        pNativeObject->ExecuteCommandLists(currentIndex, ppCommandLists);
    }

    public ulong Signal(IFence fence, ulong value)
    {
        AssertNotDisposed();

        var d3d12Fence = fence as D3D12Fence;
        Debug.Assert(d3d12Fence != null, "Fence must be a D3D12Fence");

        ThrowIfFailed(pNativeObject->Signal(d3d12Fence.NativeObject, value));
        return value;
    }

    public void Wait(IFence fence, ulong value)
    {
        AssertNotDisposed();

        var d3d12Fence = fence as D3D12Fence;
        Debug.Assert(d3d12Fence != null, "Fence must be a D3D12Fence");

        ThrowIfFailed(pNativeObject->Wait(d3d12Fence.NativeObject, value));
    }

    internal void SetResourceDatabase(D3D12ResourceDatabase resourceDatabase)
    {
        _resourceDatabase = resourceDatabase;
    }

    public void UpdateTileMappings(Handle<GPUTexture> reservedTexture, ReadOnlySpan<TileMappingUpdate> updates)
    {
        UpdateTileMappingsInternal(reservedTexture.AsResource(), updates);
    }

    public void UpdateTileMappings(Handle<GPUBuffer> reservedBuffer, ReadOnlySpan<TileMappingUpdate> updates)
    {
        UpdateTileMappingsInternal(reservedBuffer.AsResource(), updates);
    }

    private void UpdateTileMappingsInternal(Handle<GPUResource> reservedResource, ReadOnlySpan<TileMappingUpdate> updates)
    {
        AssertNotDisposed();
        if (updates.IsEmpty || _resourceDatabase == null)
        {
            return;
        }

        var pResource = _resourceDatabase.GetResource(reservedResource);
        if (pResource == null)
        {
            return;
        }

        const int MAX_BATCH = 64;
        var pCoords = stackalloc D3D12_TILED_RESOURCE_COORDINATE[MAX_BATCH];
        var pRegionSizes = stackalloc D3D12_TILE_REGION_SIZE[MAX_BATCH];
        var pRangeFlags = stackalloc D3D12_TILE_RANGE_FLAGS[MAX_BATCH];
        var pHeapOffsets = stackalloc uint[MAX_BATCH];
        var pTileCounts = stackalloc uint[MAX_BATCH];

        var i = 0;
        while (i < updates.Length)
        {
            var currentHeapHandle = updates[i].IsNullMapping ? Handle<GPUResource>.Invalid : updates[i].Heap;
            ID3D12Heap* pHeap = null;
            var baseHeapTileOffset = 0u;

            if (currentHeapHandle.IsValid)
            {
                var heapRecord = _resourceDatabase.GetResourceRecord(currentHeapHandle);
                if (heapRecord.IsFailure || heapRecord.Value.isExternal || heapRecord.Value.resource.allocation.Get() == null)
                {
                    Logger.Error("UpdateTileMappings received an invalid physical heap handle.");
                    return;
                }

                var alloc = heapRecord.Value.resource.allocation.Get();
                pHeap = alloc->GetHeap();
                baseHeapTileOffset = (uint)(alloc->GetOffset() / 65536ul);
                if (pHeap == null)
                {
                    Logger.Error("UpdateTileMappings heap allocation does not have an ID3D12Heap.");
                    return;
                }
            }

            var batchCount = 0;
            while (i < updates.Length && batchCount < MAX_BATCH)
            {
                ref readonly var u = ref updates[i];
                var batchHeap = u.IsNullMapping ? Handle<GPUResource>.Invalid : u.Heap;
                if (batchHeap != currentHeapHandle)
                {
                    break;
                }

                pCoords[batchCount] = new D3D12_TILED_RESOURCE_COORDINATE
                {
                    X = u.TileX,
                    Y = u.TileY,
                    Z = 0,
                    Subresource = u.Subresource,
                };
                pRegionSizes[batchCount] = new D3D12_TILE_REGION_SIZE
                {
                    NumTiles = u.TileCount,
                    UseBox = 0,
                };

                if (u.IsNullMapping)
                {
                    pRangeFlags[batchCount] = D3D12_TILE_RANGE_FLAG_NULL;
                    pHeapOffsets[batchCount] = 0;
                }
                else
                {
                    pRangeFlags[batchCount] = u.ReuseSingleTile ? D3D12_TILE_RANGE_FLAG_REUSE_SINGLE_TILE : D3D12_TILE_RANGE_FLAG_NONE;
                    pHeapOffsets[batchCount] = baseHeapTileOffset + u.HeapTileOffset;
                }

                pTileCounts[batchCount] = u.TileCount;
                batchCount++;
                i++;
            }

            pNativeObject->UpdateTileMappings(
                pResource,
                (uint)batchCount,
                pCoords,
                pRegionSizes,
                pHeap,
                (uint)batchCount,
                pRangeFlags,
                pHeapOffsets,
                pTileCounts,
                D3D12_TILE_MAPPING_FLAG_NONE);
        }
    }
}
