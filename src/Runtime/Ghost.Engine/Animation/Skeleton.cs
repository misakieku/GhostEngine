using Ghost.Core;
using Ghost.Core.Animation;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Animation;

/// <summary>
/// Runtime unmanaged skeleton asset loaded from a baked .gskel payload.
/// </summary>
public unsafe struct Skeleton : IDisposable
{
    public UnsafeArray<short> parentIndices;
    public UnsafeArray<ulong> nameHashes;
    public UnsafeArray<float3> refTranslations;
    public UnsafeArray<quaternion> refRotations;
    public UnsafeArray<float3> refScales;
    public UnsafeArray<float3x4> inverseBindMatrices;
    public UnsafeArray<TranslationRetargetMode> retargetModes;
    public UnsafeArray<BoneLocalBounds> boneLocalBounds;
    public UnsafeArray<SkeletonSocketDef> sockets;

    public int boneCount;
    public int socketCount;
    public int pelvisBoneIndex;
    public float pelvisRestHeight;

    public readonly bool IsCreated => parentIndices.IsCreated && boneCount > 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly int FindBoneIndex(ulong nameHash)
    {
        for (var i = 0; i < boneCount; i++)
        {
            if (nameHashes[i] == nameHash)
            {
                return i;
            }
        }
        return -1;
    }

    public readonly int FindBoneIndex(string boneName)
    {
        return FindBoneIndex(AnimationNameHash.Hash(boneName));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly int FindSocketIndex(ulong nameHash)
    {
        for (var i = 0; i < socketCount; i++)
        {
            if (sockets[i].nameHash == nameHash)
            {
                return i;
            }
        }
        return -1;
    }

    public readonly int FindSocketIndex(string socketName)
    {
        return FindSocketIndex(AnimationNameHash.Hash(socketName));
    }

    public static Result<Skeleton> LoadFromBytes(ReadOnlySpan<byte> data, AllocationHandle allocationHandle)
    {
        if (data.Length < sizeof(SkeletonContentHeader))
        {
            return Result.Failure<Skeleton>("Skeleton payload is smaller than SkeletonContentHeader.");
        }

        var header = MemoryMarshal.Read<SkeletonContentHeader>(data);
        if (header.magic != SkeletonContentHeader.MAGIC || header.version != SkeletonContentHeader.VERSION)
        {
            return Result.Failure<Skeleton>($"Unsupported skeleton format 0x{header.magic:X8} v{header.version}.");
        }

        if (header.boneCount <= 0)
        {
            return Result.Failure<Skeleton>("Skeleton has zero bones.");
        }

        var n = header.boneCount;
        var sCount = Math.Max(0, header.socketCount);

        static bool ValidateSlice(long offset, long byteLen, int totalLen)
        {
            return offset >= 0 && byteLen >= 0 && offset <= totalLen && byteLen <= totalLen - offset;
        }

        if (!ValidateSlice(header.parentIndicesOffset, (long)n * sizeof(short), data.Length) ||
            !ValidateSlice(header.nameHashesOffset, (long)n * sizeof(ulong), data.Length) ||
            !ValidateSlice(header.refTranslationsOffset, (long)n * sizeof(float3), data.Length) ||
            !ValidateSlice(header.refRotationsOffset, (long)n * sizeof(quaternion), data.Length) ||
            !ValidateSlice(header.refScalesOffset, (long)n * sizeof(float3), data.Length) ||
            !ValidateSlice(header.inverseBindMatricesOffset, (long)n * sizeof(float3x4), data.Length) ||
            !ValidateSlice(header.retargetModesOffset, n, data.Length) ||
            !ValidateSlice(header.boneLocalBoundsOffset, (long)n * sizeof(BoneLocalBounds), data.Length) ||
            !ValidateSlice(header.socketsOffset, (long)sCount * sizeof(SkeletonSocketDef), data.Length))
        {
            return Result.Failure<Skeleton>("Skeleton payload contains out-of-range section offsets.");
        }

        var skel = new Skeleton
        {
            parentIndices = new UnsafeArray<short>(n, allocationHandle),
            nameHashes = new UnsafeArray<ulong>(n, allocationHandle),
            refTranslations = new UnsafeArray<float3>(n, allocationHandle),
            refRotations = new UnsafeArray<quaternion>(n, allocationHandle),
            refScales = new UnsafeArray<float3>(n, allocationHandle),
            inverseBindMatrices = new UnsafeArray<float3x4>(n, allocationHandle),
            retargetModes = new UnsafeArray<TranslationRetargetMode>(n, allocationHandle),
            boneLocalBounds = new UnsafeArray<BoneLocalBounds>(n, allocationHandle),
            sockets = sCount > 0 ? new UnsafeArray<SkeletonSocketDef>(sCount, allocationHandle) : default,
            boneCount = n,
            socketCount = sCount,
            pelvisBoneIndex = header.pelvisBoneIndex,
            pelvisRestHeight = header.pelvisRestHeight > 1e-4f ? header.pelvisRestHeight : 1.0f,
        };

        data.Slice((int)header.parentIndicesOffset, n * sizeof(short)).CopyTo(MemoryMarshal.AsBytes(skel.parentIndices.AsSpan()));
        data.Slice((int)header.nameHashesOffset, n * sizeof(ulong)).CopyTo(MemoryMarshal.AsBytes(skel.nameHashes.AsSpan()));
        data.Slice((int)header.refTranslationsOffset, n * sizeof(float3)).CopyTo(MemoryMarshal.AsBytes(skel.refTranslations.AsSpan()));
        data.Slice((int)header.refRotationsOffset, n * sizeof(quaternion)).CopyTo(MemoryMarshal.AsBytes(skel.refRotations.AsSpan()));
        data.Slice((int)header.refScalesOffset, n * sizeof(float3)).CopyTo(MemoryMarshal.AsBytes(skel.refScales.AsSpan()));
        data.Slice((int)header.inverseBindMatricesOffset, n * sizeof(float3x4)).CopyTo(MemoryMarshal.AsBytes(skel.inverseBindMatrices.AsSpan()));
        data.Slice((int)header.retargetModesOffset, n).CopyTo(MemoryMarshal.AsBytes(skel.retargetModes.AsSpan()));
        data.Slice((int)header.boneLocalBoundsOffset, n * sizeof(BoneLocalBounds)).CopyTo(MemoryMarshal.AsBytes(skel.boneLocalBounds.AsSpan()));

        if (sCount > 0)
        {
            data.Slice((int)header.socketsOffset, sCount * sizeof(SkeletonSocketDef)).CopyTo(MemoryMarshal.AsBytes(skel.sockets.AsSpan()));
        }

        return Result.Success(skel);
    }

    public void Dispose()
    {
        parentIndices.Dispose();
        nameHashes.Dispose();
        refTranslations.Dispose();
        refRotations.Dispose();
        refScales.Dispose();
        inverseBindMatrices.Dispose();
        retargetModes.Dispose();
        boneLocalBounds.Dispose();
        sockets.Dispose();
        boneCount = 0;
        socketCount = 0;
    }
}
