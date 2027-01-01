using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Engine.ShaderProperties;
using Ghost.Engine.Streaming;
using Ghost.Engine.Utilities;
using Ghost.Engine.Volumes;
using Ghost.Graphics;
using Ghost.Graphics.Core;
using Ghost.Graphics.RenderGraphModule;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;
using Ghost.Graphics.Utilities;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.Mathematics;
using Misaki.HighPerformance.Mathematics.Geometry;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.Engine.RenderPipeline;

internal unsafe partial class GhostRenderPipeline
{
    private const uint VSM_PROMOTE_MOVING_STREAK = 2u;
    private const uint VSM_DEMOTE_STILL_FRAMES = 32u;
    private const float VSM_MAX_DYNAMIC_LOD_BIAS = 4.0f;
    private const float VSM_PRESSURE_HIGH_WATERMARK = 0.92f;
    private const float VSM_PRESSURE_LOW_WATERMARK = 0.75f;
    private const int VSM_DYNAMIC_LOD_LOW_PRESSURE_HOLD_FRAMES = 60;
    private const uint VSM_MAX_STREAMING_CLIPMAP_LEVELS = 3u;

    [GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/VsmConstants.hlsl")]
    internal struct VsmConstants
    {
        public const uint VSM_PAGE_SIZE = 128u;
        public const uint VSM_LOG2_PAGE_SIZE = 7u;
        public const uint VSM_LEVEL0_DIM_PAGES_XY = 128u;
        public const uint VSM_VIRTUAL_MAX_RESOLUTION_XY = 16384u;
        public const uint VSM_PHYSICAL_POOL_WIDTH_PAGES = 64u;

        public const uint VSM_REQ_ALLOCATE_STATIC = 0x01u;
        public const uint VSM_REQ_ALLOCATE_DYNAMIC = 0x02u;
        public const uint VSM_REQ_INVALIDATE_STATIC = 0x04u;
        public const uint VSM_REQ_INVALIDATE_DYNAMIC = 0x08u;

        // Disjoint from VSM_REQ_* (including VSM_REQ_FREE_DYNAMIC = 0x10u in VsmCommon.hlsl) so written status flags never re-trigger requests.
        public const uint VSM_FLAG_ALLOCATED = 0x20u;
        public const uint VSM_FLAG_STATIC_UNCACHED = 0x40u;
        public const uint VSM_FLAG_DYNAMIC_UNCACHED = 0x80u;
        public const uint VSM_FLAG_DIRTY = 0x100u;
    }

    [GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/VsmConstants.hlsl")]
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct VSMProjectionData
    {
        public float4x4 worldToShadowViewProj;
        [GenerateAsHLSLType("float4", 6)]
        public Frustum planes;
        public float4 clipmapCenterAndExtent;
        public float4 lightDirAndProj11;
        public float4 params0;     // x: worldTexelSize, y: normalBias, z: slopeBias, w: ndcDepthScale
        public uint4 meta0;        // x: pageTableOffset, y: clipmapIndex, z: renderingLayerMask, w: staticPageTableSrv
        public int4 cornerOffset;  // xy: toroidal wrap offset, zw: reserved
        public float lodErrorThreshold;
        public uint dynamicPageTableSrv;
        public uint pageFlagsSrv;
        public uint pageFlagMipsSrv;
    }

    [GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/VsmConstants.hlsl")]
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct VsmDirtyBounds
    {
        public float4 worldMin; // w: asfloat(flags) - bit 0: isDynamic, bit 1: invalidateBoth, bit 2: ensureDynamicAllocated
        public float4 worldMax; // w: boundingRadius
    }

    private struct VsmInstanceBoundsRecord
    {
        public float4x4 localToWorld;
        public Handle<Mesh> mesh;
        public AABB worldBounds;
        public byte castsShadow;
        public byte isDynamic;
        public byte movingStreak;
        public byte stillFrames;
        public byte touchedThisFrame;
        public byte inDynamicList;
    }

    private struct VsmScrollInvalidatePassData
    {
        public Handle<ComputeShader> shader;
        public Identifier<RGBuffer> pageTable;
        public Identifier<RGBuffer> dynamicPageTable;
        public Identifier<RGBuffer> pageMeta;
        public uint scrollRectsSrv;
        public uint scrollRectCount;
        public uint maxStripPages;
    }

    private struct VsmInvalidateInstancesPassData
    {
        public Handle<ComputeShader> shader;
        public Identifier<RGBuffer> pageTable;
        public Identifier<RGBuffer> dynamicPageTable;
        public Identifier<RGBuffer> pageFlags;
        public Identifier<RGBuffer> receiverMask;
        public Identifier<RGTexture> pageHzbPool;
        public Identifier<RGBuffer> statsBuffer;
        public uint projBufferSrv;
        public uint dirtyBoundsSrv;
        public uint dirtyBoundsCount;
        public uint clipmapCount;
        public uint maxDynamicClipmapLevel;
        public uint enableSeparateStaticDynamic;
        public uint enableReceiverMask;
        public uint isFullReset;
    }

    private struct VsmMarkPagesPassData
    {
        public Handle<ComputeShader> shader;
        public Identifier<RGTexture> depthTexture;
        public Identifier<RGBuffer> pageFlags;
        public Identifier<RGBuffer> receiverMask;
        public uint projBufferSrv;
        public uint clipmapCount;
        public float firstLevelExtent;
        public float lodBias;
        public uint enableReceiverMask;
    }

    private struct VsmProcessCachePassData
    {
        public Handle<ComputeShader> shader;
        public Identifier<RGBuffer> pageTable;
        public Identifier<RGBuffer> dynamicPageTable;
        public Identifier<RGBuffer> pageFlags;
        public Identifier<RGBuffer> pageMeta;
        public Identifier<RGBuffer> statsBuffer;
        public Identifier<RGBuffer> pagesToClear;
        public Identifier<RGBuffer> copyPairs;
        public Identifier<RGBuffer> hzbPages;
        public uint totalVirtualPages;
        public uint maxPhysicalPages;
        public uint poolWidthPages;
        public uint frameNumber;
    }

    private struct VsmCollectFreeSlotsPassData
    {
        public Handle<ComputeShader> shader;
        public Identifier<RGBuffer> pageMeta;
        public Identifier<RGBuffer> freeSlots;
        public Identifier<RGBuffer> evictSlots;
        public Identifier<RGBuffer> slotCounters;
        public uint maxPhysicalPages;
        public uint frameNumber;
        public uint passMode;
    }

    private struct VsmStatsCopyReadbackPassData
    {
        public Identifier<RGBuffer> statsBuffer;
        public Identifier<RGBuffer> slotCounters;
        public Handle<GPUBuffer> readbackBuffer;
    }

    private struct VsmAllocatePagesPassData
    {
        public Handle<ComputeShader> shader;
        public Identifier<RGBuffer> pageFlags;
        public Identifier<RGBuffer> pageTable;
        public Identifier<RGBuffer> dynamicPageTable;
        public Identifier<RGBuffer> pageMeta;
        public Identifier<RGBuffer> freeSlots;
        public Identifier<RGBuffer> evictSlots;
        public Identifier<RGBuffer> slotCounters;
        public Identifier<RGBuffer> statsBuffer;
        public Identifier<RGBuffer> pagesToClear;
        public Identifier<RGBuffer> copyPairs;
        public Identifier<RGBuffer> hzbPages;
        public uint totalVirtualPages;
        public uint maxPhysicalPages;
        public uint poolWidthPages;
        public uint frameNumber;
        public uint enableSeparateStaticDynamic;
    }

    private struct VsmBuildPageFlagMipsPassData
    {
        public Handle<ComputeShader> shader;
        public Identifier<RGBuffer> pageFlags;
        public Identifier<RGBuffer> pageFlagMips;
        public uint clipmapCount;
    }

    private struct VsmPrepareClearArgsPassData
    {
        public Handle<ComputeShader> shader;
        public Identifier<RGBuffer> statsBuffer;
        public Identifier<RGBuffer> clearIndirectArgs;
        public Identifier<RGBuffer> copyIndirectArgs;
        public Identifier<RGBuffer> hzbIndirectArgs;
        public uint maxPhysicalPages;
    }

    private struct VsmClearPagesPassData
    {
        public Handle<ComputeShader> shader;
        public Identifier<RGTexture> physicalPagePool;
        public Identifier<RGBuffer> pagesToClear;
        public Identifier<RGBuffer> statsBuffer;
        public Identifier<RGBuffer> clearIndirectArgs;
        public ICommandSignature commandSignature;
        public uint maxPhysicalPages;
    }

    private struct VsmCopyStaticToDynamicPassData
    {
        public Handle<ComputeShader> shader;
        public Identifier<RGTexture> physicalPagePool;
        public Identifier<RGBuffer> copyPairs;
        public Identifier<RGBuffer> statsBuffer;
        public Identifier<RGBuffer> copyIndirectArgs;
        public ICommandSignature commandSignature;
        public uint maxPhysicalPages;
    }

    private struct VsmBuildPageHzbPassData
    {
        public Handle<ComputeShader> shader;
        public Identifier<RGTexture> physicalPagePool;
        public Identifier<RGTexture> pageHzbPool;
        public Identifier<RGBuffer> hzbPages;
        public Identifier<RGBuffer> statsBuffer;
        public Identifier<RGBuffer> hzbIndirectArgs;
        public ICommandSignature commandSignature;
        public uint maxPhysicalPages;
    }

    private struct VsmCullPassData
    {
        public IWorkGraphProgram cullWorkGraphProgram;
        public Identifier<RGBuffer> visibleMeshlets;
        public Identifier<RGBuffer> counterBuffer;
        public Identifier<RGBuffer> pageFlags;
        public Identifier<RGBuffer> pageFlagMips;
        public Identifier<RGBuffer> streamingRequestsBuffer;
        public Identifier<RGBuffer> streamingRequestsBitmaskBuffer;
        public Identifier<RGBuffer> residencyTouchBitmaskBuffer;
        public uint dynamicBitmaskSrv;
        public uint dynamicBitmaskWordCount;
        public uint targetFlagBit;
        public uint cullLayer;
        public uint instanceChunkCount;
        public uint instanceChunksBuffer;
        public uint chunkInstanceIndicesBuffer;
        public uint projBufferSrv;
        public uint clipmapCount;
        public uint entrypointIndex;
        public uint maxVisibleMeshlets;
        public uint maxStreamingRequests;
        public uint pagePoolSlotCount;
        public uint maxStreamingRequestClipmapCount;
        public uint counterBufferSize;
    }

    private struct VsmRasterPassData
    {
        public Identifier<RGTexture> physicalPagePool;
        public Identifier<RGBuffer> pageTable;
        public Identifier<RGBuffer> dynamicPageTable;
        public Identifier<RGBuffer> binnedMeshlets;
        public Identifier<RGBuffer> binOffsetsBuffer;
        public Identifier<RGBuffer> indirectArgs;
        public ICommandSignature commandSignature;
        public uint projBufferSrv;
        public ShaderVariantRegistry variantRegistry;
    }

    private struct VsmSwRasterPassData
    {
        public Handle<ComputeShader> shader;
        public Identifier<RGTexture> physicalPagePool;
        public Identifier<RGBuffer> binnedMeshlets;
        public Identifier<RGBuffer> binOffsetsBuffer;
        public Identifier<RGBuffer> indirectArgs;
        public ICommandSignature commandSignature;
        public uint projBufferSrv;
        public ulong swIndirectOffset;
    }

    private struct VsmDebugPassData
    {
        public Handle<ComputeShader> shader;
        public Identifier<RGTexture> target;
        public Identifier<RGTexture> depthTexture;
        public Identifier<RGBuffer> pageTable;
        public Identifier<RGBuffer> dynamicPageTable;
        public Identifier<RGBuffer> pageFlags;
        public Identifier<RGBuffer> receiverMask;
        public Identifier<RGBuffer> statsBuffer;
        public uint projBufferSrv;
        public uint debugMode;
        public uint clipmapCount;
        public float firstLevelExtent;
        public float lodBias;
        public float dynamicLodBias;
        public float poolPressure;
    }

    private UnsafeList<VsmInstanceBoundsRecord> _vsmInstances = new(256, AllocationHandle.Persistent);
    private UnsafeList<VsmDirtyBounds> _vsmPendingDirtyBounds = new(64, AllocationHandle.Persistent);
    private readonly List<uint> _vsmDynamicInstanceIds = new(64);
    private uint[] _vsmDynamicBitmaskCpu = new uint[VsmViewResource.DYNAMIC_BITMASK_WORDS];
    private bool _vsmDisposed;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void SetVsmInstanceDynamicBit(uint instanceId, bool isDynamic)
    {
        if (instanceId >= VsmViewResource.DYNAMIC_BITMASK_MAX_INSTANCES)
        {
            return;
        }

        var word = instanceId >> 5;
        var bit = 1u << (int)(instanceId & 31u);
        if (isDynamic)
        {
            _vsmDynamicBitmaskCpu[word] |= bit;
        }
        else
        {
            _vsmDynamicBitmaskCpu[word] &= ~bit;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void EnqueueVsmDirtyBounds(in AABB worldBounds, bool isDynamic, bool invalidateBoth, bool ensureDynamicOnly = false)
    {
        var flags = (isDynamic ? 1u : 0u) | (invalidateBoth ? 2u : 0u) | (ensureDynamicOnly ? 4u : 0u);
        var radius = math.length(worldBounds.Max - worldBounds.Min) * 0.5f;
        _vsmPendingDirtyBounds.Add(new VsmDirtyBounds
        {
            worldMin = new float4(worldBounds.Min, Unsafe.As<uint, float>(ref flags)),
            worldMax = new float4(worldBounds.Max, radius)
        });
    }

    private void OnVsmInstanceUpdated(uint instanceId, in float4x4 localToWorld, Handle<Mesh> mesh, in AABB localBounds, ShadowCastingMode shadowCastingMode, bool isSkinned = false)
    {
        var idx = (int)instanceId;
        var castsShadow = shadowCastingMode != ShadowCastingMode.Off;
        var castsShadowByte = (byte)(castsShadow ? 1 : 0);

        if (!isSkinned && idx < _vsmInstances.Count)
        {
            ref readonly var existing = ref _vsmInstances[idx];
            if (existing.mesh == mesh && existing.castsShadow == castsShadowByte && MathUtility.MatrixEquals(in existing.localToWorld, in localToWorld))
            {
                return;
            }
        }

        if (idx >= _vsmInstances.Capacity)
        {
            _vsmInstances.Resize(Math.Max(idx + 1, _vsmInstances.Capacity * 2));
        }

        if (idx >= _vsmInstances.Count)
        {
            var oldCount = _vsmInstances.Count;
            _vsmInstances.UnsafeSetCount(idx + 1);
            _vsmInstances.AsSpan().Slice(oldCount, idx + 1 - oldCount).Clear();
        }

        ref var record = ref _vsmInstances[idx];
        var wasDynamic = record.isDynamic != 0;
        var transitionToDynamic = false;

        if (castsShadow && (isSkinned || record.castsShadow != 0))
        {
            if (record.movingStreak < 255)
            {
                record.movingStreak++;
            }
            record.stillFrames = 0;
            record.touchedThisFrame = 1;

            if (!wasDynamic && _settings.VsmEnableSeparateStaticDynamic && (isSkinned || record.movingStreak >= VSM_PROMOTE_MOVING_STREAK))
            {
                record.isDynamic = 1;
                transitionToDynamic = true;
                SetVsmInstanceDynamicBit(instanceId, true);
                if (record.inDynamicList == 0)
                {
                    record.inDynamicList = 1;
                    _vsmDynamicInstanceIds.Add(instanceId);
                }
            }
        }

        var isDynamicNow = record.isDynamic != 0;
        var invalidateBoth = transitionToDynamic || (wasDynamic && !castsShadow);

        if (record.castsShadow != 0)
        {
            EnqueueVsmDirtyBounds(in record.worldBounds, isDynamicNow, invalidateBoth);
        }

        var worldBounds = MathUtility.TransformAABB(in localBounds, in localToWorld);
        record.localToWorld = localToWorld;
        record.mesh = mesh;
        record.worldBounds = worldBounds;
        record.castsShadow = castsShadowByte;

        if (castsShadow)
        {
            EnqueueVsmDirtyBounds(in worldBounds, isDynamicNow, invalidateBoth);
        }
        else if (wasDynamic)
        {
            record.isDynamic = 0;
            record.movingStreak = 0;
            record.stillFrames = 0;
            SetVsmInstanceDynamicBit(instanceId, false);
        }
    }

    private void OnVsmInstanceRemoved(uint instanceId)
    {
        var idx = (int)instanceId;
        if (idx < 0 || idx >= _vsmInstances.Count)
        {
            return;
        }

        ref var record = ref _vsmInstances[idx];
        if (record.castsShadow != 0)
        {
            EnqueueVsmDirtyBounds(in record.worldBounds, isDynamic: false, invalidateBoth: true);
        }

        if (record.isDynamic != 0)
        {
            SetVsmInstanceDynamicBit(instanceId, false);
        }

        var inDynamicList = record.inDynamicList;
        record = default;
        record.inDynamicList = inDynamicList;
    }

    private void BeginVsmFrame()
    {
        UpdateVsmDynamicDemotions();

        // Ensure temporarily still dynamic casters still allocate dynamic overlay pages on newly visible/scrolled/reset pages.
        if (_settings.VsmEnableSeparateStaticDynamic)
        {
            for (var i = 0; i < _vsmDynamicInstanceIds.Count; i++)
            {
                var instanceId = _vsmDynamicInstanceIds[i];
                if (instanceId >= (uint)_vsmInstances.Count)
                {
                    continue;
                }

                ref readonly var record = ref _vsmInstances[(int)instanceId];
                if (record.isDynamic != 0 && record.castsShadow != 0)
                {
                    EnqueueVsmDirtyBounds(in record.worldBounds, isDynamic: true, invalidateBoth: false, ensureDynamicOnly: true);
                }
            }
        }
    }

    private void EndVsmFrame()
    {
        _vsmPendingDirtyBounds.Clear();
    }

    private void UpdateVsmDynamicDemotions()
    {
        for (var i = _vsmDynamicInstanceIds.Count - 1; i >= 0; i--)
        {
            var instanceId = _vsmDynamicInstanceIds[i];
            if (instanceId >= (uint)_vsmInstances.Count)
            {
                _vsmDynamicInstanceIds.RemoveAt(i);
                continue;
            }

            ref var record = ref _vsmInstances[(int)instanceId];
            if (record.isDynamic == 0 || record.castsShadow == 0)
            {
                record.inDynamicList = 0;
                SetVsmInstanceDynamicBit(instanceId, false);
                _vsmDynamicInstanceIds.RemoveAt(i);
                continue;
            }

            if (record.touchedThisFrame != 0)
            {
                record.touchedThisFrame = 0;
                record.stillFrames = 0;
                continue;
            }

            if (++record.stillFrames >= VSM_DEMOTE_STILL_FRAMES)
            {
                // Auto-demote settled instance back to static layer; invalidate both layers once.
                record.isDynamic = 0;
                record.movingStreak = 0;
                record.stillFrames = 0;
                record.inDynamicList = 0;
                SetVsmInstanceDynamicBit(instanceId, false);
                EnqueueVsmDirtyBounds(in record.worldBounds, isDynamic: false, invalidateBoth: true);
                _vsmDynamicInstanceIds.RemoveAt(i);
            }
        }
    }

    private uint UploadVsmDynamicBitmask(ResourceContext ctx, uint instanceCount, out uint wordCount)
    {
        wordCount = Math.Min(VsmViewResource.DYNAMIC_BITMASK_WORDS, Math.Max(1u, (instanceCount + 31u) / 32u));
        var desc = new BufferDesc
        {
            Size = (ulong)wordCount * sizeof(uint),
            Stride = sizeof(uint),
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource,
            HeapType = HeapType.Upload
        };

        var buf = ctx.ResourceManager.CreateTransientBuffer(in desc, "VSM_DynamicInstanceBitmask");
        var pDst = (uint*)ctx.ResourceDatabase.MapResource(buf.AsResource(), 0, null);
        fixed (uint* pSrc = _vsmDynamicBitmaskCpu)
        {
            Buffer.MemoryCopy(pSrc, pDst, wordCount * sizeof(uint), wordCount * sizeof(uint));
        }
        ctx.ResourceDatabase.UnmapResource(buf.AsResource(), 0, null);

        return ctx.ResourceDatabase.GetBindlessIndex(buf.AsResource(), BindlessAccess.ShaderResource);
    }

    private void DisposeVsm()
    {
        if (_vsmDisposed)
        {
            return;
        }

        _vsmDisposed = true;
        _vsmInstances.Dispose();
        _vsmPendingDirtyBounds.Dispose();
    }

    private uint ComputeVsmClipmapViewsAndScroll(ResourceContext ctx, in DirectionalLightRequest dirRequest, in RenderRequest request, VsmViewResource vsmResource,
        float vsmLodErrorScale, uint maxDynamicClipmapLevel, out uint scrollRectsSrv, out uint scrollRectCount, out uint maxStripPages, out bool didFullReset)
    {
        var clipmapCount = vsmResource.ClipmapLevelCount;
        var firstExtent = _settings.VsmClipmapFirstLevelExtent;
        var cameraPosWS = request.view.localToWorld.c3.xyz;
        var lightDir = math.normalize(dirRequest.light.directionWS);
        var lightUp = math.abs(lightDir.y) > 0.99f ? new float3(0.0f, 0.0f, 1.0f) : new float3(0.0f, 1.0f, 0.0f);
        var lightRight = math.normalize(math.cross(lightUp, lightDir));
        lightUp = math.cross(lightDir, lightRight);

        var needsReset = vsmResource.NeedsFullReset
            || math.dot(vsmResource.LastLightDir, lightDir) < 0.99999f
            || vsmResource.LastFirstLevelExtent != firstExtent;

        if (needsReset)
        {
            vsmResource.NeedsFullReset = false;
            vsmResource.CacheFrameIndex = 1u;
            vsmResource.LastLightDir = lightDir;
            vsmResource.LastFirstLevelExtent = firstExtent;
            Array.Clear(vsmResource.ClipmapStates);
        }
        else
        {
            vsmResource.CacheFrameIndex = Math.Max(2u, vsmResource.CacheFrameIndex + 1u);
        }

        didFullReset = needsReset;
        scrollRectsSrv = RHIUtility.INVALID_BINDLESS_INDEX;
        scrollRectCount = 0u;
        maxStripPages = 0u;

        var staticPageTableSrv = ctx.ResourceDatabase.GetBindlessIndex(vsmResource.PageTableBuffer.AsResource(), BindlessAccess.ShaderResource);
        var dynamicPageTableSrv = vsmResource.DynamicPageTableBuffer.IsValid
            ? ctx.ResourceDatabase.GetBindlessIndex(vsmResource.DynamicPageTableBuffer.AsResource(), BindlessAccess.ShaderResource)
            : RHIUtility.INVALID_BINDLESS_INDEX;
        var pageFlagsSrv = ctx.ResourceDatabase.GetBindlessIndex(vsmResource.PageFlagsBuffer.AsResource(), BindlessAccess.ShaderResource);
        var pageFlagMipsSrv = ctx.ResourceDatabase.GetBindlessIndex(vsmResource.PageFlagMipsBuffer.AsResource(), BindlessAccess.ShaderResource);
        var lodScale = (dirRequest.shadowData.lodErrorScale > 0.0f ? dirRequest.shadowData.lodErrorScale : 1.0f) * vsmLodErrorScale;
        var lodThreshold = (_settings.MeshletLodErrorThreshold + _assetManager.MeshletStreamingManager.DynamicLodErrorBias) * lodScale;

        var bufferSize = clipmapCount * (uint)sizeof(VSMProjectionData);
        var bufferDesc = new BufferDesc
        {
            Size = bufferSize,
            Stride = (uint)sizeof(VSMProjectionData),
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource,
            HeapType = HeapType.Upload
        };

        var gpuBuffer = ctx.ResourceManager.CreateTransientBuffer(in bufferDesc, "VSM_ProjectionData");
        var pData = (VSMProjectionData*)ctx.ResourceDatabase.MapResource(gpuBuffer.AsResource(), 0, null);

        var camX = math.dot(cameraPosWS, lightRight);
        var camY = math.dot(cameraPosWS, lightUp);
        var camZ = math.dot(cameraPosWS, lightDir);
        Span<uint4> scrollRects = stackalloc uint4[(int)clipmapCount * 2];

        for (var level = 0u; level < clipmapCount; level++)
        {
            var extent = firstExtent * MathF.Pow(2.0f, level);
            var pageWorldSize = extent / VsmConstants.VSM_LEVEL0_DIM_PAGES_XY;
            var worldTexelSize = extent / VsmConstants.VSM_VIRTUAL_MAX_RESOLUTION_XY;

            var snappedPageX = (int)math.floor(camX / pageWorldSize);
            var snappedPageY = (int)math.floor(camY / pageWorldSize);
            var snappedCamX = snappedPageX * pageWorldSize;
            var snappedCamY = snappedPageY * pageWorldSize;
            var snappedCenterRWS = lightRight * (snappedCamX - camX) + lightUp * (snappedCamY - camY);

            const int pageDim = (int)VsmConstants.VSM_LEVEL0_DIM_PAGES_XY;
            const int pageMask = pageDim - 1;
            var newCorner = new int2(snappedPageX & pageMask, (-snappedPageY) & pageMask);
            ref var state = ref vsmResource.ClipmapStates[level];
            var pageTableOffset = level * VsmViewResource.PAGES_PER_CLIPMAP;

            if (!needsReset && state.isInitialized)
            {
                var deltaX = snappedPageX - state.snappedPageCoord.x;
                var deltaY = (-snappedPageY) - (-state.snappedPageCoord.y);
                if (Math.Abs(deltaX) >= pageDim || Math.Abs(deltaY) >= pageDim)
                {
                    scrollRects[(int)scrollRectCount++] = new uint4(pageTableOffset, 0u, (uint)pageDim, 0u);
                    maxStripPages = (uint)(pageDim * pageDim);
                }
                else
                {
                    if (deltaX > 0)
                    {
                        var count = (uint)deltaX;
                        scrollRects[(int)scrollRectCount++] = new uint4(pageTableOffset, (uint)state.cornerOffset.x, count, 0u);
                        maxStripPages = Math.Max(maxStripPages, count * (uint)pageDim);
                    }
                    else if (deltaX < 0)
                    {
                        var count = (uint)(-deltaX);
                        scrollRects[(int)scrollRectCount++] = new uint4(pageTableOffset, (uint)newCorner.x, count, 0u);
                        maxStripPages = Math.Max(maxStripPages, count * (uint)pageDim);
                    }

                    if (deltaY > 0)
                    {
                        var count = (uint)deltaY;
                        scrollRects[(int)scrollRectCount++] = new uint4(pageTableOffset, (uint)state.cornerOffset.y, count, 1u);
                        maxStripPages = Math.Max(maxStripPages, count * (uint)pageDim);
                    }
                    else if (deltaY < 0)
                    {
                        var count = (uint)(-deltaY);
                        scrollRects[(int)scrollRectCount++] = new uint4(pageTableOffset, (uint)newCorner.y, count, 1u);
                        maxStripPages = Math.Max(maxStripPages, count * (uint)pageDim);
                    }
                }
            }

            state.snappedPageCoord = new int2(snappedPageX, snappedPageY);
            state.cornerOffset = newCorner;
            state.isInitialized = true;

            var halfDepthRange = Math.Max(2000.0f, extent * 2.0f);
            var farPlane = halfDepthRange * 2.0f;
            var anchoredCenterRWS = snappedCenterRWS - lightDir * camZ;
            var lightPosRWS = anchoredCenterRWS - lightDir * halfDepthRange;

            var viewMat = CreateLookAtMatrix(lightPosRWS, lightDir, lightUp);
            var projMat = CreateOrthographicReversedZ(extent, extent, 0.05f, farPlane);
            var viewProj = math.mul(projMat, viewMat);
            var frustum = Frustum.Create(viewProj, lightPosRWS, lightDir, 0.05f, farPlane);
            var ndcDepthScale = Math.Abs(projMat[2][2]);

            pData[level] = new VSMProjectionData
            {
                worldToShadowViewProj = viewProj,
                planes = frustum,
                clipmapCenterAndExtent = new float4(anchoredCenterRWS, extent),
                lightDirAndProj11 = new float4(lightDir, projMat[1][1]),
                params0 = new float4(
                    worldTexelSize,
                    dirRequest.shadowData.normalBias * worldTexelSize,
                    dirRequest.shadowData.depthBias * worldTexelSize * ndcDepthScale,
                    ndcDepthScale),
                meta0 = new uint4(pageTableOffset, level, dirRequest.shadowData.renderingLayerMask, staticPageTableSrv),
                cornerOffset = new int4(newCorner.x, newCorner.y, level > maxDynamicClipmapLevel ? 1 : 0, 0),
                lodErrorThreshold = lodThreshold,
                dynamicPageTableSrv = dynamicPageTableSrv,
                pageFlagsSrv = pageFlagsSrv,
                pageFlagMipsSrv = pageFlagMipsSrv
            };
        }

        ctx.ResourceDatabase.UnmapResource(gpuBuffer.AsResource(), 0, null);

        if (scrollRectCount > 0u)
        {
            var rectDesc = new BufferDesc
            {
                Size = scrollRectCount * (uint)sizeof(uint4),
                Stride = (uint)sizeof(uint4),
                Usage = BufferUsage.Raw | BufferUsage.ShaderResource,
                HeapType = HeapType.Upload
            };
            var rectBuf = ctx.ResourceManager.CreateTransientBuffer(in rectDesc, "VSM_ScrollRects");
            var pRects = (uint4*)ctx.ResourceDatabase.MapResource(rectBuf.AsResource(), 0, null);
            for (var i = 0; i < (int)scrollRectCount; i++)
            {
                pRects[i] = scrollRects[i];
            }
            ctx.ResourceDatabase.UnmapResource(rectBuf.AsResource(), 0, null);
            scrollRectsSrv = ctx.ResourceDatabase.GetBindlessIndex(rectBuf.AsResource(), BindlessAccess.ShaderResource);
        }

        return ctx.ResourceDatabase.GetBindlessIndex(gpuBuffer.AsResource(), BindlessAccess.ShaderResource);
    }

    private uint UploadDirtyBounds(ResourceContext ctx, out uint count)
    {
        count = (uint)_vsmPendingDirtyBounds.Count;
        if (count == 0u)
        {
            return RHIUtility.INVALID_BINDLESS_INDEX;
        }

        var byteSize = count * (uint)sizeof(VsmDirtyBounds);
        var desc = new BufferDesc
        {
            Size = byteSize,
            Stride = (uint)sizeof(VsmDirtyBounds),
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource,
            HeapType = HeapType.Upload
        };

        var buf = ctx.ResourceManager.CreateTransientBuffer(in desc, "VSM_DirtyBounds");
        var pDst = (VsmDirtyBounds*)ctx.ResourceDatabase.MapResource(buf.AsResource(), 0, null);
        for (var i = 0; i < _vsmPendingDirtyBounds.Count; i++)
        {
            pDst[i] = _vsmPendingDirtyBounds[i];
        }
        ctx.ResourceDatabase.UnmapResource(buf.AsResource(), 0, null);

        return ctx.ResourceDatabase.GetBindlessIndex(buf.AsResource(), BindlessAccess.ShaderResource);
    }

    private void RecordVsmCullAndRasterLayer(
        RenderGraph renderGraph,
        IWorkGraphProgram cullProgram,
        Identifier<RGTexture> physPool,
        Identifier<RGBuffer> staticPageTable,
        Identifier<RGBuffer> dynamicPageTable,
        Identifier<RGBuffer> pageFlags,
        Identifier<RGBuffer> pageFlagMips,
        uint dynamicBitmaskSrv,
        uint dynamicBitmaskWordCount,
        uint targetFlagBit,
        uint cullLayer,
        uint projBufferSrv,
        uint clipmapCount,
        Identifier<RGBuffer> streamingRequests,
        Identifier<RGBuffer> streamingRequestsBitmask,
        Identifier<RGBuffer> residencyTouchBitmask,
        string prefix)
    {
        var entrypointIndex = cullProgram.GetEntrypointIndex("ClearCountersNode");
        if (entrypointIndex == uint.MaxValue)
        {
            entrypointIndex = 0u;
        }

        var entrySize = (uint)sizeof(UnbinnedMeshletEntry);
        var visibleBufferSize = _settings.MaxVisibleMeshletsOnScreen * entrySize;
        var maxVariants = GetMaxCullVariants();
        var counterBufferSize = CullCommon.GetCounterBufferSize(maxVariants);

        Identifier<RGBuffer> unbinnedMeshlets;
        Identifier<RGBuffer> counterBuffer;
        using (var builder = renderGraph.AddComputeRenderPass<VsmCullPassData>($"{prefix}_Cull"))
        {
            unbinnedMeshlets = builder.CreateBuffer(new BufferDesc
            {
                Size = visibleBufferSize,
                Stride = entrySize,
                Usage = BufferUsage.Structured | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
            }, $"{prefix}_UnbinnedMeshlets");

            counterBuffer = builder.CreateBuffer(new BufferDesc
            {
                Size = counterBufferSize,
                Stride = 4,
                Usage = BufferUsage.Raw | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
            }, $"{prefix}_CounterBuffer");

            builder.UseBuffer(unbinnedMeshlets, AccessFlags.Write);
            builder.UseBuffer(counterBuffer, AccessFlags.Write);
            builder.UseBuffer(pageFlags, AccessFlags.Read);
            builder.UseBuffer(pageFlagMips, AccessFlags.Read);
            builder.UseBuffer(streamingRequests, AccessFlags.ReadWrite);
            builder.UseBuffer(streamingRequestsBitmask, AccessFlags.ReadWrite);
            builder.UseBuffer(residencyTouchBitmask, AccessFlags.ReadWrite);

            builder.SetPassData(new VsmCullPassData
            {
                cullWorkGraphProgram = cullProgram,
                visibleMeshlets = unbinnedMeshlets,
                counterBuffer = counterBuffer,
                pageFlags = pageFlags,
                pageFlagMips = pageFlagMips,
                streamingRequestsBuffer = streamingRequests,
                streamingRequestsBitmaskBuffer = streamingRequestsBitmask,
                residencyTouchBitmaskBuffer = residencyTouchBitmask,
                dynamicBitmaskSrv = dynamicBitmaskSrv,
                dynamicBitmaskWordCount = dynamicBitmaskWordCount,
                targetFlagBit = targetFlagBit,
                cullLayer = cullLayer,
                instanceChunkCount = _gpuScene.InstanceChunkCount,
                instanceChunksBuffer = _gpuScene.InstanceChunksBufferSrvIndex,
                chunkInstanceIndicesBuffer = _gpuScene.ChunkInstanceIndicesBufferSrvIndex,
                projBufferSrv = projBufferSrv,
                clipmapCount = clipmapCount,
                entrypointIndex = entrypointIndex,
                maxVisibleMeshlets = _settings.MaxVisibleMeshletsOnScreen,
                maxStreamingRequests = _assetManager.MeshletStreamingManager.MaxStreamingRequestsPerFrame,
                pagePoolSlotCount = _assetManager.MeshletStreamingManager.PagePoolSlotCount,
                maxStreamingRequestClipmapCount = Math.Min(clipmapCount, VSM_MAX_STREAMING_CLIPMAP_LEVELS),
                counterBufferSize = counterBufferSize
            });

            builder.SetRenderFunc<VsmCullPassData>(static (ref readonly passData, computeCtx) =>
            {
                var props = new InternalVsmCullGraphShaderProperties
                {
                    visibleMeshletsUav = computeCtx.GetActualBindlessIndex(passData.visibleMeshlets, BindlessAccess.UnorderedAccess),
                    counterBufferUav = computeCtx.GetActualBindlessIndex(passData.counterBuffer, BindlessAccess.UnorderedAccess),
                    counterBufferDwordCount = passData.counterBufferSize >> 2,
                    maxVisibleMeshlets = passData.maxVisibleMeshlets,
                    instanceChunkCount = passData.instanceChunkCount,
                    instanceChunksBuffer = passData.instanceChunksBuffer,
                    chunkInstanceIndicesBuffer = passData.chunkInstanceIndicesBuffer,
                    projBufferSrv = passData.projBufferSrv,
                    pageFlagsSrv = computeCtx.GetActualBindlessIndex(passData.pageFlags, BindlessAccess.ShaderResource),
                    pageFlagMipsSrv = computeCtx.GetActualBindlessIndex(passData.pageFlagMips, BindlessAccess.ShaderResource),
                    dynamicBitmaskSrv = passData.dynamicBitmaskSrv,
                    dynamicBitmaskWordCount = passData.dynamicBitmaskWordCount,
                    targetFlagBit = passData.targetFlagBit,
                    cullLayer = passData.cullLayer,
                    clipmapCount = passData.clipmapCount,
                    streamingRequestsUav = computeCtx.GetActualBindlessIndex(passData.streamingRequestsBuffer, BindlessAccess.UnorderedAccess),
                    maxStreamingRequests = passData.maxStreamingRequests,
                    streamingRequestsBitmaskUav = computeCtx.GetActualBindlessIndex(passData.streamingRequestsBitmaskBuffer, BindlessAccess.UnorderedAccess),
                    residencyTouchBitmaskUav = computeCtx.GetActualBindlessIndex(passData.residencyTouchBitmaskBuffer, BindlessAccess.UnorderedAccess),
                    pagePoolSlotCount = passData.pagePoolSlotCount,
                    maxStreamingRequestClipmapCount = passData.maxStreamingRequestClipmapCount
                };

                computeCtx.SetWorkGraph(passData.cullWorkGraphProgram);
                computeCtx.SetPassProperties(in props);

                var threadGroupsX = passData.instanceChunkCount > 0u ? (passData.instanceChunkCount + 63u) / 64u : 0u;
                var record = new WorkGraphDispatchGridRecord(threadGroupsX, passData.clipmapCount, 1u);
                var dispatchDesc = DispatchGraphDesc.ForCPUInput(passData.entrypointIndex, 1u, &record, (ulong)sizeof(WorkGraphDispatchGridRecord));
                computeCtx.DispatchGraph(in dispatchDesc);
            });
        }

        Identifier<RGBuffer> indirectArgs;
        Identifier<RGBuffer> binOffsets;
        Identifier<RGBuffer> binScatterCounters;
        using (var builder = renderGraph.AddComputeRenderPass<PrepareIndirectArgsPassData>($"{prefix}_PrepareIndirectArgs"))
        {
            indirectArgs = builder.CreateBuffer(new BufferDesc
            {
                Size = CullCommon.GetIndirectArgsBufferSize(maxVariants),
                Stride = 4,
                Usage = BufferUsage.IndirectArgument | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
            }, $"{prefix}_IndirectArgs");

            binOffsets = builder.CreateBuffer(new BufferDesc
            {
                Size = CullCommon.GetBinOffsetsBufferSize(maxVariants),
                Stride = 4,
                Usage = BufferUsage.Raw | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
            }, $"{prefix}_BinOffsets");

            binScatterCounters = builder.CreateBuffer(new BufferDesc
            {
                Size = CullCommon.GetBinOffsetsBufferSize(maxVariants),
                Stride = 4,
                Usage = BufferUsage.Raw | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
            }, $"{prefix}_BinScatterCounters");

            builder.UseBuffer(counterBuffer, AccessFlags.Read);
            builder.UseBuffer(indirectArgs, AccessFlags.Write);
            builder.UseBuffer(binOffsets, AccessFlags.Write);
            builder.UseBuffer(binScatterCounters, AccessFlags.Write);

            builder.SetPassData(new PrepareIndirectArgsPassData
            {
                counterBuffer = counterBuffer,
                indirectArgsBuffer = indirectArgs,
                binOffsetsBuffer = binOffsets,
                binScatterCounters = binScatterCounters,
                shader = _meshPipelineResource.prepareIndirectArgsShader,
                cullPassIndex = 0u,
                maxCount = _settings.MaxVisibleMeshletsOnScreen,
                maxVariants = maxVariants
            });

            builder.SetRenderFunc<PrepareIndirectArgsPassData>(static (ref readonly passData, computeCtx) =>
            {
                var props = new InternalPrepareMeshletIndirectArgsShaderProperties
                {
                    counterBuffer = computeCtx.GetActualBindlessIndex(passData.counterBuffer, BindlessAccess.ShaderResource),
                    indirectArgsBuffer = computeCtx.GetActualBindlessIndex(passData.indirectArgsBuffer, BindlessAccess.UnorderedAccess),
                    binOffsetsBuffer = computeCtx.GetActualBindlessIndex(passData.binOffsetsBuffer, BindlessAccess.UnorderedAccess),
                    binScatterCounters = computeCtx.GetActualBindlessIndex(passData.binScatterCounters, BindlessAccess.UnorderedAccess),
                    variantCountsOffset = CullCommon.OFFSET_PASS1_VARIANT_COUNTS,
                    visibleArgsOffset = CullCommon.INDIRECT_OFFSET_PASS1_VARIANTS,
                    maxCount = passData.maxCount,
                    maxVariants = passData.maxVariants,
                    occludedCountOffset = uint.MaxValue,
                    cullArgsOffset = uint.MaxValue,
                    swArgsOffset = uint.MaxValue,
                    totalVisibleOffset = CullCommon.OFFSET_PASS1_VISIBLE_COUNT,
                    scatterArgsOffset = CullCommon.GetScatterIndirectOffset(passData.maxVariants)
                };

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(in props);
                computeCtx.DispatchCompute(1u, 1u, 1u);
            });
        }

        Identifier<RGBuffer> binnedMeshlets;
        using (var builder = renderGraph.AddComputeRenderPass<ScatterMeshletsPassData>($"{prefix}_Scatter"))
        {
            binnedMeshlets = builder.CreateBuffer(new BufferDesc
            {
                Size = visibleBufferSize,
                Stride = entrySize,
                Usage = BufferUsage.Structured | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
            }, $"{prefix}_BinnedMeshlets");

            builder.UseBuffer(unbinnedMeshlets, AccessFlags.Read);
            builder.UseBuffer(binnedMeshlets, AccessFlags.Write);
            builder.UseBuffer(binScatterCounters, AccessFlags.ReadWrite);
            builder.UseBuffer(counterBuffer, AccessFlags.Read);
            builder.UseBuffer(indirectArgs, AccessFlags.Read);

            builder.SetPassData(new ScatterMeshletsPassData
            {
                unbinnedBuffer = unbinnedMeshlets,
                binnedBuffer = binnedMeshlets,
                binScatterCounters = binScatterCounters,
                counterBuffer = counterBuffer,
                indirectArgsBuffer = indirectArgs,
                shader = _meshPipelineResource.scatterMeshletsShader,
                totalVisibleOffset = CullCommon.OFFSET_PASS1_VISIBLE_COUNT,
                maxVisibleMeshlets = _settings.MaxVisibleMeshletsOnScreen,
                isShadowPass = 1u,
                scatterIndirectOffset = CullCommon.GetScatterIndirectOffset(maxVariants),
                commandSignature = _dispatchCommandSignature
            });

            builder.SetRenderFunc<ScatterMeshletsPassData>(static (ref readonly passData, computeCtx) => ExecuteScatterMeshletsPass(in passData, computeCtx));
        }

        using (var builder = renderGraph.AddUnsafeRenderPass<VsmRasterPassData>($"{prefix}_RasterHw"))
        {
            builder.UseRandomAccessTexture(physPool);
            builder.UseBuffer(staticPageTable, AccessFlags.Read);
            builder.UseBuffer(dynamicPageTable, AccessFlags.Read);
            builder.UseBuffer(pageFlags, AccessFlags.Read);
            builder.UseBuffer(pageFlagMips, AccessFlags.Read);
            builder.UseBuffer(binnedMeshlets, AccessFlags.Read);
            builder.UseBuffer(binOffsets, AccessFlags.Read);
            builder.UseBuffer(indirectArgs, AccessFlags.Read);

            builder.AllowAsyncComputeOverlap(true);

            builder.SetPassData(new VsmRasterPassData
            {
                physicalPagePool = physPool,
                pageTable = staticPageTable,
                dynamicPageTable = dynamicPageTable,
                binnedMeshlets = binnedMeshlets,
                binOffsetsBuffer = binOffsets,
                indirectArgs = indirectArgs,
                commandSignature = _dispatchMeshCommandSignature,
                projBufferSrv = projBufferSrv,
                variantRegistry = _assetManager.ShaderVariants
            });

            builder.SetRenderFunc<VsmRasterPassData>(static (ref readonly passData, unsafeCtx) =>
            {
                unsafeCtx.SetViewport(new ViewportDesc
                {
                    X = 0,
                    Y = 0,
                    Width = VsmConstants.VSM_VIRTUAL_MAX_RESOLUTION_XY,
                    Height = VsmConstants.VSM_VIRTUAL_MAX_RESOLUTION_XY,
                    MinDepth = 0.0f,
                    MaxDepth = 1.0f
                });
                unsafeCtx.SetScissorRect(new RectDesc
                {
                    Left = 0,
                    Top = 0,
                    Right = VsmConstants.VSM_VIRTUAL_MAX_RESOLUTION_XY,
                    Bottom = VsmConstants.VSM_VIRTUAL_MAX_RESOLUTION_XY
                });

                var binnedSrv = unsafeCtx.GetActualBindlessIndex(passData.binnedMeshlets, BindlessAccess.ShaderResource);
                var binOffsetsSrv = unsafeCtx.GetActualBindlessIndex(passData.binOffsetsBuffer, BindlessAccess.ShaderResource);
                var physPoolUav = unsafeCtx.GetActualBindlessIndex(passData.physicalPagePool, BindlessAccess.UnorderedAccess);
                var actualIndirectBuf = unsafeCtx.GetActualBuffer(passData.indirectArgs);

                DispatchShadowGeometryBins(unsafeCtx, passData.variantRegistry, passData.commandSignature, actualIndirectBuf, binnedSrv, passData.projBufferSrv, binOffsetsSrv, physPoolUav, PassSemantic.VsmShadow);
            });
        }

        using (var builder = renderGraph.AddComputeRenderPass<VsmSwRasterPassData>($"{prefix}_RasterSw"))
        {
            builder.UseTexture(physPool, AccessFlags.ReadWrite);
            builder.UseBuffer(staticPageTable, AccessFlags.Read);
            builder.UseBuffer(dynamicPageTable, AccessFlags.Read);
            builder.UseBuffer(binnedMeshlets, AccessFlags.Read);
            builder.UseBuffer(binOffsets, AccessFlags.Read);
            builder.UseBuffer(indirectArgs, AccessFlags.Read);

            builder.SetPassData(new VsmSwRasterPassData
            {
                shader = _vsmPipelineResource.vsmRasterizeSwShader,
                physicalPagePool = physPool,
                binnedMeshlets = binnedMeshlets,
                binOffsetsBuffer = binOffsets,
                indirectArgs = indirectArgs,
                commandSignature = _dispatchCommandSignature,
                projBufferSrv = projBufferSrv,
                swIndirectOffset = CullCommon.INDIRECT_OFFSET_PASS1_VARIANTS + INDIRECT_ARGS_STRIDE
            });

            builder.SetRenderFunc<VsmSwRasterPassData>(static (ref readonly passData, computeCtx) =>
            {
                if (!passData.shader.IsValid)
                {
                    return;
                }

                var props = new LightingVsmRasterizeSwShaderProperties
                {
                    physPoolUav = computeCtx.GetActualBindlessIndex(passData.physicalPagePool, BindlessAccess.UnorderedAccess),
                    binnedMeshletsBuffer = computeCtx.GetActualBindlessIndex(passData.binnedMeshlets, BindlessAccess.ShaderResource),
                    binOffsetsBuffer = computeCtx.GetActualBindlessIndex(passData.binOffsetsBuffer, BindlessAccess.ShaderResource),
                    projBufferSrv = passData.projBufferSrv
                };

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(in props);

                var actualIndirectBuf = computeCtx.GetActualBuffer(passData.indirectArgs);
                computeCtx.ExecuteIndirect(passData.commandSignature, 1u, actualIndirectBuf, passData.swIndirectOffset);
            });
        }
    }

    private void AddVsmPasses(RenderGraph renderGraph, scoped in ResourceContext ctx, in RenderRequest request, GhostRenderPayload ghostPayload,
        VsmViewResource vsmResource, Identifier<RGTexture> depthTexture, in ShadowSettings shadowSettings, uint pcssJitterFrameIndex,
        Identifier<RGBuffer> streamingRequests, Identifier<RGBuffer> streamingRequestsBitmask, Identifier<RGBuffer> residencyTouchBitmask)
    {
        if (!vsmResource.PhysicalPagePool.IsValid || ghostPayload.PrimaryDirectionalLightIndex < 0)
        {
            return;
        }

        ref readonly var dirRequest = ref ghostPayload.DirectionalLightRequests[ghostPayload.PrimaryDirectionalLightIndex];
        if (dirRequest.light.castShadows == 0 || dirRequest.light.shadowDimmer <= 0.0f)
        {
            return;
        }

        var readbackSlot = vsmResource.ConsumeCompletedAndAcquireReadbackSlot(out var hasCompletedStats, out var lastOverflowCount, out var lastPoolPressure);
        if (hasCompletedStats)
        {
            // Wait for the readback ring to flush after each adjustment so stale frames cannot stack multiple steps or hunt.
            if (vsmResource.DynamicLodBiasCooldownFrames > 0)
            {
                vsmResource.DynamicLodBiasCooldownFrames--;
            }
            else if (lastOverflowCount > 0u)
            {
                vsmResource.DynamicLodBias = Math.Min(vsmResource.DynamicLodBias + 0.5f, VSM_MAX_DYNAMIC_LOD_BIAS);
                vsmResource.DynamicLodBiasCooldownFrames = VsmViewResource.STATS_READBACK_SLOT_COUNT;
                vsmResource.DynamicLodBiasLowPressureFrames = 0;
            }
            else if (lastPoolPressure > VSM_PRESSURE_HIGH_WATERMARK)
            {
                vsmResource.DynamicLodBias = Math.Min(vsmResource.DynamicLodBias + 0.05f, VSM_MAX_DYNAMIC_LOD_BIAS);
                vsmResource.DynamicLodBiasCooldownFrames = VsmViewResource.STATS_READBACK_SLOT_COUNT;
                vsmResource.DynamicLodBiasLowPressureFrames = 0;
            }
            else if (lastPoolPressure < VSM_PRESSURE_LOW_WATERMARK && vsmResource.DynamicLodBias > 0.0f)
            {
                if (++vsmResource.DynamicLodBiasLowPressureFrames >= VSM_DYNAMIC_LOD_LOW_PRESSURE_HOLD_FRAMES)
                {
                    vsmResource.DynamicLodBias = Math.Max(vsmResource.DynamicLodBias - 0.05f, 0.0f);
                    vsmResource.DynamicLodBiasCooldownFrames = VsmViewResource.STATS_READBACK_SLOT_COUNT;
                    vsmResource.DynamicLodBiasLowPressureFrames = 0;
                }
            }
            else
            {
                vsmResource.DynamicLodBiasLowPressureFrames = 0;
            }
        }
        var shadowDefaults = ShadowSettings.Default;
        var vsmResolutionLodBias = math.clamp(shadowSettings.vsmResolutionLodBias.GetValueOrDefault(shadowDefaults.vsmResolutionLodBias!.Value), -4.0f, 4.0f);
        var vsmLodErrorScale = math.clamp(shadowSettings.vsmLodErrorScale.GetValueOrDefault(shadowDefaults.vsmLodErrorScale!.Value), 0.1f, 4.0f);
        var vsmMaxDynamicClipmapLevel = Math.Clamp(shadowSettings.vsmMaxDynamicClipmapLevel.GetValueOrDefault(shadowDefaults.vsmMaxDynamicClipmapLevel!.Value), 0u, 22u);
        var effectiveLodBias = Math.Clamp(vsmResolutionLodBias + vsmResource.DynamicLodBias, -4.0f, 8.0f);

        var projBufferSrv = ComputeVsmClipmapViewsAndScroll(ctx, in dirRequest, in request, vsmResource, vsmLodErrorScale, vsmMaxDynamicClipmapLevel, out var scrollRectsSrv, out var scrollRectCount, out var maxStripPages, out var didFullReset);
        var dirtyBoundsSrv = UploadDirtyBounds(ctx, out var dirtyBoundsCount);
        var dynamicBitmaskSrv = UploadVsmDynamicBitmask(ctx, Math.Max(ghostPayload.SparseInstanceCount, ghostPayload.InstanceCount), out var dynamicBitmaskWordCount);
        var frameNumber = vsmResource.CacheFrameIndex;
        var sepStaticDyn = _settings.VsmEnableSeparateStaticDynamic;
        var useReceiverMask = _settings.VsmEnableReceiverMask;

        var physPool = renderGraph.ImportTexture(vsmResource.PhysicalPagePool, ResourceBarrierData.Common, ResourceBarrierData.Common);
        var pageHzbPool = renderGraph.ImportTexture(vsmResource.PageHzbPool, ResourceBarrierData.Common, ResourceBarrierData.Common);
        var pageTable = renderGraph.ImportBuffer(vsmResource.PageTableBuffer, ResourceBarrierData.Common, ResourceBarrierData.Common);
        var dynamicPageTable = vsmResource.DynamicPageTableBuffer.IsValid
            ? renderGraph.ImportBuffer(vsmResource.DynamicPageTableBuffer, ResourceBarrierData.Common, ResourceBarrierData.Common)
            : Identifier<RGBuffer>.Invalid;
        var pageFlags = renderGraph.ImportBuffer(vsmResource.PageFlagsBuffer, ResourceBarrierData.Common, ResourceBarrierData.Common);
        var pageFlagMips = renderGraph.ImportBuffer(vsmResource.PageFlagMipsBuffer, ResourceBarrierData.Common, ResourceBarrierData.Common);
        var receiverMask = vsmResource.ReceiverMaskBuffer.IsValid
            ? renderGraph.ImportBuffer(vsmResource.ReceiverMaskBuffer, ResourceBarrierData.Common, ResourceBarrierData.Common)
            : Identifier<RGBuffer>.Invalid;
        var pageMeta = renderGraph.ImportBuffer(vsmResource.PhysicalPageMetaBuffer, ResourceBarrierData.Common, ResourceBarrierData.Common);
        var freeSlots = renderGraph.ImportBuffer(vsmResource.FreeSlotsBuffer, ResourceBarrierData.Common, ResourceBarrierData.Common);
        var evictSlots = renderGraph.ImportBuffer(vsmResource.EvictSlotsBuffer, ResourceBarrierData.Common, ResourceBarrierData.Common);
        var slotCounters = renderGraph.ImportBuffer(vsmResource.SlotCountersBuffer, ResourceBarrierData.Common, ResourceBarrierData.Common);
        var statsBuffer = renderGraph.ImportBuffer(vsmResource.StatsBuffer, ResourceBarrierData.Common, ResourceBarrierData.Common);
        var pagesToClear = renderGraph.ImportBuffer(vsmResource.PagesToClearBuffer, ResourceBarrierData.Common, ResourceBarrierData.Common);
        var clearIndirectArgs = renderGraph.ImportBuffer(vsmResource.ClearIndirectArgsBuffer, ResourceBarrierData.Common, ResourceBarrierData.Common);
        var copyPairs = vsmResource.DynamicCopyPairsBuffer.IsValid
            ? renderGraph.ImportBuffer(vsmResource.DynamicCopyPairsBuffer, ResourceBarrierData.Common, ResourceBarrierData.Common)
            : Identifier<RGBuffer>.Invalid;
        var copyIndirectArgs = vsmResource.DynamicCopyArgsBuffer.IsValid
            ? renderGraph.ImportBuffer(vsmResource.DynamicCopyArgsBuffer, ResourceBarrierData.Common, ResourceBarrierData.Common)
            : Identifier<RGBuffer>.Invalid;
        var hzbPages = renderGraph.ImportBuffer(vsmResource.HzbPagesBuffer, ResourceBarrierData.Common, ResourceBarrierData.Common);
        var hzbIndirectArgs = renderGraph.ImportBuffer(vsmResource.HzbBuildArgsBuffer, ResourceBarrierData.Common, ResourceBarrierData.Common);

        var virtualPagesBytes = (ulong)vsmResource.TotalVirtualPages * sizeof(uint);
        if (didFullReset)
        {
            renderGraph.AddClearBufferPass(pageTable, _meshPipelineResource.clearBufferShader, virtualPagesBytes, passName: "VsmResetPageTable");
            if (dynamicPageTable.IsValid)
            {
                renderGraph.AddClearBufferPass(dynamicPageTable, _meshPipelineResource.clearBufferShader, virtualPagesBytes, passName: "VsmResetDynamicPageTable");
            }
        }

        renderGraph.AddClearBufferPass(pageFlags, _meshPipelineResource.clearBufferShader, virtualPagesBytes, passName: "VsmClearPageFlags");
        if (useReceiverMask && receiverMask.IsValid)
        {
            renderGraph.AddClearBufferPass(receiverMask, _meshPipelineResource.clearBufferShader, virtualPagesBytes, passName: "VsmClearReceiverMask");
        }
        renderGraph.AddClearBufferPass(slotCounters, _meshPipelineResource.clearBufferShader, VsmViewResource.SLOT_COUNTERS_SIZE_BYTES, passName: "VsmClearSlotCounters");
        renderGraph.AddClearBufferPass(statsBuffer, _meshPipelineResource.clearBufferShader, VsmViewResource.STATS_BUFFER_SIZE_BYTES, passName: "VsmClearStats");

        if (scrollRectCount > 0u)
        {
            using var builder = renderGraph.AddComputeRenderPass<VsmScrollInvalidatePassData>("VsmScrollInvalidate");
            builder.UseBuffer(pageTable, AccessFlags.ReadWrite);
            builder.UseBuffer(dynamicPageTable, AccessFlags.ReadWrite);
            builder.UseBuffer(pageMeta, AccessFlags.ReadWrite);

            builder.SetPassData(new VsmScrollInvalidatePassData
            {
                shader = _vsmPipelineResource.vsmScrollInvalidateShader,
                pageTable = pageTable,
                dynamicPageTable = dynamicPageTable,
                pageMeta = pageMeta,
                scrollRectsSrv = scrollRectsSrv,
                scrollRectCount = scrollRectCount,
                maxStripPages = maxStripPages
            });

            builder.SetRenderFunc<VsmScrollInvalidatePassData>(static (ref readonly passData, computeCtx) =>
            {
                if (!passData.shader.IsValid)
                {
                    return;
                }

                var props = new LightingVsmScrollInvalidateShaderProperties
                {
                    pageTableUav = computeCtx.GetActualBindlessIndex(passData.pageTable, BindlessAccess.UnorderedAccess),
                    dynamicPageTableUav = computeCtx.GetActualBindlessIndex(passData.dynamicPageTable, BindlessAccess.UnorderedAccess),
                    pageMetaUav = computeCtx.GetActualBindlessIndex(passData.pageMeta, BindlessAccess.UnorderedAccess),
                    scrollRectsSrv = passData.scrollRectsSrv,
                    scrollRectCount = passData.scrollRectCount
                };

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(in props);
                computeCtx.DispatchCompute((passData.maxStripPages + 63u) / 64u, passData.scrollRectCount, 1u);
            });
        }

        // Mark screen-space pages and 4x4 receiver masks BEFORE invalidation so receiver masks can cull invalidations.
        using (var builder = renderGraph.AddComputeRenderPass<VsmMarkPagesPassData>("VsmMarkPages"))
        {
            builder.UseTexture(depthTexture, AccessFlags.Read);
            builder.UseBuffer(pageFlags, AccessFlags.ReadWrite);
            builder.UseBuffer(receiverMask, AccessFlags.ReadWrite);

            builder.SetPassData(new VsmMarkPagesPassData
            {
                shader = _vsmPipelineResource.vsmMarkPagesShader,
                depthTexture = depthTexture,
                pageFlags = pageFlags,
                receiverMask = receiverMask,
                projBufferSrv = projBufferSrv,
                clipmapCount = vsmResource.ClipmapLevelCount,
                firstLevelExtent = _settings.VsmClipmapFirstLevelExtent,
                lodBias = effectiveLodBias,
                enableReceiverMask = useReceiverMask ? 1u : 0u
            });

            builder.SetRenderFunc<VsmMarkPagesPassData>(static (ref readonly passData, computeCtx) =>
            {
                if (!passData.shader.IsValid)
                {
                    return;
                }

                var props = new LightingVsmMarkPagesShaderProperties
                {
                    depthTextureSrv = computeCtx.GetActualBindlessIndex(passData.depthTexture, BindlessAccess.ShaderResource),
                    projBufferSrv = passData.projBufferSrv,
                    pageFlagsUav = computeCtx.GetActualBindlessIndex(passData.pageFlags, BindlessAccess.UnorderedAccess),
                    receiverMaskUav = computeCtx.GetActualBindlessIndex(passData.receiverMask, BindlessAccess.UnorderedAccess),
                    clipmapCount = passData.clipmapCount,
                    firstLevelExtent = passData.firstLevelExtent,
                    lodBias = passData.lodBias,
                    enableReceiverMask = passData.enableReceiverMask
                };

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(in props);
                computeCtx.DispatchCompute(((uint)computeCtx.ScreenSize.x + 7u) / 8u, ((uint)computeCtx.ScreenSize.y + 7u) / 8u, 1u);
            });
        }

        if (dirtyBoundsCount > 0u)
        {
            using var builder = renderGraph.AddComputeRenderPass<VsmInvalidateInstancesPassData>("VsmInvalidateInstances");
            builder.UseBuffer(pageTable, AccessFlags.Read);
            builder.UseBuffer(dynamicPageTable, AccessFlags.Read);
            builder.UseBuffer(pageFlags, AccessFlags.ReadWrite);
            builder.UseBuffer(receiverMask, AccessFlags.Read);
            builder.UseTexture(pageHzbPool, AccessFlags.Read);
            builder.UseBuffer(statsBuffer, AccessFlags.ReadWrite);

            builder.SetPassData(new VsmInvalidateInstancesPassData
            {
                shader = _vsmPipelineResource.vsmInvalidateInstancesShader,
                pageTable = pageTable,
                dynamicPageTable = dynamicPageTable,
                pageFlags = pageFlags,
                receiverMask = receiverMask,
                pageHzbPool = pageHzbPool,
                statsBuffer = statsBuffer,
                projBufferSrv = projBufferSrv,
                dirtyBoundsSrv = dirtyBoundsSrv,
                dirtyBoundsCount = dirtyBoundsCount,
                clipmapCount = vsmResource.ClipmapLevelCount,
                maxDynamicClipmapLevel = vsmMaxDynamicClipmapLevel,
                enableSeparateStaticDynamic = sepStaticDyn ? 1u : 0u,
                enableReceiverMask = useReceiverMask ? 1u : 0u,
                isFullReset = didFullReset ? 1u : 0u
            });

            builder.SetRenderFunc<VsmInvalidateInstancesPassData>(static (ref readonly passData, computeCtx) =>
            {
                if (!passData.shader.IsValid)
                {
                    return;
                }

                var props = new LightingVsmInvalidateInstancesShaderProperties
                {
                    projBufferSrv = passData.projBufferSrv,
                    dirtyBoundsSrv = passData.dirtyBoundsSrv,
                    pageTableSrv = computeCtx.GetActualBindlessIndex(passData.pageTable, BindlessAccess.ShaderResource),
                    dynamicPageTableSrv = computeCtx.GetActualBindlessIndex(passData.dynamicPageTable, BindlessAccess.ShaderResource),
                    pageFlagsUav = computeCtx.GetActualBindlessIndex(passData.pageFlags, BindlessAccess.UnorderedAccess),
                    receiverMaskSrv = computeCtx.GetActualBindlessIndex(passData.receiverMask, BindlessAccess.ShaderResource),
                    pageHzbPoolSrv = computeCtx.GetActualBindlessIndex(passData.pageHzbPool, BindlessAccess.ShaderResource),
                    statsUav = computeCtx.GetActualBindlessIndex(passData.statsBuffer, BindlessAccess.UnorderedAccess),
                    dirtyBoundsCount = passData.dirtyBoundsCount,
                    clipmapCount = passData.clipmapCount,
                    maxDynamicClipmapLevel = passData.maxDynamicClipmapLevel,
                    enableSeparateStaticDynamic = passData.enableSeparateStaticDynamic,
                    enableReceiverMask = passData.enableReceiverMask,
                    isFullReset = passData.isFullReset
                };

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(in props);
                computeCtx.DispatchCompute((passData.dirtyBoundsCount + 63u) / 64u, passData.clipmapCount, 1u);
            });
        }

        if (!didFullReset)
        {
            using var builder = renderGraph.AddComputeRenderPass<VsmProcessCachePassData>("VsmProcessCache");
            builder.UseBuffer(pageTable, AccessFlags.ReadWrite);
            builder.UseBuffer(dynamicPageTable, AccessFlags.ReadWrite);
            builder.UseBuffer(pageFlags, AccessFlags.ReadWrite);
            builder.UseBuffer(pageMeta, AccessFlags.ReadWrite);
            builder.UseBuffer(statsBuffer, AccessFlags.ReadWrite);
            builder.UseBuffer(pagesToClear, AccessFlags.Write);
            builder.UseBuffer(copyPairs, AccessFlags.Write);
            builder.UseBuffer(hzbPages, AccessFlags.Write);

            builder.SetPassData(new VsmProcessCachePassData
            {
                shader = _vsmPipelineResource.vsmProcessCacheShader,
                pageTable = pageTable,
                dynamicPageTable = dynamicPageTable,
                pageFlags = pageFlags,
                pageMeta = pageMeta,
                statsBuffer = statsBuffer,
                pagesToClear = pagesToClear,
                copyPairs = copyPairs,
                hzbPages = hzbPages,
                totalVirtualPages = vsmResource.TotalVirtualPages,
                maxPhysicalPages = vsmResource.MaxPhysicalPages,
                poolWidthPages = vsmResource.PoolWidthPages,
                frameNumber = frameNumber
            });

            builder.SetRenderFunc<VsmProcessCachePassData>(static (ref readonly passData, computeCtx) =>
            {
                if (!passData.shader.IsValid)
                {
                    return;
                }

                var props = new LightingVsmProcessCacheShaderProperties
                {
                    pageTableUav = computeCtx.GetActualBindlessIndex(passData.pageTable, BindlessAccess.UnorderedAccess),
                    dynamicPageTableUav = computeCtx.GetActualBindlessIndex(passData.dynamicPageTable, BindlessAccess.UnorderedAccess),
                    pageFlagsUav = computeCtx.GetActualBindlessIndex(passData.pageFlags, BindlessAccess.UnorderedAccess),
                    pageMetaUav = computeCtx.GetActualBindlessIndex(passData.pageMeta, BindlessAccess.UnorderedAccess),
                    statsUav = computeCtx.GetActualBindlessIndex(passData.statsBuffer, BindlessAccess.UnorderedAccess),
                    pagesToClearUav = computeCtx.GetActualBindlessIndex(passData.pagesToClear, BindlessAccess.UnorderedAccess),
                    copyPairsUav = computeCtx.GetActualBindlessIndex(passData.copyPairs, BindlessAccess.UnorderedAccess),
                    hzbPagesUav = computeCtx.GetActualBindlessIndex(passData.hzbPages, BindlessAccess.UnorderedAccess),
                    totalVirtualPages = passData.totalVirtualPages,
                    maxPhysicalPages = passData.maxPhysicalPages,
                    poolWidthPages = passData.poolWidthPages,
                    frameNumber = passData.frameNumber
                };

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(in props);
                computeCtx.DispatchCompute((passData.totalVirtualPages + 63u) / 64u, 1u, 1u);
            });
        }

        using (var builder = renderGraph.AddComputeRenderPass<VsmCollectFreeSlotsPassData>("VsmCollectFreeSlots"))
        {
            builder.UseBuffer(pageMeta, AccessFlags.ReadWrite);
            builder.UseBuffer(freeSlots, AccessFlags.Write);
            builder.UseBuffer(slotCounters, AccessFlags.ReadWrite);

            builder.SetPassData(new VsmCollectFreeSlotsPassData
            {
                shader = _vsmPipelineResource.vsmCollectFreeSlotsShader,
                pageMeta = pageMeta,
                freeSlots = freeSlots,
                evictSlots = evictSlots,
                slotCounters = slotCounters,
                maxPhysicalPages = vsmResource.MaxPhysicalPages,
                frameNumber = frameNumber,
                passMode = 0u
            });

            builder.SetRenderFunc<VsmCollectFreeSlotsPassData>(static (ref readonly passData, computeCtx) =>
            {
                if (!passData.shader.IsValid)
                {
                    return;
                }

                var props = new LightingVsmCollectFreeSlotsShaderProperties
                {
                    pageMetaUav = computeCtx.GetActualBindlessIndex(passData.pageMeta, BindlessAccess.UnorderedAccess),
                    freeSlotsUav = computeCtx.GetActualBindlessIndex(passData.freeSlots, BindlessAccess.UnorderedAccess),
                    evictSlotsUav = computeCtx.GetActualBindlessIndex(passData.evictSlots, BindlessAccess.UnorderedAccess),
                    slotCountersUav = computeCtx.GetActualBindlessIndex(passData.slotCounters, BindlessAccess.UnorderedAccess),
                    maxPhysicalPages = passData.maxPhysicalPages,
                    frameNumber = passData.frameNumber,
                    passMode = passData.passMode
                };

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(in props);
                computeCtx.DispatchCompute((passData.maxPhysicalPages + 63u) / 64u, 1u, 1u);
            });
        }

        if (!didFullReset)
        {
            using (var builder = renderGraph.AddComputeRenderPass<VsmCollectFreeSlotsPassData>("VsmPrefixSumEvictBuckets"))
            {
                builder.UseBuffer(slotCounters, AccessFlags.ReadWrite);

                builder.SetPassData(new VsmCollectFreeSlotsPassData
                {
                    shader = _vsmPipelineResource.vsmCollectFreeSlotsShader,
                    pageMeta = pageMeta,
                    freeSlots = freeSlots,
                    evictSlots = evictSlots,
                    slotCounters = slotCounters,
                    maxPhysicalPages = vsmResource.MaxPhysicalPages,
                    frameNumber = frameNumber,
                    passMode = 1u
                });

                builder.SetRenderFunc<VsmCollectFreeSlotsPassData>(static (ref readonly passData, computeCtx) =>
                {
                    if (!passData.shader.IsValid)
                    {
                        return;
                    }

                    var props = new LightingVsmCollectFreeSlotsShaderProperties
                    {
                        pageMetaUav = computeCtx.GetActualBindlessIndex(passData.pageMeta, BindlessAccess.UnorderedAccess),
                        freeSlotsUav = computeCtx.GetActualBindlessIndex(passData.freeSlots, BindlessAccess.UnorderedAccess),
                        evictSlotsUav = computeCtx.GetActualBindlessIndex(passData.evictSlots, BindlessAccess.UnorderedAccess),
                        slotCountersUav = computeCtx.GetActualBindlessIndex(passData.slotCounters, BindlessAccess.UnorderedAccess),
                        maxPhysicalPages = passData.maxPhysicalPages,
                        frameNumber = passData.frameNumber,
                        passMode = passData.passMode
                    };

                    computeCtx.SetActiveCompute(passData.shader, 0);
                    computeCtx.SetPassProperties(in props);
                    computeCtx.DispatchCompute(1u, 1u, 1u);
                });
            }

            using (var builder = renderGraph.AddComputeRenderPass<VsmCollectFreeSlotsPassData>("VsmScatterEvictSlots"))
            {
                builder.UseBuffer(pageMeta, AccessFlags.Read);
                builder.UseBuffer(evictSlots, AccessFlags.Write);
                builder.UseBuffer(slotCounters, AccessFlags.ReadWrite);

                builder.SetPassData(new VsmCollectFreeSlotsPassData
                {
                    shader = _vsmPipelineResource.vsmCollectFreeSlotsShader,
                    pageMeta = pageMeta,
                    freeSlots = freeSlots,
                    evictSlots = evictSlots,
                    slotCounters = slotCounters,
                    maxPhysicalPages = vsmResource.MaxPhysicalPages,
                    frameNumber = frameNumber,
                    passMode = 2u
                });

                builder.SetRenderFunc<VsmCollectFreeSlotsPassData>(static (ref readonly passData, computeCtx) =>
                {
                    if (!passData.shader.IsValid)
                    {
                        return;
                    }

                    var props = new LightingVsmCollectFreeSlotsShaderProperties
                    {
                        pageMetaUav = computeCtx.GetActualBindlessIndex(passData.pageMeta, BindlessAccess.UnorderedAccess),
                        freeSlotsUav = computeCtx.GetActualBindlessIndex(passData.freeSlots, BindlessAccess.UnorderedAccess),
                        evictSlotsUav = computeCtx.GetActualBindlessIndex(passData.evictSlots, BindlessAccess.UnorderedAccess),
                        slotCountersUav = computeCtx.GetActualBindlessIndex(passData.slotCounters, BindlessAccess.UnorderedAccess),
                        maxPhysicalPages = passData.maxPhysicalPages,
                        frameNumber = passData.frameNumber,
                        passMode = passData.passMode
                    };

                    computeCtx.SetActiveCompute(passData.shader, 0);
                    computeCtx.SetPassProperties(in props);
                    computeCtx.DispatchCompute((passData.maxPhysicalPages + 63u) / 64u, 1u, 1u);
                });
            }
        }

        using (var builder = renderGraph.AddComputeRenderPass<VsmAllocatePagesPassData>("VsmAllocatePages"))
        {
            builder.UseBuffer(pageFlags, AccessFlags.ReadWrite);
            builder.UseBuffer(pageTable, AccessFlags.ReadWrite);
            builder.UseBuffer(dynamicPageTable, AccessFlags.ReadWrite);
            builder.UseBuffer(pageMeta, AccessFlags.ReadWrite);
            builder.UseBuffer(freeSlots, AccessFlags.Read);
            builder.UseBuffer(evictSlots, AccessFlags.Read);
            builder.UseBuffer(slotCounters, AccessFlags.ReadWrite);
            builder.UseBuffer(statsBuffer, AccessFlags.ReadWrite);
            builder.UseBuffer(pagesToClear, AccessFlags.Write);
            builder.UseBuffer(copyPairs, AccessFlags.Write);
            builder.UseBuffer(hzbPages, AccessFlags.Write);

            builder.SetPassData(new VsmAllocatePagesPassData
            {
                shader = _vsmPipelineResource.vsmAllocatePagesShader,
                pageFlags = pageFlags,
                pageTable = pageTable,
                dynamicPageTable = dynamicPageTable,
                pageMeta = pageMeta,
                freeSlots = freeSlots,
                evictSlots = evictSlots,
                slotCounters = slotCounters,
                statsBuffer = statsBuffer,
                pagesToClear = pagesToClear,
                copyPairs = copyPairs,
                hzbPages = hzbPages,
                totalVirtualPages = vsmResource.TotalVirtualPages,
                maxPhysicalPages = vsmResource.MaxPhysicalPages,
                poolWidthPages = vsmResource.PoolWidthPages,
                frameNumber = frameNumber,
                enableSeparateStaticDynamic = sepStaticDyn ? 1u : 0u
            });

            builder.SetRenderFunc<VsmAllocatePagesPassData>(static (ref readonly passData, computeCtx) =>
            {
                if (!passData.shader.IsValid)
                {
                    return;
                }

                var props = new LightingVsmAllocatePagesShaderProperties
                {
                    pageFlagsUav = computeCtx.GetActualBindlessIndex(passData.pageFlags, BindlessAccess.UnorderedAccess),
                    pageTableUav = computeCtx.GetActualBindlessIndex(passData.pageTable, BindlessAccess.UnorderedAccess),
                    dynamicPageTableUav = computeCtx.GetActualBindlessIndex(passData.dynamicPageTable, BindlessAccess.UnorderedAccess),
                    pageMetaUav = computeCtx.GetActualBindlessIndex(passData.pageMeta, BindlessAccess.UnorderedAccess),
                    freeSlotsSrv = computeCtx.GetActualBindlessIndex(passData.freeSlots, BindlessAccess.ShaderResource),
                    evictSlotsSrv = computeCtx.GetActualBindlessIndex(passData.evictSlots, BindlessAccess.ShaderResource),
                    slotCountersUav = computeCtx.GetActualBindlessIndex(passData.slotCounters, BindlessAccess.UnorderedAccess),
                    statsUav = computeCtx.GetActualBindlessIndex(passData.statsBuffer, BindlessAccess.UnorderedAccess),
                    pagesToClearUav = computeCtx.GetActualBindlessIndex(passData.pagesToClear, BindlessAccess.UnorderedAccess),
                    copyPairsUav = computeCtx.GetActualBindlessIndex(passData.copyPairs, BindlessAccess.UnorderedAccess),
                    hzbPagesUav = computeCtx.GetActualBindlessIndex(passData.hzbPages, BindlessAccess.UnorderedAccess),
                    totalVirtualPages = passData.totalVirtualPages,
                    maxPhysicalPages = passData.maxPhysicalPages,
                    poolWidthPages = passData.poolWidthPages,
                    frameNumber = passData.frameNumber,
                    enableSeparateStaticDynamic = passData.enableSeparateStaticDynamic
                };

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(in props);
                computeCtx.DispatchCompute((passData.totalVirtualPages + 63u) / 64u, 1u, 1u);
            });
        }

        if (readbackSlot.IsValid)
        {
            using var builder = renderGraph.AddUnsafeRenderPass<VsmStatsCopyReadbackPassData>("VsmStatsCopyReadback");
            builder.AllowPassCulling(false);
            builder.UseBuffer(statsBuffer, AccessFlags.Read);
            builder.UseBuffer(slotCounters, AccessFlags.Read);

            builder.SetPassData(new VsmStatsCopyReadbackPassData
            {
                statsBuffer = statsBuffer,
                slotCounters = slotCounters,
                readbackBuffer = readbackSlot
            });

            builder.SetRenderFunc<VsmStatsCopyReadbackPassData>(static (ref readonly passData, unsafeCtx) =>
            {
                var cmd = unsafeCtx.GetCommandBufferUnsafe();
                var actualStats = unsafeCtx.GetActualBuffer(passData.statsBuffer);
                var actualCounters = unsafeCtx.GetActualBuffer(passData.slotCounters);
                cmd.Barrier(BarrierDesc.Buffer(actualStats, BarrierSync.All, BarrierSync.Copy, BarrierAccess.ShaderResource, BarrierAccess.CopySource));
                cmd.Barrier(BarrierDesc.Buffer(actualCounters, BarrierSync.All, BarrierSync.Copy, BarrierAccess.ShaderResource, BarrierAccess.CopySource));
                cmd.CopyBuffer(passData.readbackBuffer, actualStats, 0ul, 0ul, VsmViewResource.STATS_BUFFER_SIZE_BYTES);
                cmd.CopyBuffer(passData.readbackBuffer, actualCounters, VsmViewResource.STATS_BUFFER_SIZE_BYTES, 0ul, VsmViewResource.SLOT_COUNTERS_READBACK_BYTES);
                cmd.Barrier(BarrierDesc.Buffer(actualStats, BarrierSync.Copy, BarrierSync.All, BarrierAccess.CopySource, BarrierAccess.ShaderResource));
                cmd.Barrier(BarrierDesc.Buffer(actualCounters, BarrierSync.Copy, BarrierSync.All, BarrierAccess.CopySource, BarrierAccess.ShaderResource));
            });
        }

        using (var builder = renderGraph.AddComputeRenderPass<VsmBuildPageFlagMipsPassData>("VsmBuildPageFlagMips"))
        {
            builder.UseBuffer(pageFlags, AccessFlags.Read);
            builder.UseBuffer(pageFlagMips, AccessFlags.WriteAll);

            builder.SetPassData(new VsmBuildPageFlagMipsPassData
            {
                shader = _vsmPipelineResource.vsmBuildPageFlagMipsShader,
                pageFlags = pageFlags,
                pageFlagMips = pageFlagMips,
                clipmapCount = vsmResource.ClipmapLevelCount
            });

            builder.SetRenderFunc<VsmBuildPageFlagMipsPassData>(static (ref readonly passData, computeCtx) =>
            {
                if (!passData.shader.IsValid)
                {
                    return;
                }

                var props = new LightingVsmBuildPageFlagMipsShaderProperties
                {
                    pageFlagsSrv = computeCtx.GetActualBindlessIndex(passData.pageFlags, BindlessAccess.ShaderResource),
                    pageFlagMipsUav = computeCtx.GetActualBindlessIndex(passData.pageFlagMips, BindlessAccess.UnorderedAccess),
                    clipmapCount = passData.clipmapCount
                };

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(in props);
                computeCtx.DispatchCompute(passData.clipmapCount, 1u, 1u);
            });
        }

        using (var builder = renderGraph.AddComputeRenderPass<VsmPrepareClearArgsPassData>("VsmPrepareIndirectArgsAll"))
        {
            builder.UseBuffer(statsBuffer, AccessFlags.Read);
            builder.UseBuffer(clearIndirectArgs, AccessFlags.Write);
            builder.UseBuffer(copyIndirectArgs, AccessFlags.Write);
            builder.UseBuffer(hzbIndirectArgs, AccessFlags.Write);

            builder.SetPassData(new VsmPrepareClearArgsPassData
            {
                shader = _vsmPipelineResource.vsmPrepareClearArgsShader,
                statsBuffer = statsBuffer,
                clearIndirectArgs = clearIndirectArgs,
                copyIndirectArgs = copyIndirectArgs,
                hzbIndirectArgs = hzbIndirectArgs,
                maxPhysicalPages = vsmResource.MaxPhysicalPages
            });

            builder.SetRenderFunc<VsmPrepareClearArgsPassData>(static (ref readonly passData, computeCtx) =>
            {
                if (!passData.shader.IsValid)
                {
                    return;
                }

                var props = new LightingVsmPrepareClearArgsShaderProperties
                {
                    statsSrv = computeCtx.GetActualBindlessIndex(passData.statsBuffer, BindlessAccess.ShaderResource),
                    clearIndirectArgsUav = computeCtx.GetActualBindlessIndex(passData.clearIndirectArgs, BindlessAccess.UnorderedAccess),
                    copyIndirectArgsUav = computeCtx.GetActualBindlessIndex(passData.copyIndirectArgs, BindlessAccess.UnorderedAccess),
                    hzbIndirectArgsUav = computeCtx.GetActualBindlessIndex(passData.hzbIndirectArgs, BindlessAccess.UnorderedAccess),
                    maxPhysicalPages = passData.maxPhysicalPages
                };

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(in props);
                computeCtx.DispatchCompute(1u, 1u, 1u);
            });
        }

        using (var builder = renderGraph.AddComputeRenderPass<VsmClearPagesPassData>("VsmClearPages"))
        {
            builder.UseTexture(physPool, AccessFlags.Write);
            builder.UseBuffer(pagesToClear, AccessFlags.Read);
            builder.UseBuffer(statsBuffer, AccessFlags.Read);
            builder.UseBuffer(clearIndirectArgs, AccessFlags.Read);

            builder.SetPassData(new VsmClearPagesPassData
            {
                shader = _vsmPipelineResource.vsmClearPagesShader,
                physicalPagePool = physPool,
                pagesToClear = pagesToClear,
                statsBuffer = statsBuffer,
                clearIndirectArgs = clearIndirectArgs,
                commandSignature = _dispatchCommandSignature,
                maxPhysicalPages = vsmResource.MaxPhysicalPages
            });

            builder.SetRenderFunc<VsmClearPagesPassData>(static (ref readonly passData, computeCtx) =>
            {
                if (!passData.shader.IsValid)
                {
                    return;
                }

                var props = new LightingVsmClearPagesShaderProperties
                {
                    physPoolUav = computeCtx.GetActualBindlessIndex(passData.physicalPagePool, BindlessAccess.UnorderedAccess),
                    pagesToClearSrv = computeCtx.GetActualBindlessIndex(passData.pagesToClear, BindlessAccess.ShaderResource),
                    statsSrv = computeCtx.GetActualBindlessIndex(passData.statsBuffer, BindlessAccess.ShaderResource),
                    maxPhysicalPages = passData.maxPhysicalPages
                };

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(in props);
                var actualIndirect = computeCtx.GetActualBuffer(passData.clearIndirectArgs);
                computeCtx.ExecuteIndirect(passData.commandSignature, 1u, actualIndirect, 0ul);
            });
        }

        var cullProgram = _vsmPipelineResource.vsmCullWorkGraphProgram;
        if (cullProgram != null && ghostPayload.InstanceCount > 0u)
        {
            if (sepStaticDyn)
            {
                RecordVsmCullAndRasterLayer(renderGraph, cullProgram, physPool, pageTable, dynamicPageTable, pageFlags, pageFlagMips, dynamicBitmaskSrv, dynamicBitmaskWordCount, VsmConstants.VSM_FLAG_STATIC_UNCACHED, 0u, projBufferSrv, vsmResource.ClipmapLevelCount, streamingRequests, streamingRequestsBitmask, residencyTouchBitmask, "VsmStatic");

                // Copy clean static cache into dirty dynamic pages AFTER static rasterization and BEFORE dynamic rasterization.
                using (var builder = renderGraph.AddComputeRenderPass<VsmCopyStaticToDynamicPassData>("VsmCopyStaticToDynamic"))
                {
                    builder.UseTexture(physPool, AccessFlags.ReadWrite);
                    builder.UseBuffer(copyPairs, AccessFlags.Read);
                    builder.UseBuffer(statsBuffer, AccessFlags.Read);
                    builder.UseBuffer(copyIndirectArgs, AccessFlags.Read);

                    builder.SetPassData(new VsmCopyStaticToDynamicPassData
                    {
                        shader = _vsmPipelineResource.vsmCopyStaticToDynamicShader,
                        physicalPagePool = physPool,
                        copyPairs = copyPairs,
                        statsBuffer = statsBuffer,
                        copyIndirectArgs = copyIndirectArgs,
                        commandSignature = _dispatchCommandSignature,
                        maxPhysicalPages = vsmResource.MaxPhysicalPages
                    });

                    builder.SetRenderFunc<VsmCopyStaticToDynamicPassData>(static (ref readonly passData, computeCtx) =>
                    {
                        if (!passData.shader.IsValid)
                        {
                            return;
                        }

                        var props = new LightingVsmCopyStaticToDynamicShaderProperties
                        {
                            physPoolUav = computeCtx.GetActualBindlessIndex(passData.physicalPagePool, BindlessAccess.UnorderedAccess),
                            copyPairsSrv = computeCtx.GetActualBindlessIndex(passData.copyPairs, BindlessAccess.ShaderResource),
                            statsSrv = computeCtx.GetActualBindlessIndex(passData.statsBuffer, BindlessAccess.ShaderResource),
                            maxPhysicalPages = passData.maxPhysicalPages
                        };

                        computeCtx.SetActiveCompute(passData.shader, 0);
                        computeCtx.SetPassProperties(in props);
                        var actualIndirect = computeCtx.GetActualBuffer(passData.copyIndirectArgs);
                        computeCtx.ExecuteIndirect(passData.commandSignature, 1u, actualIndirect, 0ul);
                    });
                }

                var dynamicClipmapCount = Math.Min(vsmResource.ClipmapLevelCount, vsmMaxDynamicClipmapLevel + 1u);
                RecordVsmCullAndRasterLayer(renderGraph, cullProgram, physPool, pageTable, dynamicPageTable, pageFlags, pageFlagMips, dynamicBitmaskSrv, dynamicBitmaskWordCount, VsmConstants.VSM_FLAG_DYNAMIC_UNCACHED, 1u, projBufferSrv, dynamicClipmapCount, streamingRequests, streamingRequestsBitmask, residencyTouchBitmask, "VsmDynamic");
            }
            else
            {
                RecordVsmCullAndRasterLayer(renderGraph, cullProgram, physPool, pageTable, dynamicPageTable, pageFlags, pageFlagMips, dynamicBitmaskSrv, dynamicBitmaskWordCount, VsmConstants.VSM_FLAG_STATIC_UNCACHED, 2u, projBufferSrv, vsmResource.ClipmapLevelCount, streamingRequests, streamingRequestsBitmask, residencyTouchBitmask, "VsmUnified");
            }
        }

        // Update page HZB only for static physical pages rendered this frame.
        using (var builder = renderGraph.AddComputeRenderPass<VsmBuildPageHzbPassData>("VsmBuildPageHzb"))
        {
            builder.UseTexture(physPool, AccessFlags.Read);
            builder.UseTexture(pageHzbPool, AccessFlags.Write);
            builder.UseBuffer(hzbPages, AccessFlags.Read);
            builder.UseBuffer(statsBuffer, AccessFlags.Read);
            builder.UseBuffer(hzbIndirectArgs, AccessFlags.Read);

            builder.SetPassData(new VsmBuildPageHzbPassData
            {
                shader = _vsmPipelineResource.vsmBuildPageHzbShader,
                physicalPagePool = physPool,
                pageHzbPool = pageHzbPool,
                hzbPages = hzbPages,
                statsBuffer = statsBuffer,
                hzbIndirectArgs = hzbIndirectArgs,
                commandSignature = _dispatchCommandSignature,
                maxPhysicalPages = vsmResource.MaxPhysicalPages
            });

            builder.SetRenderFunc<VsmBuildPageHzbPassData>(static (ref readonly passData, computeCtx) =>
            {
                if (!passData.shader.IsValid)
                {
                    return;
                }

                Span<uint> requestedMips = stackalloc uint[(int)VsmViewResource.PAGE_HZB_MIP_COUNT];
                Span<uint> hzbMipUavs = stackalloc uint[(int)VsmViewResource.PAGE_HZB_MIP_COUNT];
                for (var i = 0; i < (int)VsmViewResource.PAGE_HZB_MIP_COUNT; i++)
                {
                    requestedMips[i] = (uint)i;
                }

                computeCtx.GetActualBindlessIndices(passData.pageHzbPool, requestedMips, hzbMipUavs, BindlessAccess.UnorderedAccess);
                var props = new LightingVsmBuildPageHzbShaderProperties
                {
                    physPoolSrv = computeCtx.GetActualBindlessIndex(passData.physicalPagePool, BindlessAccess.ShaderResource),
                    hzbMip0Uav = hzbMipUavs[0],
                    hzbMip1Uav = hzbMipUavs[1],
                    hzbMip2Uav = hzbMipUavs[2],
                    hzbMip3Uav = hzbMipUavs[3],
                    hzbMip4Uav = hzbMipUavs[4],
                    hzbPagesSrv = computeCtx.GetActualBindlessIndex(passData.hzbPages, BindlessAccess.ShaderResource),
                    statsSrv = computeCtx.GetActualBindlessIndex(passData.statsBuffer, BindlessAccess.ShaderResource),
                    maxPhysicalPages = passData.maxPhysicalPages
                };

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(in props);
                var actualIndirect = computeCtx.GetActualBuffer(passData.hzbIndirectArgs);
                computeCtx.ExecuteIndirect(passData.commandSignature, 1u, actualIndirect, 0ul);
            });
        }

        ComputeDirectionalPcssParams(in dirRequest, out var dirPcssParams0, out var dirPcssParams1, out var pcssBlockerSampleCount, out var pcssFilterSampleCount);

        var vsmData = new VsmPassData
        {
            physicalPagePool = physPool,
            pageTable = pageTable,
            dynamicPageTable = dynamicPageTable,
            pageFlags = pageFlags,
            receiverMask = receiverMask,
            statsBuffer = statsBuffer,
            projectionDataBufferSrv = projBufferSrv,
            clipmapCount = vsmResource.ClipmapLevelCount,
            maxPhysicalPages = vsmResource.MaxPhysicalPages,
            firstLevelExtent = _settings.VsmClipmapFirstLevelExtent,
            lodBias = effectiveLodBias,
            dynamicLodBias = vsmResource.DynamicLodBias,
            poolPressure = vsmResource.LastPoolPressure,
            dirPcssParams0 = dirPcssParams0,
            dirPcssParams1 = dirPcssParams1,
            pcssBlockerSampleCount = pcssBlockerSampleCount,
            pcssFilterSampleCount = pcssFilterSampleCount,
            pcssJitterFrameIndex = pcssJitterFrameIndex
        };

        renderGraph.Blackboard.Add(ref vsmData);
    }

    private Identifier<RGTexture> RecordVsmDebugView(RenderGraph renderGraph, Identifier<RGTexture> target, Identifier<RGTexture> depthTexture, uint2 screenSize)
    {
        _ = screenSize;

        ref readonly var vsmData = ref renderGraph.Blackboard.TryGet<VsmPassData>(out var hasVsm);
        if (!hasVsm || !vsmData.physicalPagePool.IsValid || !_vsmPipelineResource.vsmDebugVisualizeShader.IsValid)
        {
            return target;
        }

        using var builder = renderGraph.AddComputeRenderPass<VsmDebugPassData>("VsmDebugVisualize");
        builder.UseTexture(target, AccessFlags.ReadWrite);
        builder.UseTexture(depthTexture, AccessFlags.Read);
        builder.UseBuffer(vsmData.pageTable, AccessFlags.Read);
        builder.UseBuffer(vsmData.dynamicPageTable, AccessFlags.Read);
        builder.UseBuffer(vsmData.pageFlags, AccessFlags.Read);
        builder.UseBuffer(vsmData.receiverMask, AccessFlags.Read);
        builder.UseBuffer(vsmData.statsBuffer, AccessFlags.Read);

        builder.SetPassData(new VsmDebugPassData
        {
            shader = _vsmPipelineResource.vsmDebugVisualizeShader,
            target = target,
            depthTexture = depthTexture,
            pageTable = vsmData.pageTable,
            dynamicPageTable = vsmData.dynamicPageTable,
            pageFlags = vsmData.pageFlags,
            receiverMask = vsmData.receiverMask,
            statsBuffer = vsmData.statsBuffer,
            projBufferSrv = vsmData.projectionDataBufferSrv,
            debugMode = (uint)_settings.DebugMode,
            clipmapCount = vsmData.clipmapCount,
            firstLevelExtent = vsmData.firstLevelExtent,
            lodBias = vsmData.lodBias,
            dynamicLodBias = vsmData.dynamicLodBias,
            poolPressure = vsmData.poolPressure
        });

        builder.SetRenderFunc<VsmDebugPassData>(static (ref readonly passData, computeCtx) =>
        {
            var props = new LightingVsmDebugVisualizeShaderProperties
            {
                targetUav = computeCtx.GetActualBindlessIndex(passData.target, BindlessAccess.UnorderedAccess),
                depthTextureSrv = computeCtx.GetActualBindlessIndex(passData.depthTexture, BindlessAccess.ShaderResource),
                vsmPageTableSrv = computeCtx.GetActualBindlessIndex(passData.pageTable, BindlessAccess.ShaderResource),
                vsmDynamicPageTableSrv = computeCtx.GetActualBindlessIndex(passData.dynamicPageTable, BindlessAccess.ShaderResource),
                vsmPageFlagsSrv = computeCtx.GetActualBindlessIndex(passData.pageFlags, BindlessAccess.ShaderResource),
                vsmReceiverMaskSrv = computeCtx.GetActualBindlessIndex(passData.receiverMask, BindlessAccess.ShaderResource),
                vsmProjectionBufferSrv = passData.projBufferSrv,
                vsmStatsSrv = computeCtx.GetActualBindlessIndex(passData.statsBuffer, BindlessAccess.ShaderResource),
                debugMode = passData.debugMode,
                clipmapCount = passData.clipmapCount,
                firstLevelExtent = passData.firstLevelExtent,
                lodBias = passData.lodBias,
                dynamicLodBias = passData.dynamicLodBias,
                poolPressure = passData.poolPressure
            };

            computeCtx.SetActiveCompute(passData.shader, 0);
            computeCtx.SetPassProperties(in props);
            computeCtx.DispatchCompute(((uint)computeCtx.ScreenSize.x + 7u) / 8u, ((uint)computeCtx.ScreenSize.y + 7u) / 8u, 1u);
        });

        return target;
    }
}
