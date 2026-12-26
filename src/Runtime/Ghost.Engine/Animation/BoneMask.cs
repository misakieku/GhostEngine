using Ghost.Core.Animation;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;

namespace Ghost.Engine.Animation;

/// <summary>
/// Per-bone blend weight mask (0 = unaffected, 1 = full override/additive) used by layered blending and action slots.
/// </summary>
public struct BoneMask : IDisposable
{
    public UnsafeArray<float> weights;
    public int boneCount;

    public readonly bool IsCreated => weights.IsCreated && boneCount > 0;

    public readonly ReadOnlySpan<float> AsSpan() => weights.IsCreated ? weights.AsSpan().Slice(0, boneCount) : ReadOnlySpan<float>.Empty;

    /// <summary>
    /// Creates a mask enabling <paramref name="branchRootBoneName"/> and all of its descendants with <paramref name="weight"/>.
    /// </summary>
    public static BoneMask FromBranch(in Skeleton skeleton, string branchRootBoneName, float weight = 1.0f, AllocationHandle allocationHandle = default)
    {
        return FromBranch(in skeleton, AnimationNameHash.Hash(branchRootBoneName), weight, allocationHandle);
    }

    /// <summary>
    /// Creates a mask enabling the bone matching <paramref name="branchRootNameHash"/> and all of its descendants.
    /// </summary>
    public static BoneMask FromBranch(in Skeleton skeleton, ulong branchRootNameHash, float weight = 1.0f, AllocationHandle allocationHandle = default)
    {
        var alloc = allocationHandle.IsValid ? allocationHandle : AllocationHandle.Persistent;
        var count = skeleton.boneCount;
        var arr = new UnsafeArray<float>(Math.Max(1, count), alloc, AllocationOption.Clear);
        var rootIdx = skeleton.FindBoneIndex(branchRootNameHash);
        if (rootIdx >= 0)
        {
            var clamped = Math.Clamp(weight, 0.0f, 1.0f);
            arr[rootIdx] = clamped;
            // Topological order guarantees parentIndices[i] < i, so a single forward pass marks the entire subtree.
            for (var i = rootIdx + 1; i < count; i++)
            {
                var p = skeleton.parentIndices[i];
                if (p >= 0 && arr[p] > 0.0f)
                {
                    arr[i] = clamped;
                }
            }
        }

        return new BoneMask { weights = arr, boneCount = count };
    }

    /// <summary>
    /// Creates a mask from explicit per-bone weights (missing bones default to <paramref name="defaultWeight"/>).
    /// </summary>
    public static BoneMask FromWeights(int boneCount, ReadOnlySpan<float> sourceWeights, float defaultWeight = 0.0f, AllocationHandle allocationHandle = default)
    {
        var alloc = allocationHandle.IsValid ? allocationHandle : AllocationHandle.Persistent;
        var arr = new UnsafeArray<float>(Math.Max(1, boneCount), alloc);
        var clampedDefault = Math.Clamp(defaultWeight, 0.0f, 1.0f);
        for (var i = 0; i < boneCount; i++)
        {
            arr[i] = i < sourceWeights.Length ? Math.Clamp(sourceWeights[i], 0.0f, 1.0f) : clampedDefault;
        }

        return new BoneMask { weights = arr, boneCount = boneCount };
    }

    public void Dispose()
    {
        if (weights.IsCreated)
        {
            weights.Dispose();
        }
        boneCount = 0;
    }
}
