using Misaki.HighPerformance.Mathematics;
using Misaki.HighPerformance.Mathematics.Geometry;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.Graphics.RHI;

public static class RootSignatureLayout
{
    public const int PUSH_CONSTANT_SLOT = 0;
    public const int VIEW_DATA_CBV_SLOT = 1;
    public const int FRAME_DATA_CBV_SLOT = 2;

    public const int PASS_PROPERTIES_CBV_SLOT = 3;

    public const int ROOT_PARAMETER_COUNT = 4;
}

[StructLayout(LayoutKind.Explicit, Size = 16)]
public struct PushConstantsData
{
    public const uint NUM_32BITS_VALUE = 16u / sizeof(uint);

    [FieldOffset(0)]
    public uint userData0;
    [FieldOffset(4)]
    public uint userData1;
    [FieldOffset(8)]
    public uint userData2;
    [FieldOffset(12)]
    public uint userData3;

    public readonly ReadOnlySpan<uint> AsUInts()
    {
        return MemoryMarshal.CreateReadOnlySpan(ref Unsafe.AsRef(in userData0), (int)NUM_32BITS_VALUE);
    }
}