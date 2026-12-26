using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.InteropServices;

namespace Ghost.Engine.RenderPipeline;

[GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/GhostRenderPipeline.hlsl")]
[StructLayout(LayoutKind.Sequential, Pack = 4, Size = 48)]
public struct SkinInstanceData
{
    public const uint FLAG_BYPASS_MESHLET_VFC = 1u;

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

            // First-fit reuse from free bone ranges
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
                    var last = _freeBoneRanges.Count - 1;
                    _freeBoneRanges[foundIdx] = _freeBoneRanges[last];
                    _freeBoneRanges.UnsafeSetCount(last);
                }
            }
            else
            {
                boneBaseOffset = _boneHighWaterMark;
                _boneHighWaterMark += doubleBoneCount;
            }

            _skinBoneRanges[(int)skinInstanceIndex] = new BoneRange { offset = boneBaseOffset, count = doubleBoneCount };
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
                _freeBoneRanges.Add(range);
                _skinBoneRanges[(int)skinInstanceIndex] = default;
            }

            _freeSkinIndices.Add(skinInstanceIndex);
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
            for (var i = 0; i < skinUpdates.Length; i++)
            {
                pDstSkin[i] = skinUpdates[i].data;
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
    }
}
