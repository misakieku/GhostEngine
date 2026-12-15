namespace Ghost.D3D12;

public partial struct D3D12_LINEAR_ALGEBRA_MATRIX_CONSTRUCTION_ENUMERATION_ENTRY
{
    public D3D12_LINEAR_ALGEBRA_DATATYPE ComponentType;

    public D3D12_LINEAR_ALGEBRA_MATRIX_USE Use;

    public D3D12_LINEAR_ALGEBRA_MATRIX_SCOPE Scope;

    public uint MinWaveSize;

    public uint MaxWaveSize;

    public uint MinThreadGroupSize;

    public uint MaxThreadGroupSize;

    public D3D12_LINEAR_ALGEBRA_MATRIX_CONSTRUCTION_SHAPE Shape;
}
