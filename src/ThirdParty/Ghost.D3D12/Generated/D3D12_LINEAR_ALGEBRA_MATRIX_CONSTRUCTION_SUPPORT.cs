namespace Ghost.D3D12;

public partial struct D3D12_LINEAR_ALGEBRA_MATRIX_CONSTRUCTION_SUPPORT
{
    public D3D12_LINEAR_ALGEBRA_DATATYPE ComponentType;

    public D3D12_LINEAR_ALGEBRA_MATRIX_USE Use;

    public D3D12_LINEAR_ALGEBRA_MATRIX_SCOPE Scope;

    public uint WaveSize;

    public uint ThreadGroupSize;

    public D3D12_LINEAR_ALGEBRA_MATRIX_CONSTRUCTION_SHAPE Shape;

    [NativeTypeName("BOOL")]
    public int Supported;
}
