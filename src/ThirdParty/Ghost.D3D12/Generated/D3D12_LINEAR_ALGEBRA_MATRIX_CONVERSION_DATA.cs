namespace Ghost.D3D12;

public partial struct D3D12_LINEAR_ALGEBRA_MATRIX_CONVERSION_DATA
{
    [NativeTypeName("D3D12_GPU_VIRTUAL_ADDRESS")]
    public ulong DestVA;

    [NativeTypeName("D3D12_GPU_VIRTUAL_ADDRESS")]
    public ulong SrcVA;
}
