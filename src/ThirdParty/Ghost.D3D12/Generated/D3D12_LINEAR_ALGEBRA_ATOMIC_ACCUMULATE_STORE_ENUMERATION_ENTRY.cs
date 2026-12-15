namespace Ghost.D3D12;

public partial struct D3D12_LINEAR_ALGEBRA_ATOMIC_ACCUMULATE_STORE_ENUMERATION_ENTRY
{
    public D3D12_LINEAR_ALGEBRA_DATATYPE ComponentType;

    [NativeTypeName("BOOL")]
    public int RWByteAddressBufferSupported;

    [NativeTypeName("BOOL")]
    public int GroupSharedSupported;
}
