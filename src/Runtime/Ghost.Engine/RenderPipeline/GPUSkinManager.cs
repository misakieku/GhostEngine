using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.InteropServices;

namespace Ghost.Engine.RenderPipeline;

[GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/SkinningConstants.hlsl")]
public struct SkinningConstants
{
    public const uint MESH_FLAG_SKINNED = (1u << 0);
    public const uint MESH_FLAG_SKIN_16BIT_BONES = (1u << 1);
    public const uint MESH_FLAG_HAS_SKINNED_BONES = (1u << 2);
    public const uint INVALID_SKIN_INSTANCE = 0xFFFFFFFFu;
    public const uint SKINNED_BONE_INVALID = 0xFFFFu;
    public const uint SKINNED_MESHLET_MAX_BONES = 8u;
    public const uint PAGE_HEADER_SKINNED_BONES_OFFSET_BYTE = 28u;
    public const uint SKIN_RT_PROXY_GROUP_SIZE = 64u;

    static SkinningConstants()
    {
        Logger.DebugAssert(MESH_FLAG_SKINNED == (uint)MeshFlags.Skinned);
        Logger.DebugAssert(MESH_FLAG_SKIN_16BIT_BONES == (uint)MeshFlags.Skin16BitBones);
        Logger.DebugAssert(MESH_FLAG_HAS_SKINNED_BONES == (uint)MeshFlags.HasSkinnedBoneInfluences);
        Logger.DebugAssert(INVALID_SKIN_INSTANCE == GPUSkinManager.INVALID_SKIN_INSTANCE);
        Logger.DebugAssert(SKINNED_BONE_INVALID == SkinnedMeshletBones.INVALID_BONE);
        Logger.DebugAssert(SKINNED_MESHLET_MAX_BONES == (uint)SkinnedMeshletBones.MAX_BONES);
        Logger.DebugAssert(PAGE_HEADER_SKINNED_BONES_OFFSET_BYTE == PageHeader.SKINNED_BONES_OFFSET_BYTE);
    }
}

[GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/GhostRenderPipeline.hlsl")]
[StructLayout(LayoutKind.Sequential, Pack = 4, Size = 48)]
public struct SkinInstanceData
{
    public uint currBonePaletteOffset;
    public uint prevBonePaletteOffset;
    public float3 dynamicBoundsMin;
    public float boundsInflation;
    public float3 dynamicBoundsMax;
    public uint flags;
    public uint _pad0;
    public uint _pad1;
}

/// <summary>
/// Manages persistent GPU skinning buffers: per-instance <see cref="SkinInstanceData"/> and double-buffered global <see cref="float3x4"/> bone palette.
/// </summary>
internal sealed unsafe class GPUSkinManager : IDisposable
{
    public const uint INVALID_SKIN_INSTANCE = uint.MaxValue;

    private struct BoneRange
    {
        public uint offset;
        public uint count;
    }

    private readonly IResourceAllocator _resourceAllocator;
    private readonly IResourceDatabase _resourceDatabase;
    private readonly Lock _lock = new();

    private Handle<GPUBuffer> _skinInstanceBuffer;
    private Handle<GPUBuffer> _bonePaletteBuffer;

    private uint _skinCapacity;
    private uint _skinAllocatedCount;
    private uint _boneCapacity;
    private uint _boneHighWaterMark;

    private UnsafeList<uint> _freeSkinIndices;
    private UnsafeList<BoneRange> _skinBoneRanges;
    private UnsafeList<BoneRange> _freeBoneRanges;
    private UnsafeList<ulong> _skinUploadVersions;
    private ulong _uploadSequence;
    private bool _disposed;

    public uint SkinInstanceBufferSrvIndex => _skinInstanceBuffer.IsValid ? _resourceDatabase.GetBindlessIndex(_skinInstanceBuffer.AsResource()) : RHIUtility.INVALID_BINDLESS_INDEX;
    public uint BonePaletteBufferSrvIndex => _bonePaletteBuffer.IsValid ? _resourceDatabase.GetBindlessIndex(_bonePaletteBuffer.AsResource()) : RHIUtility.INVALID_BINDLESS_INDEX;

    public GPUSkinManager(IResourceAllocator resourceAllocator, IResourceDatabase resourceDatabase, uint initialSkinInstances = 64, uint initialBoneMatrices = 4096)
    {
        _resourceAllocator = resourceAllocator;
        _resourceDatabase = resourceDatabase;

        _skinCapacity = Math.Max(initialSkinInstances, 16u);
        _boneCapacity = Math.Max(initialBoneMatrices, 256u);

        _skinInstanceBuffer = CreateStructuredBuffer(_skinCapacity * (ulong)sizeof(SkinInstanceData), (uint)sizeof(SkinInstanceData), "SkinInstanceBuffer");
        _bonePaletteBuffer = CreateStructuredBuffer(_boneCapacity * (ulong)sizeof(float3x4), (uint)sizeof(float3x4), "BonePaletteBuffer");

        _freeSkinIndices = new UnsafeList<uint>(32, AllocationHandle.Persistent);
        _skinBoneRanges = new UnsafeList<BoneRange>((int)_skinCapacity, AllocationHandle.Persistent);
        _freeBoneRanges = new UnsafeList<BoneRange>(32, AllocationHandle.Persistent);
        _skinUploadVersions = new UnsafeList<ulong>((int)_skinCapacity, AllocationHandle.Persistent);
    }

    public ulong GetSkinUploadVersion(uint skinInstanceIndex)
    {
        lock (_lock)
        {
            return (int)skinInstanceIndex < _skinUploadVersions.Count ? _skinUploadVersions[(int)skinInstanceIndex] : 0ul;
        }
    }

    private Handle<GPUBuffer> CreateStructuredBuffer(ulong sizeBytes, uint stride, string name)
    {
        var desc = new BufferDesc
        {
            Size = sizeBytes,
            Stride = stride,
            Usage = BufferUsage.Structured | BufferUsage.ShaderResource,
            HeapType = HeapType.Default,
        };
        var buf = _resourceAllocator.CreateBuffer(in desc, name);
        Logger.DebugAssert(buf.IsValid, $"Failed to create {name}.");
        return buf;
    }

    /// <summary>
    /// Allocates a <see cref="SkinInstanceData"/> slot and a contiguous double-buffered block of <c>2 * boneCount</c> matrices in the global bone palette.
    /// </summary>
    public bool AllocateSkinInstance(int boneCount, out uint skinInstanceIndex, out uint boneBaseOffset)
    {
        if (boneCount <= 0)
        {
            skinInstanceIndex = INVALID_SKIN_INSTANCE;
            boneBaseOffset = 0u;
            return false;
        }

        var doubleBoneCount = (uint)(boneCount * 2);

        lock (_lock)
        {
            if (_freeSkinIndices.Count > 0)
            {
                var last = _freeSkinIndices.Count - 1;
                skinInstanceIndex = _freeSkinIndices[last];
                _freeSkinIndices.UnsafeSetCount(last);
            }
            else
            {
                skinInstanceIndex = _skinAllocatedCount++;
            }

            if ((int)skinInstanceIndex >= _skinBoneRanges.Count)
            {
                var newCount = (int)skinInstanceIndex + 1;
                if (newCount > _skinBoneRanges.Capacity)
                {
                    _skinBoneRanges.Resize(Math.Max(newCount, _skinBoneRanges.Capacity * 2));
                }
                _skinBoneRanges.UnsafeSetCount(newCount);
            }

            if ((int)skinInstanceIndex >= _skinUploadVersions.Count)
            {
                var oldCount = _skinUploadVersions.Count;
                var newCount = (int)skinInstanceIndex + 1;
                if (newCount > _skinUploadVersions.Capacity)
                {
                    _skinUploadVersions.Resize(Math.Max(newCount, _skinUploadVersions.Capacity * 2));
                }
                _skinUploadVersions.UnsafeSetCount(newCount);
                _skinUploadVersions.AsSpan().Slice(oldCount, newCount - oldCount).Clear();
            }

            // First-fit reuse from sorted coalesced free bone ranges
            var foundIdx = -1;
            for (var i = 0; i < _freeBoneRanges.Count; i++)
            {
                if (_freeBoneRanges[i].count >= doubleBoneCount)
                {
                    foundIdx = i;
                    break;
                }
            }

            if (foundIdx >= 0)
            {
                var range = _freeBoneRanges[foundIdx];
                boneBaseOffset = range.offset;
                if (range.count > doubleBoneCount)
                {
                    _freeBoneRanges[foundIdx] = new BoneRange { offset = range.offset + doubleBoneCount, count = range.count - doubleBoneCount };
                }
                else
                {
                    var remaining = _freeBoneRanges.Count - 1 - foundIdx;
                    if (remaining > 0)
                    {
                        _freeBoneRanges.AsSpan().Slice(foundIdx + 1, remaining).CopyTo(_freeBoneRanges.AsSpan().Slice(foundIdx, remaining));
                    }
                    _freeBoneRanges.UnsafeSetCount(_freeBoneRanges.Count - 1);
                }
            }
            else
            {
                boneBaseOffset = _boneHighWaterMark;
                _boneHighWaterMark += doubleBoneCount;
            }

            _skinBoneRanges[(int)skinInstanceIndex] = new BoneRange { offset = boneBaseOffset, count = doubleBoneCount };
            _skinUploadVersions[(int)skinInstanceIndex] = 0ul;
            return true;
        }
    }

    public void ReleaseSkinInstance(uint skinInstanceIndex)
    {
        if (skinInstanceIndex == INVALID_SKIN_INSTANCE)
        {
            return;
        }

        lock (_lock)
        {
            if (skinInstanceIndex >= _skinAllocatedCount || (int)skinInstanceIndex >= _skinBoneRanges.Count)
            {
                return;
            }

            var range = _skinBoneRanges[(int)skinInstanceIndex];
            if (range.count > 0u)
            {
                InsertAndCoalesceFreeRangeLocked(range);
                _skinBoneRanges[(int)skinInstanceIndex] = default;
            }

            if ((int)skinInstanceIndex < _skinUploadVersions.Count)
            {
                _skinUploadVersions[(int)skinInstanceIndex] = 0ul;
            }

            _freeSkinIndices.Add(skinInstanceIndex);
        }
    }

    private void InsertAndCoalesceFreeRangeLocked(BoneRange range)
    {
        // Insert keeping _freeBoneRanges sorted by offset and coalesce adjacent blocks.
        var insertIdx = 0;
        while (insertIdx < _freeBoneRanges.Count && _freeBoneRanges[insertIdx].offset < range.offset)
        {
            insertIdx++;
        }

        var mergePrev = insertIdx > 0 && (_freeBoneRanges[insertIdx - 1].offset + _freeBoneRanges[insertIdx - 1].count == range.offset);
        var mergeNext = insertIdx < _freeBoneRanges.Count && (range.offset + range.count == _freeBoneRanges[insertIdx].offset);

        if (mergePrev && mergeNext)
        {
            var prev = _freeBoneRanges[insertIdx - 1];
            var next = _freeBoneRanges[insertIdx];
            _freeBoneRanges[insertIdx - 1] = new BoneRange { offset = prev.offset, count = prev.count + range.count + next.count };
            var remaining = _freeBoneRanges.Count - 1 - insertIdx;
            if (remaining > 0)
            {
                _freeBoneRanges.AsSpan().Slice(insertIdx + 1, remaining).CopyTo(_freeBoneRanges.AsSpan().Slice(insertIdx, remaining));
            }
            _freeBoneRanges.UnsafeSetCount(_freeBoneRanges.Count - 1);
        }
        else if (mergePrev)
        {
            var prev = _freeBoneRanges[insertIdx - 1];
            _freeBoneRanges[insertIdx - 1] = new BoneRange { offset = prev.offset, count = prev.count + range.count };
        }
        else if (mergeNext)
        {
            var next = _freeBoneRanges[insertIdx];
            _freeBoneRanges[insertIdx] = new BoneRange { offset = range.offset, count = range.count + next.count };
        }
        else
        {
            var oldCount = _freeBoneRanges.Count;
            _freeBoneRanges.Add(default);
            var tail = oldCount - insertIdx;
            if (tail > 0)
            {
                _freeBoneRanges.AsSpan().Slice(insertIdx, tail).CopyTo(_freeBoneRanges.AsSpan().Slice(insertIdx + 1, tail));
            }
            _freeBoneRanges[insertIdx] = range;
        }

        // Reclaim tail free range back into _boneHighWaterMark when possible.
        while (_freeBoneRanges.Count > 0)
        {
            var lastIdx = _freeBoneRanges.Count - 1;
            var last = _freeBoneRanges[lastIdx];
            if (last.offset + last.count == _boneHighWaterMark)
            {
                _boneHighWaterMark = last.offset;
                _freeBoneRanges.UnsafeSetCount(lastIdx);
            }
            else
            {
                break;
            }
        }
    }

    public void UploadSkinUpdates(ICommandBuffer cmd, ResourceManager resourceManager, GhostRenderPayload payload)
    {
        var skinUpdates = payload.SkinInstanceUpdates;
        var boneUploads = payload.SkinBoneMatrixUploads;
        var boneMatrices = payload.SkinBoneMatrices;

        if (skinUpdates.Length == 0 && boneUploads.Length == 0)
        {
            return;
        }

        ResizeBuffersIfNeeded(cmd);

        var skinStageBytes = (ulong)skinUpdates.Length * (ulong)sizeof(SkinInstanceData);
        var boneStageBytes = (ulong)boneMatrices.Length * (ulong)sizeof(float3x4);
        var alignedSkinBytes = (skinStageBytes + 15ul) & ~15ul;
        var totalStageBytes = alignedSkinBytes + boneStageBytes;
        if (totalStageBytes == 0ul)
        {
            return;
        }

        var stageDesc = new BufferDesc
        {
            Size = totalStageBytes,
            Stride = 16,
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource,
            HeapType = HeapType.Upload,
        };
        var stageBuffer = resourceManager.CreateTransientBuffer(in stageDesc, "SkinUploadStaging");
        var pStage = (byte*)_resourceDatabase.MapResource(stageBuffer.AsResource(), 0, null);

        if (skinUpdates.Length > 0)
        {
            var pDstSkin = (SkinInstanceData*)pStage;
            lock (_lock)
            {
                _uploadSequence++;
                var seq = _uploadSequence;
                for (var i = 0; i < skinUpdates.Length; i++)
                {
                    pDstSkin[i] = skinUpdates[i].data;
                    var sIdx = (int)skinUpdates[i].skinInstanceIndex;
                    if (sIdx >= 0 && sIdx < _skinUploadVersions.Count)
                    {
                        _skinUploadVersions[sIdx] = seq;
                    }
                }
            }
        }

        if (boneMatrices.Length > 0)
        {
            var pDstBones = (float3x4*)(pStage + alignedSkinBytes);
            fixed (float3x4* pSrcBones = boneMatrices)
            {
                Buffer.MemoryCopy(pSrcBones, pDstBones, boneStageBytes, boneStageBytes);
            }
        }

        _resourceDatabase.UnmapResource(stageBuffer.AsResource(), 0, null);

        var copySkin = skinUpdates.Length > 0;
        var copyBones = boneUploads.Length > 0;

        if (copySkin && copyBones)
        {
            cmd.Barrier(
                BarrierDesc.Buffer(_skinInstanceBuffer, BarrierSync.AllShading, BarrierSync.Copy, BarrierAccess.ShaderResource, BarrierAccess.CopyDest),
                BarrierDesc.Buffer(_bonePaletteBuffer, BarrierSync.AllShading, BarrierSync.Copy, BarrierAccess.ShaderResource, BarrierAccess.CopyDest));
        }
        else if (copySkin)
        {
            cmd.Barrier(BarrierDesc.Buffer(_skinInstanceBuffer, BarrierSync.AllShading, BarrierSync.Copy, BarrierAccess.ShaderResource, BarrierAccess.CopyDest));
        }
        else if (copyBones)
        {
            cmd.Barrier(BarrierDesc.Buffer(_bonePaletteBuffer, BarrierSync.AllShading, BarrierSync.Copy, BarrierAccess.ShaderResource, BarrierAccess.CopyDest));
        }

        for (var i = 0; i < skinUpdates.Length; i++)
        {
            var dstOffset = (ulong)skinUpdates[i].skinInstanceIndex * (ulong)sizeof(SkinInstanceData);
            var srcOffset = (ulong)i * (ulong)sizeof(SkinInstanceData);
            cmd.CopyBuffer(_skinInstanceBuffer, stageBuffer, dstOffset, srcOffset, (ulong)sizeof(SkinInstanceData));
        }

        for (var i = 0; i < boneUploads.Length; i++)
        {
            ref readonly var upload = ref boneUploads[i];
            if (upload.boneCount == 0u)
            {
                continue;
            }

            var dstOffset = (ulong)upload.dstBoneOffset * (ulong)sizeof(float3x4);
            var srcOffset = alignedSkinBytes + (ulong)upload.srcMatrixIndex * (ulong)sizeof(float3x4);
            var bytes = (ulong)upload.boneCount * (ulong)sizeof(float3x4);
            cmd.CopyBuffer(_bonePaletteBuffer, stageBuffer, dstOffset, srcOffset, bytes);
        }

        if (copySkin && copyBones)
        {
            cmd.Barrier(
                BarrierDesc.Buffer(_skinInstanceBuffer, BarrierSync.Copy, BarrierSync.AllShading, BarrierAccess.CopyDest, BarrierAccess.ShaderResource),
                BarrierDesc.Buffer(_bonePaletteBuffer, BarrierSync.Copy, BarrierSync.AllShading, BarrierAccess.CopyDest, BarrierAccess.ShaderResource));
        }
        else if (copySkin)
        {
            cmd.Barrier(BarrierDesc.Buffer(_skinInstanceBuffer, BarrierSync.Copy, BarrierSync.AllShading, BarrierAccess.CopyDest, BarrierAccess.ShaderResource));
        }
        else if (copyBones)
        {
            cmd.Barrier(BarrierDesc.Buffer(_bonePaletteBuffer, BarrierSync.Copy, BarrierSync.AllShading, BarrierAccess.CopyDest, BarrierAccess.ShaderResource));
        }
    }

    private void ResizeBuffersIfNeeded(ICommandBuffer cmd)
    {
        uint neededSkin;
        uint neededBones;
        lock (_lock)
        {
            neededSkin = _skinAllocatedCount;
            neededBones = _boneHighWaterMark;
        }

        if (neededSkin > _skinCapacity)
        {
            var newCap = Math.Max(_skinCapacity * 2u, neededSkin);
            var newBuf = CreateStructuredBuffer(newCap * (ulong)sizeof(SkinInstanceData), (uint)sizeof(SkinInstanceData), "SkinInstanceBuffer_Resized");
            if (_skinCapacity > 0u)
            {
                cmd.Barrier(BarrierDesc.Buffer(_skinInstanceBuffer, BarrierSync.AllShading, BarrierSync.Copy, BarrierAccess.ShaderResource, BarrierAccess.CopySource));
                cmd.CopyBuffer(newBuf, _skinInstanceBuffer, 0, 0, _skinCapacity * (ulong)sizeof(SkinInstanceData));
                cmd.Barrier(BarrierDesc.Buffer(newBuf, BarrierSync.Copy, BarrierSync.AllShading, BarrierAccess.CopyDest, BarrierAccess.ShaderResource));
            }
            _resourceDatabase.ReleaseResource(_skinInstanceBuffer.AsResource());
            _skinInstanceBuffer = newBuf;
            _skinCapacity = newCap;
        }

        if (neededBones > _boneCapacity)
        {
            var newCap = Math.Max(_boneCapacity * 2u, neededBones);
            var newBuf = CreateStructuredBuffer(newCap * (ulong)sizeof(float3x4), (uint)sizeof(float3x4), "BonePaletteBuffer_Resized");
            if (_boneCapacity > 0u)
            {
                cmd.Barrier(BarrierDesc.Buffer(_bonePaletteBuffer, BarrierSync.AllShading, BarrierSync.Copy, BarrierAccess.ShaderResource, BarrierAccess.CopySource));
                cmd.CopyBuffer(newBuf, _bonePaletteBuffer, 0, 0, _boneCapacity * (ulong)sizeof(float3x4));
                cmd.Barrier(BarrierDesc.Buffer(newBuf, BarrierSync.Copy, BarrierSync.AllShading, BarrierAccess.CopyDest, BarrierAccess.ShaderResource));
            }
            _resourceDatabase.ReleaseResource(_bonePaletteBuffer.AsResource());
            _bonePaletteBuffer = newBuf;
            _boneCapacity = newCap;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _resourceDatabase.ReleaseResource(_skinInstanceBuffer.AsResource());
        _resourceDatabase.ReleaseResource(_bonePaletteBuffer.AsResource());
        _freeSkinIndices.Dispose();
        _skinBoneRanges.Dispose();
        _freeBoneRanges.Dispose();
        _skinUploadVersions.Dispose();
    }
}
