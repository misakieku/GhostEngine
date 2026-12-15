namespace Ghost.D3D12;

public partial struct D3D12_LINEAR_ALGEBRA_MATRIX_CONVERSION_DEST_INFO
{
    public uint DestSize;

    public D3D12_LINEAR_ALGEBRA_MATRIX_LAYOUT DestLayout;

    public uint DestStride;

    public uint NumRows;

    public uint NumColumns;

    public D3D12_LINEAR_ALGEBRA_DATATYPE DestDataType;
}
