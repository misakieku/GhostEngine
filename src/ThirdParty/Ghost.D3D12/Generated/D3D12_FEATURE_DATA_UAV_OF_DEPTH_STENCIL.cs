namespace Ghost.D3D12;

public partial struct D3D12_FEATURE_DATA_UAV_OF_DEPTH_STENCIL
{
    [NativeTypeName("BOOL")]
    public int UAVOfDepthStencilSupported;

    [NativeTypeName("BOOL")]
    public int D32S8Interleaved;
}
