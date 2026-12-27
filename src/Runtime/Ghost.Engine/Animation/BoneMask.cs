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

    /// <summary>
    /// Sets the blend weight for a single bone by name.
    /// </summary>
    public readonly void SetBoneWeight(in Skeleton skeleton, string boneName, float weight)
    {
        SetBoneWeight(in skeleton, AnimationNameHash.Hash(boneName), weight);
    }

    /// <summary>
    /// Sets the blend weight for a single bone by name hash.
    /// </summary>
    public readonly void SetBoneWeight(in Skeleton skeleton, ulong boneNameHash, float weight)
    {
        if (!IsCreated)
        {
            return;
        }

        var idx = skeleton.FindBoneIndex(boneNameHash);
        if ((uint)idx < (uint)boneCount)
        {
            weights[idx] = Math.Clamp(weight, 0.0f, 1.0f);
        }
    }

    /// <summary>
    /// Overrides the weight of <paramref name="branchRootBoneName"/> and all of its descendant bones.
    /// </summary>
    public readonly void SetBranchWeight(in Skeleton skeleton, string branchRootBoneName, float weight)
    {
        SetBranchWeight(in skeleton, AnimationNameHash.Hash(branchRootBoneName), weight);
    }

    /// <summary>
    /// Overrides the weight of the bone matching <paramref name="branchRootNameHash"/> and all of its descendant bones.
    /// </summary>
    public readonly void SetBranchWeight(in Skeleton skeleton, ulong branchRootNameHash, float weight)
    {
        if (!IsCreated)
        {
            return;
        }

        var rootIdx = skeleton.FindBoneIndex(branchRootNameHash);
        if ((uint)rootIdx >= (uint)boneCount)
        {
            return;
        }

        var clamped = Math.Clamp(weight, 0.0f, 1.0f);
        var count = Math.Min(boneCount, skeleton.boneCount);
        using var scope = AllocationManager.CreateStackScope();
        using var inBranch = new UnsafeArray<byte>(count, scope.AllocationHandle, AllocationOption.Clear);
        inBranch[rootIdx] = 1;
        weights[rootIdx] = clamped;

        for (var i = rootIdx + 1; i < count; i++)
        {
            var p = skeleton.parentIndices[i];
            if (p >= 0 && p < count && inBranch[p] != 0)
            {
                inBranch[i] = 1;
                weights[i] = clamped;
            }
        }
    }

    /// <summary>
    /// Smoothly feathers weights linearly along the ancestor chain from <paramref name="startBoneName"/> to <paramref name="endBoneName"/>
    /// (inclusive), and assigns <paramref name="endWeight"/> to all descendants of <paramref name="endBoneName"/>.
    /// </summary>
    public readonly bool BlendFeather(in Skeleton skeleton, string startBoneName, string endBoneName, float startWeight = 0.0f, float endWeight = 1.0f)
    {
        return BlendFeather(in skeleton, AnimationNameHash.Hash(startBoneName), AnimationNameHash.Hash(endBoneName), startWeight, endWeight);
    }

    /// <summary>
    /// Smoothly feathers weights linearly along the ancestor chain from <paramref name="startBoneHash"/> to <paramref name="endBoneHash"/>
    /// (inclusive), and assigns <paramref name="endWeight"/> to all descendants of <paramref name="endBoneHash"/>.
    /// </summary>
    public readonly bool BlendFeather(in Skeleton skeleton, ulong startBoneHash, ulong endBoneHash, float startWeight = 0.0f, float endWeight = 1.0f)
    {
        if (!IsCreated)
        {
            return false;
        }

        var startIdx = skeleton.FindBoneIndex(startBoneHash);
        var endIdx = skeleton.FindBoneIndex(endBoneHash);
        var count = Math.Min(boneCount, skeleton.boneCount);
        if ((uint)startIdx >= (uint)count || (uint)endIdx >= (uint)count)
        {
            return false;
        }

        var w0 = Math.Clamp(startWeight, 0.0f, 1.0f);
        var w1 = Math.Clamp(endWeight, 0.0f, 1.0f);

        // Walk upward from endIdx to startIdx to collect the chain.
        Span<int> chain = stackalloc int[64];
        var chainLen = 0;
        var cur = endIdx;
        var reachedStart = false;
        while (cur >= 0 && cur < count && chainLen < chain.Length)
        {
            chain[chainLen++] = cur;
            if (cur == startIdx)
            {
                reachedStart = true;
                break;
            }
            cur = skeleton.parentIndices[cur];
        }

        if (!reachedStart || chainLen == 0)
        {
            return false;
        }

        // chain[0] == endIdx, chain[chainLen - 1] == startIdx.
        SetBranchWeight(in skeleton, endBoneHash, w1);
        if (chainLen == 1)
        {
            weights[endIdx] = w1;
            return true;
        }

        for (var i = 0; i < chainLen; i++)
        {
            var t = 1.0f - (float)i / (chainLen - 1);
            weights[chain[i]] = w0 + (w1 - w0) * t;
        }

        return true;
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
