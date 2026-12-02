using Ghost.Graphics.RHI;

namespace Ghost.Graphics.D3D12;

/// <summary>
/// D3D12 implementation of a GPU timestamp query heap.
/// </summary>
internal sealed unsafe class D3D12TimestampQueryHeap : D3D12Object<ID3D12QueryHeap>, IGpuQueryHeap
{
    public uint Capacity
    {
        get;
    }

    private static ID3D12QueryHeap* CreateHeap(D3D12RenderDevice device, uint count)
    {
        var desc = new D3D12_QUERY_HEAP_DESC
        {
            Type = D3D12_QUERY_HEAP_TYPE.D3D12_QUERY_HEAP_TYPE_TIMESTAMP,
            Count = count,
            NodeMask = 0u,
        };

        ID3D12QueryHeap* pHeap = default;
        ThrowIfFailed(device.NativeObject.Get()->CreateQueryHeap(&desc, __uuidof(pHeap), (void**)&pHeap));
        return pHeap;
    }

    public D3D12TimestampQueryHeap(D3D12RenderDevice device, uint count)
        : base(CreateHeap(device, count))
    {
        Capacity = count;
    }
}
