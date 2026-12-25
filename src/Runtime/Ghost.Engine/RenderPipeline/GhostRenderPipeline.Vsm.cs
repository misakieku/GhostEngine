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
using Ghost.Graphics.Utilities;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.Mathematics;
using Misaki.HighPerformance.Mathematics.Geometry;
using System.Runtime.InteropServices;

namespace Ghost.Engine.RenderPipeline;

internal unsafe partial class GhostRenderPipeline
{
    [GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/VsmConstants.hlsl")]
    private struct VsmConstants
    {
        public const uint VSM_PAGE_SIZE = 128u;
        public const uint VSM_LOG2_PAGE_SIZE = 7u;
        public const uint VSM_LEVEL0_DIM_PAGES_XY = 128u;
        public const uint VSM_VIRTUAL_MAX_RESOLUTION_XY = 16384u;
        public const uint VSM_MAX_MIP_LEVELS = 8u;
        public const uint VSM_PAGE_TABLE_SIZE_PER_VSM = 21845u;
        public const uint VSM_PHYSICAL_POOL_WIDTH_PAGES = 64u;
        public const uint VSM_DEFAULT_MAX_PHYSICAL_PAGES = 4096u;

        public const uint VSM_FLAG_ALLOCATED = 0x01u;
        public const uint VSM_FLAG_STATIC_UNCACHED = 0x02u;
        public const uint VSM_FLAG_DYNAMIC_UNCACHED = 0x04u;
        public const uint VSM_FLAG_DETAIL_GEOMETRY = 0x08u;
        public const uint VSM_FLAG_NEEDS_STATIC_COPY = 0x10u;
        public const uint VSM_FLAG_DIRTY = 0x20u;
        public const uint VSM_FLAG_IS_SINGLE_PAGE = 0x40u;

        public const uint VSM_REQ_ALLOCATE_STATIC = 0x01u;
        public const uint VSM_REQ_ALLOCATE_DYNAMIC = 0x02u;
        public const uint VSM_REQ_INVALIDATE_STATIC = 0x04u;
        public const uint VSM_REQ_INVALIDATE_DYNAMIC = 0x08u;
        public const uint VSM_REQ_WPO_FORCE_DYNAMIC = 0x10u;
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
        public float4 params0; // x: worldTexelSize, y: normalBias, z: slopeBias, w: ndcDepthScale
        public uint4 meta0;    // x: pageTableOffset, y: clipmapIndex, z: renderingLayerMask, w: pageTableSrv
        public int4 cornerOffset; // xy: toroidal wrap offset, zw: reserved
        public float lodErrorThreshold;
        public uint pad0;
        public uint pad1;
        public uint pad2;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct VsmDirtyBounds
    {
        public float4 worldMin;
        public float4 worldMax;
    }

    private struct VsmInstanceBoundsRecord
    {
        public float4x4 localToWorld;
        public AABB worldBounds;
        public byte castsShadow;
    }

    private struct VsmScrollInvalidatePassData
    {
        public Handle<ComputeShader> shader;
        public Identifier<RGBuffer> pageTable;
        public Identifier<RGBuffer> pageMeta;
        public uint scrollRectsSrv;
        public uint scrollRectCount;
        public uint maxStripPages;
    }

    private struct VsmInvalidateInstancesPassData
    {
        public Handle<ComputeShader> shader;
        public Identifier<RGBuffer> pageTable;
        public Identifier<RGBuffer> pageFlags;
        public uint projBufferSrv;
        public uint dirtyBoundsSrv;
        public uint dirtyBoundsCount;
        public uint clipmapCount;
    }

    private struct VsmMarkPagesPassData
    {
        public Handle<ComputeShader> shader;
        public Identifier<RGTexture> depthTexture;
        public Identifier<RGBuffer> pageFlags;
        public uint projBufferSrv;
        public uint clipmapCount;
        public float firstLevelExtent;
        public float lodBias;
    }

    private struct VsmProcessCachePassData
    {
        public Handle<ComputeShader> shader;
        public Identifier<RGBuffer> pageTable;
        public Identifier<RGBuffer> pageFlags;
        public Identifier<RGBuffer> pageMeta;
        public Identifier<RGBuffer> statsBuffer;
        public Identifier<RGBuffer> pagesToClear;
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
    }

    private struct VsmAllocatePagesPassData
    {
        public Handle<ComputeShader> shader;
        public Identifier<RGBuffer> pageFlags;
        public Identifier<RGBuffer> pageTable;
        public Identifier<RGBuffer> pageMeta;
        public Identifier<RGBuffer> freeSlots;
        public Identifier<RGBuffer> evictSlots;
        public Identifier<RGBuffer> slotCounters;
        public Identifier<RGBuffer> statsBuffer;
        public Identifier<RGBuffer> pagesToClear;
        public uint totalVirtualPages;
        public uint maxPhysicalPages;
        public uint poolWidthPages;
        public uint frameNumber;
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

    private struct VsmCullPassData
    {
        public IWorkGraphProgram cullWorkGraphProgram;
        public Identifier<RGBuffer> visibleMeshlets;
        public Identifier<RGBuffer> counterBuffer;
        public Identifier<RGBuffer> pageFlags;
        public Identifier<RGBuffer> pageFlagMips;
        public uint instanceCount;
        public uint instanceChunkCount;
        public uint instanceChunksBuffer;
        public uint chunkInstanceIndicesBuffer;
        public uint projBufferSrv;
        public uint clipmapCount;
        public uint entrypointIndex;
        public uint maxVisibleMeshlets;
        public uint counterBufferSize;
        public float cullingThreshold;
    }

    private struct VsmRasterPassData
    {
        public Identifier<RGTexture> physicalPagePool;
        public Identifier<RGBuffer> pageTable;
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
        public Identifier<RGBuffer> pageTable;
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
        public Identifier<RGTexture> physicalPagePool;
        public Identifier<RGBuffer> pageTable;
        public Identifier<RGBuffer> pageFlags;
        public Identifier<RGBuffer> statsBuffer;
        public uint projBufferSrv;
        public uint debugMode;
        public uint clipmapCount;
        public uint maxPhysicalPages;
        public float firstLevelExtent;
        public float lodBias;
    }

    private UnsafeList<VsmInstanceBoundsRecord> _vsmInstances = new(256, AllocationHandle.Persistent);
    private UnsafeList<VsmDirtyBounds> _vsmPendingDirtyBounds = new(64, AllocationHandle.Persistent);
    private bool _vsmDisposed;

    private void OnVsmInstanceUpdated(uint instanceId, in float4x4 localToWorld, in AABB localBounds, ShadowCastingMode shadowCastingMode)
    {
        var idx = (int)instanceId;
        var castsShadow = shadowCastingMode != ShadowCastingMode.Off;
        var castsShadowByte = (byte)(castsShadow ? 1 : 0);

        if (idx < _vsmInstances.Count)
        {
            ref readonly var existing = ref _vsmInstances[idx];
            if (existing.castsShadow == castsShadowByte && MathUtility.MatrixEquals(in existing.localToWorld, in localToWorld))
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
        if (record.castsShadow != 0)
        {
            _vsmPendingDirtyBounds.Add(new VsmDirtyBounds
            {
                worldMin = new float4(record.worldBounds.Min, 0.0f),
                worldMax = new float4(record.worldBounds.Max, 0.0f)
            });
        }

        var worldBounds = MathUtility.TransformAABB(in localBounds, in localToWorld);
        record.localToWorld = localToWorld;
        record.worldBounds = worldBounds;
        record.castsShadow = castsShadowByte;

        if (castsShadow)
        {
            _vsmPendingDirtyBounds.Add(new VsmDirtyBounds
            {
                worldMin = new float4(worldBounds.Min, 0.0f),
                worldMax = new float4(worldBounds.Max, 0.0f)
            });
        }
    }

    private void OnVsmInstanceRemoved(uint instanceId)
    {
        var idx = (int)instanceId;
        if (idx < 0 || idx >= _vsmInstances.Count)
        {
            return;
        }

        if (_vsmInstances[idx].castsShadow != 0)
        {
            _vsmPendingDirtyBounds.Add(new VsmDirtyBounds
            {
                worldMin = new float4(_vsmInstances[idx].worldBounds.Min, 0.0f),
                worldMax = new float4(_vsmInstances[idx].worldBounds.Max, 0.0f)
            });
        }

        _vsmInstances[idx] = default;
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

    private uint ComputeVsmClipmapViewsAndScroll(ResourceContext ctx, in DirectionalLightRequest dirRequest, in RenderRequest request, VsmViewResource vsmResource, out uint scrollRectsSrv, out uint scrollRectCount, out uint maxStripPages, out bool didFullReset)
    {
        var clipmapCount = vsmResource.ClipmapLevelCount;
        var firstExtent = _settings.VsmClipmapFirstLevelExtent;
        var lodBias = _settings.VsmResolutionLodBias;
        var cameraPosWS = request.view.localToWorld.c3.xyz;
        var lightDir = math.normalize(dirRequest.light.directionWS);
        var lightUp = math.abs(lightDir.y) > 0.99f ? new float3(0.0f, 0.0f, 1.0f) : new float3(0.0f, 1.0f, 0.0f);
        var lightRight = math.normalize(math.cross(lightUp, lightDir));
        lightUp = math.cross(lightDir, lightRight);

        var needsReset = vsmResource.NeedsFullReset
            || math.dot(vsmResource.LastLightDir, lightDir) < 0.99999f
            || vsmResource.LastFirstLevelExtent != firstExtent
            || vsmResource.LastLodBias != lodBias;

        if (needsReset)
        {
            vsmResource.NeedsFullReset = false;
            vsmResource.CacheFrameIndex = 1u;
            vsmResource.LastLightDir = lightDir;
            vsmResource.LastFirstLevelExtent = firstExtent;
            vsmResource.LastLodBias = lodBias;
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

        var pageTableSrv = ctx.ResourceDatabase.GetBindlessIndex(vsmResource.PageTableBuffer.AsResource(), BindlessAccess.ShaderResource);
        var lodScale = dirRequest.shadowData.lodErrorScale > 0.0f ? dirRequest.shadowData.lodErrorScale : 1.0f;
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

            // Virtual UV +V goes along -lightUp, so negate snappedPageY for toroidal wrap cancellation.
            var newCorner = new int2(snappedPageX & 127, (-snappedPageY) & 127);
            ref var state = ref vsmResource.ClipmapStates[level];
            var pageTableOffset = level * VsmViewResource.PAGES_PER_CLIPMAP;

            if (!needsReset && state.isInitialized)
            {
                var deltaX = snappedPageX - state.snappedPageCoord.x;
                var deltaY = (-snappedPageY) - (-state.snappedPageCoord.y);
                if (Math.Abs(deltaX) >= 128 || Math.Abs(deltaY) >= 128)
                {
                    // Teleport: invalidate whole clipmap level.
                    scrollRects[(int)scrollRectCount++] = new uint4(pageTableOffset, 0u, 128u, 0u);
                    maxStripPages = 128u * 128u;
                }
                else
                {
                    if (deltaX > 0)
                    {
                        var count = (uint)deltaX;
                        scrollRects[(int)scrollRectCount++] = new uint4(pageTableOffset, (uint)state.cornerOffset.x, count, 0u);
                        maxStripPages = Math.Max(maxStripPages, count * 128u);
                    }
                    else if (deltaX < 0)
                    {
                        var count = (uint)(-deltaX);
                        scrollRects[(int)scrollRectCount++] = new uint4(pageTableOffset, (uint)newCorner.x, count, 0u);
                        maxStripPages = Math.Max(maxStripPages, count * 128u);
                    }

                    if (deltaY > 0)
                    {
                        var count = (uint)deltaY;
                        scrollRects[(int)scrollRectCount++] = new uint4(pageTableOffset, (uint)state.cornerOffset.y, count, 1u);
                        maxStripPages = Math.Max(maxStripPages, count * 128u);
                    }
                    else if (deltaY < 0)
                    {
                        var count = (uint)(-deltaY);
                        scrollRects[(int)scrollRectCount++] = new uint4(pageTableOffset, (uint)newCorner.y, count, 1u);
                        maxStripPages = Math.Max(maxStripPages, count * 128u);
                    }
                }
            }

            state.snappedPageCoord = new int2(snappedPageX, snappedPageY);
            state.cornerOffset = newCorner;
            state.isInitialized = true;

            // Anchor orthographic depth at world-space Z = 0 along lightDir so cached page depths stay invariant as the camera moves.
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
                meta0 = new uint4(pageTableOffset, level, dirRequest.shadowData.renderingLayerMask, pageTableSrv),
                cornerOffset = new int4(newCorner.x, newCorner.y, 0, 0),
                lodErrorThreshold = lodThreshold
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
        _vsmPendingDirtyBounds.Clear();

        return ctx.ResourceDatabase.GetBindlessIndex(buf.AsResource(), BindlessAccess.ShaderResource);
    }

    private void AddVsmPasses(RenderGraph renderGraph, scoped in ResourceContext ctx, in RenderRequest request, GhostRenderPayload ghostPayload, VsmViewResource vsmResource, in ShadowSettings shadowSettings, Identifier<RGTexture> depthTexture)
    {
        _ = shadowSettings;

        if (!vsmResource.PhysicalPagePool.IsValid || ghostPayload.PrimaryDirectionalLightIndex < 0)
        {
            return;
        }

        ref readonly var dirRequest = ref ghostPayload.DirectionalLightRequests[ghostPayload.PrimaryDirectionalLightIndex];
        if (dirRequest.light.castShadows == 0 || dirRequest.light.shadowDimmer <= 0.0f)
        {
            return;
        }

        var projBufferSrv = ComputeVsmClipmapViewsAndScroll(ctx, in dirRequest, in request, vsmResource, out var scrollRectsSrv, out var scrollRectCount, out var maxStripPages, out var didFullReset);
        var dirtyBoundsSrv = UploadDirtyBounds(ctx, out var dirtyBoundsCount);
        var frameNumber = vsmResource.CacheFrameIndex;

        var physPool = renderGraph.ImportTexture(vsmResource.PhysicalPagePool, ResourceBarrierData.Common, ResourceBarrierData.Common);
        var pageTable = renderGraph.ImportBuffer(vsmResource.PageTableBuffer, ResourceBarrierData.Common, ResourceBarrierData.Common);
        var pageFlags = renderGraph.ImportBuffer(vsmResource.PageFlagsBuffer, ResourceBarrierData.Common, ResourceBarrierData.Common);
        var pageFlagMips = renderGraph.ImportBuffer(vsmResource.PageFlagMipsBuffer, ResourceBarrierData.Common, ResourceBarrierData.Common);
        var pageMeta = renderGraph.ImportBuffer(vsmResource.PhysicalPageMetaBuffer, ResourceBarrierData.Common, ResourceBarrierData.Common);
        var freeSlots = renderGraph.ImportBuffer(vsmResource.FreeSlotsBuffer, ResourceBarrierData.Common, ResourceBarrierData.Common);
        var evictSlots = renderGraph.ImportBuffer(vsmResource.EvictSlotsBuffer, ResourceBarrierData.Common, ResourceBarrierData.Common);
        var slotCounters = renderGraph.ImportBuffer(vsmResource.SlotCountersBuffer, ResourceBarrierData.Common, ResourceBarrierData.Common);
        var statsBuffer = renderGraph.ImportBuffer(vsmResource.StatsBuffer, ResourceBarrierData.Common, ResourceBarrierData.Common);
        var pagesToClear = renderGraph.ImportBuffer(vsmResource.PagesToClearBuffer, ResourceBarrierData.Common, ResourceBarrierData.Common);
        var clearIndirectArgs = renderGraph.ImportBuffer(vsmResource.ClearIndirectArgsBuffer, ResourceBarrierData.Common, ResourceBarrierData.Common);

        var virtualPagesBytes = (ulong)vsmResource.TotalVirtualPages * sizeof(uint);
        if (didFullReset)
        {
            renderGraph.AddClearBufferPass(pageTable, _meshPipelineResource.clearBufferShader, virtualPagesBytes, passName: "VsmResetPageTable");
        }

        renderGraph.AddClearBufferPass(pageFlags, _meshPipelineResource.clearBufferShader, virtualPagesBytes, passName: "VsmClearPageFlags");
        renderGraph.AddClearBufferPass(slotCounters, _meshPipelineResource.clearBufferShader, VsmViewResource.SLOT_COUNTERS_SIZE_BYTES, passName: "VsmClearSlotCounters");
        renderGraph.AddClearBufferPass(statsBuffer, _meshPipelineResource.clearBufferShader, VsmViewResource.STATS_BUFFER_SIZE_BYTES, passName: "VsmClearStats");

        if (scrollRectCount > 0u)
        {
            using var builder = renderGraph.AddComputeRenderPass<VsmScrollInvalidatePassData>("VsmScrollInvalidate");
            builder.UseBuffer(pageTable, AccessFlags.ReadWrite);
            builder.UseBuffer(pageMeta, AccessFlags.ReadWrite);

            builder.SetPassData(new VsmScrollInvalidatePassData
            {
                shader = _vsmPipelineResource.vsmScrollInvalidateShader,
                pageTable = pageTable,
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
                    pageMetaUav = computeCtx.GetActualBindlessIndex(passData.pageMeta, BindlessAccess.UnorderedAccess),
                    scrollRectsSrv = passData.scrollRectsSrv,
                    scrollRectCount = passData.scrollRectCount
                };

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(in props);
                computeCtx.DispatchCompute((passData.maxStripPages + 63u) / 64u, passData.scrollRectCount, 1u);
            });
        }

        if (!didFullReset && dirtyBoundsCount > 0u)
        {
            using var builder = renderGraph.AddComputeRenderPass<VsmInvalidateInstancesPassData>("VsmInvalidateInstances");
            builder.UseBuffer(pageTable, AccessFlags.Read);
            builder.UseBuffer(pageFlags, AccessFlags.ReadWrite);

            builder.SetPassData(new VsmInvalidateInstancesPassData
            {
                shader = _vsmPipelineResource.vsmInvalidateInstancesShader,
                pageTable = pageTable,
                pageFlags = pageFlags,
                projBufferSrv = projBufferSrv,
                dirtyBoundsSrv = dirtyBoundsSrv,
                dirtyBoundsCount = dirtyBoundsCount,
                clipmapCount = vsmResource.ClipmapLevelCount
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
                    pageFlagsUav = computeCtx.GetActualBindlessIndex(passData.pageFlags, BindlessAccess.UnorderedAccess),
                    dirtyBoundsCount = passData.dirtyBoundsCount,
                    clipmapCount = passData.clipmapCount
                };

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(in props);
                computeCtx.DispatchCompute((passData.dirtyBoundsCount + 63u) / 64u, passData.clipmapCount, 1u);
            });
        }

        using (var builder = renderGraph.AddComputeRenderPass<VsmMarkPagesPassData>("VsmMarkPages"))
        {
            builder.UseTexture(depthTexture, AccessFlags.Read);
            builder.UseBuffer(pageFlags, AccessFlags.ReadWrite);

            builder.SetPassData(new VsmMarkPagesPassData
            {
                shader = _vsmPipelineResource.vsmMarkPagesShader,
                depthTexture = depthTexture,
                pageFlags = pageFlags,
                projBufferSrv = projBufferSrv,
                clipmapCount = vsmResource.ClipmapLevelCount,
                firstLevelExtent = _settings.VsmClipmapFirstLevelExtent,
                lodBias = _settings.VsmResolutionLodBias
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
                    clipmapCount = passData.clipmapCount,
                    firstLevelExtent = passData.firstLevelExtent,
                    lodBias = passData.lodBias
                };

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(in props);
                computeCtx.DispatchCompute(((uint)computeCtx.ScreenSize.x + 7u) / 8u, ((uint)computeCtx.ScreenSize.y + 7u) / 8u, 1u);
            });
        }

        if (!didFullReset)
        {
            using var builder = renderGraph.AddComputeRenderPass<VsmProcessCachePassData>("VsmProcessCache");
            builder.UseBuffer(pageTable, AccessFlags.ReadWrite);
            builder.UseBuffer(pageFlags, AccessFlags.ReadWrite);
            builder.UseBuffer(pageMeta, AccessFlags.ReadWrite);
            builder.UseBuffer(statsBuffer, AccessFlags.ReadWrite);
            builder.UseBuffer(pagesToClear, AccessFlags.Write);

            builder.SetPassData(new VsmProcessCachePassData
            {
                shader = _vsmPipelineResource.vsmProcessCacheShader,
                pageTable = pageTable,
                pageFlags = pageFlags,
                pageMeta = pageMeta,
                statsBuffer = statsBuffer,
                pagesToClear = pagesToClear,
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
                    pageFlagsUav = computeCtx.GetActualBindlessIndex(passData.pageFlags, BindlessAccess.UnorderedAccess),
                    pageMetaUav = computeCtx.GetActualBindlessIndex(passData.pageMeta, BindlessAccess.UnorderedAccess),
                    statsUav = computeCtx.GetActualBindlessIndex(passData.statsBuffer, BindlessAccess.UnorderedAccess),
                    pagesToClearUav = computeCtx.GetActualBindlessIndex(passData.pagesToClear, BindlessAccess.UnorderedAccess),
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
            builder.UseBuffer(pageMeta, AccessFlags.Read);
            builder.UseBuffer(freeSlots, AccessFlags.Write);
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
                frameNumber = frameNumber
            });

            builder.SetRenderFunc<VsmCollectFreeSlotsPassData>(static (ref readonly passData, computeCtx) =>
            {
                if (!passData.shader.IsValid)
                {
                    return;
                }

                var props = new LightingVsmCollectFreeSlotsShaderProperties
                {
                    pageMetaSrv = computeCtx.GetActualBindlessIndex(passData.pageMeta, BindlessAccess.ShaderResource),
                    freeSlotsUav = computeCtx.GetActualBindlessIndex(passData.freeSlots, BindlessAccess.UnorderedAccess),
                    evictSlotsUav = computeCtx.GetActualBindlessIndex(passData.evictSlots, BindlessAccess.UnorderedAccess),
                    slotCountersUav = computeCtx.GetActualBindlessIndex(passData.slotCounters, BindlessAccess.UnorderedAccess),
                    maxPhysicalPages = passData.maxPhysicalPages,
                    frameNumber = passData.frameNumber
                };

                computeCtx.SetActiveCompute(passData.shader, 0);
                computeCtx.SetPassProperties(in props);
                computeCtx.DispatchCompute((passData.maxPhysicalPages + 63u) / 64u, 1u, 1u);
            });
        }

        using (var builder = renderGraph.AddComputeRenderPass<VsmAllocatePagesPassData>("VsmAllocatePages"))
        {
            builder.UseBuffer(pageFlags, AccessFlags.ReadWrite);
            builder.UseBuffer(pageTable, AccessFlags.ReadWrite);
            builder.UseBuffer(pageMeta, AccessFlags.ReadWrite);
            builder.UseBuffer(freeSlots, AccessFlags.Read);
            builder.UseBuffer(evictSlots, AccessFlags.Read);
            builder.UseBuffer(slotCounters, AccessFlags.ReadWrite);
            builder.UseBuffer(statsBuffer, AccessFlags.ReadWrite);
            builder.UseBuffer(pagesToClear, AccessFlags.Write);

            builder.SetPassData(new VsmAllocatePagesPassData
            {
                shader = _vsmPipelineResource.vsmAllocatePagesShader,
                pageFlags = pageFlags,
                pageTable = pageTable,
                pageMeta = pageMeta,
                freeSlots = freeSlots,
                evictSlots = evictSlots,
                slotCounters = slotCounters,
                statsBuffer = statsBuffer,
                pagesToClear = pagesToClear,
                totalVirtualPages = vsmResource.TotalVirtualPages,
                maxPhysicalPages = vsmResource.MaxPhysicalPages,
                poolWidthPages = vsmResource.PoolWidthPages,
                frameNumber = frameNumber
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
                    pageMetaUav = computeCtx.GetActualBindlessIndex(passData.pageMeta, BindlessAccess.UnorderedAccess),
                    freeSlotsSrv = computeCtx.GetActualBindlessIndex(passData.freeSlots, BindlessAccess.ShaderResource),
                    evictSlotsSrv = computeCtx.GetActualBindlessIndex(passData.evictSlots, BindlessAccess.ShaderResource),
                    slotCountersUav = computeCtx.GetActualBindlessIndex(passData.slotCounters, BindlessAccess.UnorderedAccess),
                    statsUav = computeCtx.GetActualBindlessIndex(passData.statsBuffer, BindlessAccess.UnorderedAccess),
                    pagesToClearUav = computeCtx.GetActualBindlessIndex(passData.pagesToClear, BindlessAccess.UnorderedAccess),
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

        using (var builder = renderGraph.AddComputeRenderPass<VsmBuildPageFlagMipsPassData>("VsmBuildPageFlagMips"))
        {
            builder.UseBuffer(pageFlags, AccessFlags.Read);
            builder.UseBuffer(pageFlagMips, AccessFlags.Write);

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

        using (var builder = renderGraph.AddComputeRenderPass<VsmPrepareClearArgsPassData>("VsmPrepareClearArgs"))
        {
            builder.UseBuffer(statsBuffer, AccessFlags.Read);
            builder.UseBuffer(clearIndirectArgs, AccessFlags.Write);

            builder.SetPassData(new VsmPrepareClearArgsPassData
            {
                shader = _vsmPipelineResource.vsmPrepareClearArgsShader,
                statsBuffer = statsBuffer,
                clearIndirectArgs = clearIndirectArgs,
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

        _vsmPipelineResource.EnsureWorkGraphProgram(_renderEngine);
        var cullProgram = _vsmPipelineResource.vsmCullWorkGraphProgram;
        if (cullProgram != null && ghostPayload.InstanceCount > 0u)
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
            using (var builder = renderGraph.AddComputeRenderPass<VsmCullPassData>("VsmCull"))
            {
                unbinnedMeshlets = builder.CreateBuffer(new BufferDesc
                {
                    Size = visibleBufferSize,
                    Stride = entrySize,
                    Usage = BufferUsage.Structured | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
                }, "VSM_UnbinnedMeshlets");

                counterBuffer = builder.CreateBuffer(new BufferDesc
                {
                    Size = counterBufferSize,
                    Stride = 4,
                    Usage = BufferUsage.Raw | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
                }, "VSM_CounterBuffer");

                builder.AllowPassCulling(false);
                builder.UseBuffer(unbinnedMeshlets, AccessFlags.Write);
                builder.UseBuffer(counterBuffer, AccessFlags.Write);
                builder.UseBuffer(pageFlags, AccessFlags.Read);
                builder.UseBuffer(pageFlagMips, AccessFlags.Read);

                builder.SetPassData(new VsmCullPassData
                {
                    cullWorkGraphProgram = cullProgram,
                    visibleMeshlets = unbinnedMeshlets,
                    counterBuffer = counterBuffer,
                    pageFlags = pageFlags,
                    pageFlagMips = pageFlagMips,
                    instanceCount = ghostPayload.InstanceCount,
                    instanceChunkCount = _gpuScene.InstanceChunkCount,
                    instanceChunksBuffer = _gpuScene.InstanceChunksBufferSrvIndex,
                    chunkInstanceIndicesBuffer = _gpuScene.ChunkInstanceIndicesBufferSrvIndex,
                    projBufferSrv = projBufferSrv,
                    clipmapCount = vsmResource.ClipmapLevelCount,
                    entrypointIndex = entrypointIndex,
                    maxVisibleMeshlets = _settings.MaxVisibleMeshletsOnScreen,
                    counterBufferSize = counterBufferSize,
                    cullingThreshold = _settings.InstanceCullingThreshold
                });

                builder.SetRenderFunc<VsmCullPassData>(static (ref readonly passData, computeCtx) =>
                {
                    var props = new InternalVsmCullGraphShaderProperties
                    {
                        visibleMeshletsUav = computeCtx.GetActualBindlessIndex(passData.visibleMeshlets, BindlessAccess.UnorderedAccess),
                        counterBufferUav = computeCtx.GetActualBindlessIndex(passData.counterBuffer, BindlessAccess.UnorderedAccess),
                        counterBufferDwordCount = passData.counterBufferSize >> 2,
                        maxVisibleMeshlets = passData.maxVisibleMeshlets,
                        instanceCount = passData.instanceCount,
                        instanceChunkCount = passData.instanceChunkCount,
                        instanceChunksBuffer = passData.instanceChunksBuffer,
                        chunkInstanceIndicesBuffer = passData.chunkInstanceIndicesBuffer,
                        projBufferSrv = passData.projBufferSrv,
                        pageFlagsSrv = computeCtx.GetActualBindlessIndex(passData.pageFlags, BindlessAccess.ShaderResource),
                        pageFlagMipsSrv = computeCtx.GetActualBindlessIndex(passData.pageFlagMips, BindlessAccess.ShaderResource),
                        clipmapCount = passData.clipmapCount,
                        cullingThreshold = passData.cullingThreshold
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
            using (var builder = renderGraph.AddComputeRenderPass<PrepareIndirectArgsPassData>("VsmPrepareIndirectArgs"))
            {
                indirectArgs = builder.CreateBuffer(new BufferDesc
                {
                    Size = CullCommon.GetIndirectArgsBufferSize(maxVariants),
                    Stride = 4,
                    Usage = BufferUsage.IndirectArgument | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
                }, "VSM_IndirectArgs");

                binOffsets = builder.CreateBuffer(new BufferDesc
                {
                    Size = CullCommon.GetBinOffsetsBufferSize(maxVariants),
                    Stride = 4,
                    Usage = BufferUsage.Raw | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
                }, "VSM_BinOffsets");

                binScatterCounters = builder.CreateBuffer(new BufferDesc
                {
                    Size = CullCommon.GetBinOffsetsBufferSize(maxVariants),
                    Stride = 4,
                    Usage = BufferUsage.Raw | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
                }, "VSM_BinScatterCounters");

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
            using (var builder = renderGraph.AddComputeRenderPass<ScatterMeshletsPassData>("VsmScatterMeshlets"))
            {
                binnedMeshlets = builder.CreateBuffer(new BufferDesc
                {
                    Size = visibleBufferSize,
                    Stride = entrySize,
                    Usage = BufferUsage.Structured | BufferUsage.UnorderedAccess | BufferUsage.ShaderResource
                }, "VSM_BinnedMeshlets");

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

            using (var builder = renderGraph.AddUnsafeRenderPass<VsmRasterPassData>("VsmRasterHw"))
            {
                builder.UseRandomAccessTexture(physPool);
                builder.UseBuffer(pageTable, AccessFlags.Read);
                builder.UseBuffer(binnedMeshlets, AccessFlags.Read);
                builder.UseBuffer(binOffsets, AccessFlags.Read);
                builder.UseBuffer(indirectArgs, AccessFlags.Read);

                builder.AllowAsyncComputeOverlap(true);

                builder.SetPassData(new VsmRasterPassData
                {
                    physicalPagePool = physPool,
                    pageTable = pageTable,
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

                    DispatchVsmShadowGeometryBins(unsafeCtx, passData.variantRegistry, passData.commandSignature, actualIndirectBuf, binnedSrv, passData.projBufferSrv, binOffsetsSrv, physPoolUav);
                });
            }

            using (var builder = renderGraph.AddComputeRenderPass<VsmSwRasterPassData>("VsmRasterSw"))
            {
                builder.UseTexture(physPool, AccessFlags.ReadWrite);
                builder.UseBuffer(pageTable, AccessFlags.Read);
                builder.UseBuffer(binnedMeshlets, AccessFlags.Read);
                builder.UseBuffer(binOffsets, AccessFlags.Read);
                builder.UseBuffer(indirectArgs, AccessFlags.Read);

                builder.SetPassData(new VsmSwRasterPassData
                {
                    shader = _vsmPipelineResource.vsmRasterizeSwShader,
                    physicalPagePool = physPool,
                    pageTable = pageTable,
                    binnedMeshlets = binnedMeshlets,
                    binOffsetsBuffer = binOffsets,
                    indirectArgs = indirectArgs,
                    commandSignature = _dispatchCommandSignature,
                    projBufferSrv = projBufferSrv,
                    swIndirectOffset = CullCommon.INDIRECT_OFFSET_PASS1_VARIANTS + 16u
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
                        pageTableSrv = computeCtx.GetActualBindlessIndex(passData.pageTable, BindlessAccess.ShaderResource),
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

        var vsmData = new VsmPassData
        {
            physicalPagePool = physPool,
            pageTable = pageTable,
            pageFlags = pageFlags,
            statsBuffer = statsBuffer,
            projectionDataBufferSrv = projBufferSrv,
            clipmapCount = vsmResource.ClipmapLevelCount,
            maxPhysicalPages = vsmResource.MaxPhysicalPages,
            firstLevelExtent = _settings.VsmClipmapFirstLevelExtent,
            lodBias = _settings.VsmResolutionLodBias,
            normalBias = dirRequest.shadowData.normalBias,
            slopeBias = dirRequest.shadowData.depthBias,
            poolWidthPages = vsmResource.PoolWidthPages,
            poolHeightPages = vsmResource.PoolHeightPages
        };

        renderGraph.Blackboard.Add(ref vsmData);
    }

    private static void DispatchVsmShadowGeometryBins(IUnsafeRenderContext unsafeCtx, ShaderVariantRegistry variantRegistry, ICommandSignature commandSignature, Handle<GPUBuffer> actualIndirectBuf, uint binnedMeshletsSrv, uint projBufferSrv, uint binOffsetsSrv, uint physPoolUav)
    {
        var variants = variantRegistry.GetVariants(PassSemantic.VsmShadow);
        if (variants.Length == 0)
        {
            return;
        }

        for (var i = 0; i < variants.Length; i++)
        {
            var variantIndex = variants[i];
            if (!variantRegistry.IsBytecodeReady(variantIndex))
            {
                continue;
            }

            ref readonly var opaqueVariant = ref variantRegistry.GetVariant(variantIndex);
            if (opaqueVariant.Shader.IsValid && unsafeCtx.TrySetActiveShaderPass(opaqueVariant.Shader, PassSemantic.VsmShadow))
            {
                unsafeCtx.SetUserData(binnedMeshletsSrv, projBufferSrv, binOffsetsSrv, physPoolUav << 8);
                unsafeCtx.ExecuteIndirect(commandSignature, 1u, actualIndirectBuf, 0ul);
                break;
            }
        }

        for (var i = 0; i < variants.Length; i++)
        {
            var variantIndex = variants[i];
            if (!variantRegistry.IsBytecodeReady(variantIndex))
            {
                continue;
            }

            ref readonly var variant = ref variantRegistry.GetVariant(variantIndex);
            if (variant.Shader.IsValid && unsafeCtx.TrySetActiveShaderPass(variant.Shader, PassSemantic.VsmShadow))
            {
                var targetVariant = 2u + (uint)variantIndex.Value;
                unsafeCtx.SetUserData(binnedMeshletsSrv, projBufferSrv, binOffsetsSrv, (physPoolUav << 8) | (targetVariant & 0xFFu));
                unsafeCtx.ExecuteIndirect(commandSignature, 1u, actualIndirectBuf, (ulong)targetVariant * INDIRECT_ARGS_STRIDE);
            }
        }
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
        builder.UseTexture(vsmData.physicalPagePool, AccessFlags.Read);
        builder.UseBuffer(vsmData.pageTable, AccessFlags.Read);
        builder.UseBuffer(vsmData.pageFlags, AccessFlags.Read);
        builder.UseBuffer(vsmData.statsBuffer, AccessFlags.Read);

        builder.SetPassData(new VsmDebugPassData
        {
            shader = _vsmPipelineResource.vsmDebugVisualizeShader,
            target = target,
            depthTexture = depthTexture,
            physicalPagePool = vsmData.physicalPagePool,
            pageTable = vsmData.pageTable,
            pageFlags = vsmData.pageFlags,
            statsBuffer = vsmData.statsBuffer,
            projBufferSrv = vsmData.projectionDataBufferSrv,
            debugMode = (uint)_settings.DebugMode,
            clipmapCount = vsmData.clipmapCount,
            maxPhysicalPages = vsmData.maxPhysicalPages,
            firstLevelExtent = vsmData.firstLevelExtent,
            lodBias = vsmData.lodBias
        });

        builder.SetRenderFunc<VsmDebugPassData>(static (ref readonly passData, computeCtx) =>
        {
            var props = new LightingVsmDebugVisualizeShaderProperties
            {
                targetUav = computeCtx.GetActualBindlessIndex(passData.target, BindlessAccess.UnorderedAccess),
                depthTextureSrv = computeCtx.GetActualBindlessIndex(passData.depthTexture, BindlessAccess.ShaderResource),
                vsmPhysicalPagePoolSrv = computeCtx.GetActualBindlessIndex(passData.physicalPagePool, BindlessAccess.ShaderResource),
                vsmPageTableSrv = computeCtx.GetActualBindlessIndex(passData.pageTable, BindlessAccess.ShaderResource),
                vsmPageFlagsSrv = computeCtx.GetActualBindlessIndex(passData.pageFlags, BindlessAccess.ShaderResource),
                vsmProjectionBufferSrv = passData.projBufferSrv,
                vsmStatsSrv = computeCtx.GetActualBindlessIndex(passData.statsBuffer, BindlessAccess.ShaderResource),
                debugMode = passData.debugMode,
                clipmapCount = passData.clipmapCount,
                maxPhysicalPages = passData.maxPhysicalPages,
                firstLevelExtent = passData.firstLevelExtent,
                lodBias = passData.lodBias
            };

            computeCtx.SetActiveCompute(passData.shader, 0);
            computeCtx.SetPassProperties(in props);
            computeCtx.DispatchCompute(((uint)computeCtx.ScreenSize.x + 7u) / 8u, ((uint)computeCtx.ScreenSize.y + 7u) / 8u, 1u);
        });

        return target;
    }
}
