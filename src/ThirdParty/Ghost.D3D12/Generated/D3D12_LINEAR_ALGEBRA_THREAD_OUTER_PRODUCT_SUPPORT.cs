namespace Ghost.D3D12;

public partial struct D3D12_LINEAR_ALGEBRA_THREAD_OUTER_PRODUCT_SUPPORT
{
    public D3D12_LINEAR_ALGEBRA_DATATYPE InputComponentType;

    public D3D12_LINEAR_ALGEBRA_DATATYPE ResultComponentType;

    [NativeTypeName("BOOL")]
    public int Supported;
}
