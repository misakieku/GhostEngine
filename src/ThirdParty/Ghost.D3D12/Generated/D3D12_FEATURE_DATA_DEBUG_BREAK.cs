namespace Ghost.D3D12;

public partial struct D3D12_FEATURE_DATA_DEBUG_BREAK
{
    [NativeTypeName("BOOL")]
    public int HaltSupported;

    [NativeTypeName("BOOL")]
    public int LiveDebuggingSupported;

    [NativeTypeName("BOOL")]
    public int CpuSupported;
}
