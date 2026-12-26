using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Engine.RenderPipeline;

public sealed unsafe partial class GhostRenderPayload
{
    public struct SkinInstanceUpdate
    {
        public uint skinInstanceIndex;
        public SkinInstanceData data;
    }

    public struct SkinBoneMatrixUpload
    {
        public uint dstBoneOffset;
        public uint srcMatrixIndex;
        public uint boneCount;
    }

    private readonly Lock _skinLock = new();
    private UnsafeList<SkinInstanceUpdate> _skinInstanceUpdates;
    private UnsafeList<SkinBoneMatrixUpload> _skinBoneUploads;
    private UnsafeList<float3x4> _skinBoneMatrices;

    internal ReadOnlySpan<SkinInstanceUpdate> SkinInstanceUpdates => _skinInstanceUpdates.IsCreated ? _skinInstanceUpdates.AsSpan() : ReadOnlySpan<SkinInstanceUpdate>.Empty;
    internal ReadOnlySpan<SkinBoneMatrixUpload> SkinBoneMatrixUploads => _skinBoneUploads.IsCreated ? _skinBoneUploads.AsSpan() : ReadOnlySpan<SkinBoneMatrixUpload>.Empty;
    internal ReadOnlySpan<float3x4> SkinBoneMatrices => _skinBoneMatrices.IsCreated ? _skinBoneMatrices.AsSpan() : ReadOnlySpan<float3x4>.Empty;

    private void InitializeSkinning()
    {
        _skinInstanceUpdates = new UnsafeList<SkinInstanceUpdate>(32, AllocationHandle.Persistent);
        _skinBoneUploads = new UnsafeList<SkinBoneMatrixUpload>(32, AllocationHandle.Persistent);
        _skinBoneMatrices = new UnsafeList<float3x4>(2048, AllocationHandle.Persistent);
    }

    /// <summary>
    /// Allocates a persistent GPU skin instance slot and double-buffered bone palette range.
    /// </summary>
    public bool AllocateSkinInstance(int boneCount, out uint skinInstanceIndex, out uint boneBaseOffset)
    {
        return _renderPipeline.GPUSkinManager.AllocateSkinInstance(boneCount, out skinInstanceIndex, out boneBaseOffset);
    }

    /// <summary>
    /// Releases a previously allocated GPU skin instance slot and its bone palette range.
    /// </summary>
    public void ReleaseSkinInstance(uint skinInstanceIndex)
    {
        _renderPipeline.GPUSkinManager.ReleaseSkinInstance(skinInstanceIndex);
    }

    /// <summary>
    /// Enqueues a skin instance descriptor update and bone matrix range upload for this frame. Thread-safe.
    /// </summary>
    public void EnqueueSkinUpdate(uint skinInstanceIndex, in SkinInstanceData data, uint dstBoneOffset, ReadOnlySpan<float3x4> matrices, bool duplicateToSecondBuffer = false, uint secondBoneOffset = 0u)
    {
        lock (_skinLock)
        {
            _skinInstanceUpdates.Add(new SkinInstanceUpdate { skinInstanceIndex = skinInstanceIndex, data = data });

            if (!matrices.IsEmpty)
            {
                var srcIndex = (uint)_skinBoneMatrices.Count;
                _skinBoneMatrices.AddRange(matrices);
                _skinBoneUploads.Add(new SkinBoneMatrixUpload
                {
                    dstBoneOffset = dstBoneOffset,
                    srcMatrixIndex = srcIndex,
                    boneCount = (uint)matrices.Length,
                });

                if (duplicateToSecondBuffer)
                {
                    _skinBoneUploads.Add(new SkinBoneMatrixUpload
                    {
                        dstBoneOffset = secondBoneOffset,
                        srcMatrixIndex = srcIndex,
                        boneCount = (uint)matrices.Length,
                    });
                }
            }
        }
    }

    private void ResetSkinning()
    {
        if (_skinInstanceUpdates.IsCreated)
        {
            _skinInstanceUpdates.Clear();
        }
        if (_skinBoneUploads.IsCreated)
        {
            _skinBoneUploads.Clear();
        }
        if (_skinBoneMatrices.IsCreated)
        {
            _skinBoneMatrices.Clear();
        }
    }

    private void DisposeSkinning()
    {
        _skinInstanceUpdates.Dispose();
        _skinBoneUploads.Dispose();
        _skinBoneMatrices.Dispose();
    }
}
