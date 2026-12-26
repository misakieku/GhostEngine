using Ghost.Core.Graphics;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.Engine.RenderPipeline;

[GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/SwBvhTypes.hlsl")]
internal struct SwBvhConstants
{
    public const uint SW_BVH_NODE_SIZE_BYTES = 64u;
    public const uint SW_BVH_LEAF_SIZE_BYTES = 16u;
    public const uint SW_INSTANCE_INFO_SIZE_BYTES = 128u;
    public const uint SW_PROXY_VERTEX_STRIDE_BYTES = 12u;
    public const uint SW_TRIANGLE_INDEX_BYTES = 12u;

    public const uint SW_HLBVH_GROUP_SIZE = 256u;
    public const uint SW_HLBVH_PRIMS_PER_THREAD = 8u;

    public const uint SW_RADIX_GROUP_SIZE = 256u;
    public const uint SW_RADIX_KEYS_PER_THREAD = 4u;
    public const uint SW_RADIX_NUM_BITS = 4u;
    public const uint SW_RADIX_NUM_BINS = 16u;

    public const uint SW_GLOBAL_STACK_SIZE = 64u;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SwTransform
{
    public float4 row0;
    public float4 row1;
    public float4 row2;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SwTransform FromFloat4x4(in float4x4 m)
    {
        return new SwTransform
        {
            row0 = new float4(m.c0.x, m.c1.x, m.c2.x, m.c3.x),
            row1 = new float4(m.c0.y, m.c1.y, m.c2.y, m.c3.y),
            row2 = new float4(m.c0.z, m.c1.z, m.c2.z, m.c3.z)
        };
    }
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct SwBvhNode
{
    public uint child0;
    public uint child1;
    public uint parent;
    public uint update;
    public fixed uint data[12];
}

[StructLayout(LayoutKind.Sequential)]
internal struct SwInstanceInfo
{
    public uint blasOffset;
    public uint blasLeavesOffset;
    public uint vertexBufferSrv;
    public uint vertexByteOffset;
    public uint instanceMask;
    public uint userInstanceId;
    public uint flags;
    public uint _pad0;
    public SwTransform worldToLocal;
    public SwTransform localToWorld;
}

internal static class SwBvhMath
{
    public const uint HLBVH_PRIMS_PER_GROUP = SwBvhConstants.SW_HLBVH_GROUP_SIZE * SwBvhConstants.SW_HLBVH_PRIMS_PER_THREAD;
    public const uint RADIX_KEYS_PER_GROUP = SwBvhConstants.SW_RADIX_GROUP_SIZE * SwBvhConstants.SW_RADIX_KEYS_PER_THREAD;
    public const uint RADIX_PADDING_DWORDS = RADIX_KEYS_PER_GROUP;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint CeilDivide(uint value, uint divisor) => (value + divisor - 1u) / divisor;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong GetScanScratchDwords(uint size)
    {
        if (size <= RADIX_KEYS_PER_GROUP)
        {
            return 0ul;
        }

        var level1 = CeilDivide(size, RADIX_KEYS_PER_GROUP);
        if (level1 <= RADIX_KEYS_PER_GROUP)
        {
            return level1;
        }

        var level2 = CeilDivide(level1, RADIX_KEYS_PER_GROUP);
        return level1 + level2;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong GetRadixSortScratchDwords(uint size)
    {
        var numHistogramValues = SwBvhConstants.SW_RADIX_NUM_BINS * CeilDivide(size, RADIX_KEYS_PER_GROUP);
        // Histogram + ping-pong temp keys/values + one-group padding for bounds-clamped dispatches + scan scratch
        return numHistogramValues + (2ul * size) + RADIX_PADDING_DWORDS + GetScanScratchDwords(numHistogramValues);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint GetBlasNodeCount(uint triangleCount) => Math.Max(triangleCount, 1u) - 1u + 1u;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint GetTlasNodeCount(uint instanceCount) => Math.Max(instanceCount, 2u) - 1u + 1u;
}

internal struct SwBlasScratchLayout
{
    public uint sortMemory;
    public uint primitiveRefs;
    public uint mortonCodes;
    public uint sortedPrimitiveRefs;
    public uint sortedMortonCodes;
    public uint aabb;
    public uint leafParents;
    public uint internalNodeRange;
    public uint totalDwords;

    public static SwBlasScratchLayout Create(uint triangleCount)
    {
        var layout = new SwBlasScratchLayout();
        layout.sortMemory = layout.Reserve((uint)Math.Max(SwBvhMath.GetRadixSortScratchDwords(triangleCount), triangleCount));
        layout.primitiveRefs = layout.Reserve(triangleCount);
        layout.mortonCodes = layout.Reserve(triangleCount);
        layout.sortedPrimitiveRefs = layout.Reserve(triangleCount);
        layout.sortedMortonCodes = layout.Reserve(triangleCount);
        layout.aabb = layout.Reserve(6u);

        layout.internalNodeRange = layout.primitiveRefs;
        layout.leafParents = layout.sortMemory;
        return layout;
    }

    private uint Reserve(uint dwords)
    {
        var offset = totalDwords;
        totalDwords += dwords;
        return offset;
    }
}

internal struct SwTlasScratchLayout
{
    public uint aabb;
    public uint mortonCodes;
    public uint primitiveRefs;
    public uint sortedMortonCodes;
    public uint sortedPrimitiveRefs;
    public uint sortMemory;
    public uint internalNodeRange;
    public uint totalDwords;

    public static SwTlasScratchLayout Create(uint instanceCount)
    {
        var layout = new SwTlasScratchLayout();
        layout.aabb = layout.Reserve(6u);
        layout.mortonCodes = layout.Reserve(instanceCount);
        layout.primitiveRefs = layout.Reserve(instanceCount);
        layout.sortedMortonCodes = layout.Reserve(instanceCount);
        layout.sortedPrimitiveRefs = layout.Reserve(instanceCount);
        layout.sortMemory = layout.Reserve((uint)SwBvhMath.GetRadixSortScratchDwords(instanceCount));

        layout.internalNodeRange = layout.mortonCodes;
        return layout;
    }

    private uint Reserve(uint dwords)
    {
        var offset = totalDwords;
        totalDwords += dwords;
        return offset;
    }
}
