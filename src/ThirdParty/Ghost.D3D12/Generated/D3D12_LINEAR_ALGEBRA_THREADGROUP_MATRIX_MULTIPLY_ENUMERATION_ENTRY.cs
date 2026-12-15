namespace Ghost.D3D12;

public partial struct D3D12_LINEAR_ALGEBRA_THREADGROUP_MATRIX_MULTIPLY_ENUMERATION_ENTRY
{
    public uint MinWaveSize;

    public uint MaxWaveSize;

    public D3D12_LINEAR_ALGEBRA_DATATYPE MatrixAComponentType;

    public D3D12_LINEAR_ALGEBRA_DATATYPE MatrixBComponentType;

    public D3D12_LINEAR_ALGEBRA_DATATYPE AccumulatorComponentType;

    public D3D12_LINEAR_ALGEBRA_MULTIPLICATION_SUPPORT_FLAGS SupportFlags;

    public D3D12_LINEAR_ALGEBRA_MATRIX_SHAPE Shape;

    public uint MinThreadGroupSize;

    public uint MaxThreadGroupSize;

    public uint PreferredThreadGroupSize;
}
