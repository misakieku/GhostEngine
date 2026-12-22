using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Graphics;
using Ghost.Graphics.FrameScheduling;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;
using Ghost.Graphics.Utilities;
using Misaki.HighPerformance.Jobs;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.LowLevel.Utilities;
using System.Collections.Concurrent;
using System.IO.Compression;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;


namespace Ghost.Engine.Streaming;

public sealed unsafe partial class VirtualTextureStreamingManager
{
    internal bool TryMapPackedMipTail(Handle<GPUTexture> reservedTexture, in ResourceTilingInfo tilingInfo, uint vtStandardMipCount, uint arraySize, out UnsafeArray<uint> allocatedSlots)
    {
        // TODO: If scaling past ~8K-16K VTs or shrinking the pool below 512 MB, pack small mip tails into per-format 2D fallback atlases (sampled when minMip >= standardMipCount) to avoid 64 KB per-texture alignment waste without null-tile flashes.
        var slices = Math.Max(1u, arraySize);
        var extraDriverStandardMips = tilingInfo.StandardMipCount > vtStandardMipCount ? tilingInfo.StandardMipCount - vtStandardMipCount : 0u;
        var totalSubresourcesPerSlice = tilingInfo.StandardMipCount + tilingInfo.PackedMipCount;

        var totalTilesNeeded = tilingInfo.PackedTileCount * slices;
        for (var m = 0u; m < extraDriverStandardMips; m++)
        {
            var mip = vtStandardMipCount + m;
            var tiling = tilingInfo.SubresourceTilings[mip];
            totalTilesNeeded += tiling.WidthInTiles * tiling.HeightInTiles * slices;
        }

        if (totalTilesNeeded == 0)
        {
            allocatedSlots = default;
            return true;
        }

        allocatedSlots = new UnsafeArray<uint>((int)totalTilesNeeded, AllocationHandle.Persistent, AllocationOption.Clear);
        var updates = new UnsafeArray<TileMappingUpdate>((int)totalTilesNeeded, AllocationHandle.Persistent, AllocationOption.Clear);
        var allocated = 0u;

        try
        {
            for (var s = 0u; s < slices; s++)
            {
                // Map any borderline rectangular mips that the driver kept standard but TextureBaker put in the tail.
                for (var m = 0u; m < extraDriverStandardMips; m++)
                {
                    var mip = vtStandardMipCount + m;
                    var subresource = s * totalSubresourcesPerSlice + mip;
                    var tiling = tilingInfo.SubresourceTilings[subresource];
                    var count = tiling.WidthInTiles * tiling.HeightInTiles;
                    for (var t = 0u; t < count; t++)
                    {
                        if (!TryAllocPinned(ref allocatedSlots, ref updates, ref allocated, subresource, t % tiling.WidthInTiles, t / tiling.WidthInTiles))
                        {
                            allocatedSlots.Dispose();
                            allocatedSlots = default;
                            return false;
                        }
                    }
                }

                if (tilingInfo.PackedTileCount > 0)
                {
                    var packedSubresource = s * totalSubresourcesPerSlice + tilingInfo.StandardMipCount;
                    for (var p = 0u; p < tilingInfo.PackedTileCount; p++)
                    {
                        if (!TryAllocPinned(ref allocatedSlots, ref updates, ref allocated, packedSubresource, p, 0u))
                        {
                            allocatedSlots.Dispose();
                            allocatedSlots = default;
                            return false;
                        }
                    }
                }
            }

            FlushTileMappings();
            _copyQueue.UpdateTileMappings(reservedTexture, updates.AsSpan());
            if (_reservedTailSlots > 0u)
            {
                _reservedTailSlots = _reservedTailSlots > allocated ? _reservedTailSlots - allocated : 0u;
                if (_reservedTailSlots == 0u)
                {
                    _reservedTailExpireFrame = 0ul;
                }
            }
            return true;
        }
        finally
        {
            updates.Dispose();
        }

        bool TryAllocPinned(ref UnsafeArray<uint> slots, ref UnsafeArray<TileMappingUpdate> mappingUpdates, ref uint idx, uint subres, uint tx, uint ty)
        {
            if (!_tilePool.TryAllocateFreeSlot(VirtualTextureTilePool.INVALID_SLOT, VirtualTextureTilePool.INVALID_SLOT, _currentFrame, isPinned: true, out var slot))
            {
                if (!TryEvictOneTileToFreeSlot() || !_tilePool.TryAllocateFreeSlot(VirtualTextureTilePool.INVALID_SLOT, VirtualTextureTilePool.INVALID_SLOT, _currentFrame, isPinned: true, out slot))
                {
                    for (var k = 0u; k < idx; k++)
                    {
                        _tilePool.ReleaseSlot(slots[(int)k], _currentFrame, immediateFree: true);
                    }
                    return false;
                }
            }

            slots[(int)idx] = slot;
            _tilePool.ResolveHeapLocation(slot, out var heap, out var heapTileOffset);
            mappingUpdates[(int)idx] = new TileMappingUpdate
            {
                Subresource = subres,
                TileX = tx,
                TileY = ty,
                TileCount = 1u,
                Heap = heap,
                HeapTileOffset = heapTileOffset,
            };
            idx++;
            return true;
        }
    }

    internal uint RegisterVirtualTexture(ResourceManager resourceManager, Handle<GPUTexture> reservedTexture, in TextureContentHeader texHeader, in VirtualTextureHeader vtHeader, byte* mappedBasePtr, UnsafeArray<VirtualTextureMipInfo> mipInfos, UnsafeArray<VirtualTextureTileEntry> tileEntries, UnsafeArray<uint> packedTailSlots, ICommandBuffer graphicsCmd, string assetName, int backingFileId = PageReadRequest.INVALID_FILE_ID, long backingFileOffset = 0)
    {
        uint vtId;
        if (_freeTextureIds.TryDequeue(out vtId))
        {
        }
        else
        {
            vtId = (uint)_textures.Count;
            _textures.Add(default);
        }

        var regionW = vtHeader.standardMipCount > 0 ? (mipInfos.IsCreated ? mipInfos[0].tilesX : Unsafe.ReadUnaligned<VirtualTextureMipInfo>(mappedBasePtr + vtHeader.mipInfoOffset).tilesX) : 1u;
        var regionH = vtHeader.standardMipCount > 0 ? (mipInfos.IsCreated ? mipInfos[0].tilesY : Unsafe.ReadUnaligned<VirtualTextureMipInfo>(mappedBasePtr + vtHeader.mipInfoOffset).tilesY) : 1u;
        var arraySize = Math.Max(1u, vtHeader.arraySize);

        var minMipCpuData = new UnsafeArray<byte>((int)(regionW * regionH * arraySize), AllocationHandle.Persistent);
        minMipCpuData.AsSpan().Fill((byte)vtHeader.standardMipCount);

        var feedbackTex = Handle<GPUTexture>.Invalid;
        var feedbackUav = RHIUtility.INVALID_BINDLESS_INDEX;
        if (_samplerFeedbackSupported)
        {
            feedbackTex = _resourceAllocator.CreateSamplerFeedbackTexture(reservedTexture, vtHeader.tileWidthInTexels, vtHeader.tileHeightInTexels, $"{assetName}_Feedback");
            if (feedbackTex.IsValid)
            {
                feedbackUav = _resourceDatabase.GetBindlessIndex(feedbackTex.AsResource(), BindlessAccess.UnorderedAccess);
            }
        }

        var srvIndex = _resourceDatabase.GetBindlessIndex(reservedTexture.AsResource());

        lock (_groupLock)
        {
            var minMipOffset = AllocateMinMipSlice((uint)minMipCpuData.Length, out var minMipAlignedSize);
            EnsureTouchedBitmaskCapacity(vtId);

            var vtGeneration = _nextGeneration++;
            _textures.AsSpan()[(int)vtId] = new RegisteredTexture
            {
                vtId = vtId,
                generation = vtGeneration,
                reservedTexture = reservedTexture,
                feedbackTexture = feedbackTex,
                srvIndex = srvIndex,
                minMipOffset = minMipOffset,
                minMipAlignedSize = minMipAlignedSize,
                feedbackUavIndex = feedbackUav,
                groupAnchorVtId = INVALID_VT_ID,
                groupCompanions = new UnsafeList<uint>(4, AllocationHandle.Persistent),
                width = texHeader.width,
                height = texHeader.height,
                mipLevels = texHeader.mipLevels,
                arraySize = arraySize,
                standardMipCount = vtHeader.standardMipCount,
                regionWidth = regionW,
                regionHeight = regionH,
                tileWidthTexels = vtHeader.tileWidthInTexels,
                tileHeightTexels = vtHeader.tileHeightInTexels,
                bytesPerBlock = vtHeader.bytesPerBlock,
                totalTileCount = vtHeader.totalTileCount,
                mipInfoOffset = vtHeader.mipInfoOffset,
                tileDirectoryOffset = vtHeader.tileDirectoryOffset,
                backingFileId = backingFileId,
                backingFileOffset = backingFileOffset,
                mappedBasePtr = mappedBasePtr,
                mipInfos = mipInfos,
                tileEntries = tileEntries,
                packedTailSlots = packedTailSlots,
                residentSlots = default,
                tileStates = default,
                minMipCpuData = minMipCpuData,
                minMipDirty = false,
                isActive = true,
            };

            MarkMinMipDirty(ref _textures.AsSpan()[(int)vtId]);

            _srvToVtId[srvIndex] = vtId;

            EnsureTableCapacity(vtId);
            _vtTableCpu[(int)vtId] = new VirtualTextureGpuRecord
            {
                minMipOffset = minMipOffset,
                feedbackUav = feedbackUav,
                packedRegionCount = (regionH << 16) | (regionW & 0xFFFFu),
                flags = vtHeader.standardMipCount,
            };
            if (vtId + 1u > _vtTableCount)
            {
                _vtTableCount = vtId + 1u;
            }
            MarkVtTableDirty(vtId);

            EnsureIndirectionCapacity(srvIndex);
            _vtIndirectionCpu[(int)srvIndex] = vtId;
            if (srvIndex + 1u > _vtIndirectionCount)
            {
                _vtIndirectionCount = srvIndex + 1u;
            }
            MarkVtIndirectionDirty(srvIndex);

            ResolvePendingMaterialGroupsForSrvLocked(srvIndex);
        }

        return vtId;
    }

    internal bool EnsureFreeSlotsForTail(uint requiredSlots)
    {
        if (_tilePool.FreeCount < requiredSlots)
        {
            _tilePool.TryEnsureFreeSlots(requiredSlots);
        }

        if (_tilePool.FreeCount >= requiredSlots)
        {
            return true;
        }

        var evictedAny = false;
        while (_tilePool.FreeCount < requiredSlots)
        {
            if (!TryEvictOneTileToFreeSlot())
            {
                break;
            }
            evictedAny = true;
        }

        if (evictedAny)
        {
            FlushTileMappings();
        }

        if (_tilePool.FreeCount < requiredSlots)
        {
            _tilePool.TryEnsureFreeSlots(requiredSlots);
        }

        if (_tilePool.FreeCount >= requiredSlots)
        {
            return true;
        }

        // Reserve tail slots across quarantine drain so per-frame tile streaming cannot immediately steal them back.
        _reservedTailSlots = Math.Max(_reservedTailSlots, requiredSlots);
        _reservedTailExpireFrame = _currentFrame + _tilePool.FrameQuarantineDepth + 4ul;

        var availableOrPending = _tilePool.FreeCount + _tilePool.QuarantinedCount;
        if (availableOrPending < requiredSlots)
        {
            var toEvict = requiredSlots - availableOrPending;
            var evictedPressure = false;
            for (var i = 0u; i < toEvict; i++)
            {
                if (!TryQuarantineEvictFinestTile(byte.MaxValue))
                {
                    break;
                }
                evictedPressure = true;
            }

            if (evictedPressure)
            {
                FlushTileMappings();
            }
        }

        return false;
    }

    internal void RegisterFeedbackGroupBySrv(ReadOnlySpan<uint> textureSrvs)
    {
        if (textureSrvs.Length < 2)
        {
            return;
        }

        Span<uint> unique = textureSrvs.Length <= 32 ? stackalloc uint[textureSrvs.Length] : new uint[textureSrvs.Length];
        var count = 0;
        for (var i = 0; i < textureSrvs.Length; i++)
        {
            var srv = textureSrvs[i];
            if (srv == 0u || srv == RHIUtility.INVALID_BINDLESS_INDEX)
            {
                continue;
            }

            var seen = false;
            for (var j = 0; j < count; j++)
            {
                if (unique[j] == srv)
                {
                    seen = true;
                    break;
                }
            }

            if (!seen)
            {
                unique[count++] = srv;
            }
        }

        if (count < 2)
        {
            return;
        }

        lock (_groupLock)
        {
            var spanOffset = _materialGroupSrvs.Count;
            for (var i = 0; i < count; i++)
            {
                _materialGroupSrvs.Add(unique[i]);
            }

            var groupIndex = _materialGroupSpans.Count;
            var groupSpan = new MaterialGroupSpan { offset = spanOffset, count = count };
            _materialGroupSpans.Add(groupSpan);
            for (var i = 0; i < count; i++)
            {
                var srv = unique[i];
                var prevHead = _srvToGroupHead.TryGetValue(srv, out var existing) ? existing : -1;
                var nodeIdx = _materialGroupNodes.Count;
                _materialGroupNodes.Add(new MaterialGroupNode { groupIndex = groupIndex, nextNode = prevHead });
                _srvToGroupHead[srv] = nodeIdx;
            }

            ResolveGroupLinksLocked(_materialGroupSrvs.AsSpan().Slice(groupSpan.offset, groupSpan.count));
        }
    }

    private void ResolvePendingMaterialGroupsForSrvLocked(uint srvIndex)
    {
        if (!_srvToGroupHead.TryGetValue(srvIndex, out var nodeIdx))
        {
            return;
        }

        var spans = _materialGroupSpans.AsSpan();
        var srvs = _materialGroupSrvs.AsSpan();
        var nodes = _materialGroupNodes.AsSpan();
        while (nodeIdx >= 0)
        {
            var node = nodes[nodeIdx];
            nodeIdx = node.nextNode;

            var group = spans[node.groupIndex];
            if (group.count < 2)
            {
                continue;
            }

            ResolveGroupLinksLocked(srvs.Slice(group.offset, group.count));
        }
    }

    private void UnregisterMaterialGroupsForSrvLocked(uint srvIndex)
    {
        if (srvIndex == 0u || srvIndex == RHIUtility.INVALID_BINDLESS_INDEX)
        {
            return;
        }

        var spans = _materialGroupSpans.AsSpan();
        var srvs = _materialGroupSrvs.AsSpan();
        for (var g = 0; g < spans.Length; g++)
        {
            ref var group = ref spans[g];
            if (group.count <= 0)
            {
                continue;
            }

            var alive = 0;
            for (var i = 0; i < group.count; i++)
            {
                ref var entrySrv = ref srvs[group.offset + i];
                if (entrySrv == srvIndex)
                {
                    entrySrv = 0u;
                }
                else if (entrySrv != 0u && entrySrv != RHIUtility.INVALID_BINDLESS_INDEX)
                {
                    alive++;
                }
            }

            if (alive < 2)
            {
                group.count = 0;
            }
        }

        if (_materialGroupSpans.Count > 1024)
        {
            var hasAnyAlive = false;
            for (var g = 0; g < spans.Length; g++)
            {
                if (spans[g].count >= 2)
                {
                    hasAnyAlive = true;
                    break;
                }
            }

            if (!hasAnyAlive)
            {
                _materialGroupSpans.Clear();
                _materialGroupSrvs.Clear();
                _materialGroupNodes.Clear();
                _srvToGroupHead.Clear();
            }
        }
    }

    private void ResolveGroupLinksLocked(ReadOnlySpan<uint> srvs)
    {
        var textures = _textures.AsSpan();

        for (var i = 0; i < srvs.Length; i++)
        {
            if (!_srvToVtId.TryGetValue(srvs[i], out var anchorVtId) || anchorVtId >= (uint)textures.Length || !textures[(int)anchorVtId].isActive)
            {
                continue;
            }

            if (textures[(int)anchorVtId].groupAnchorVtId != INVALID_VT_ID)
            {
                anchorVtId = textures[(int)anchorVtId].groupAnchorVtId;
                if (anchorVtId >= (uint)textures.Length || !textures[(int)anchorVtId].isActive)
                {
                    continue;
                }
            }

            for (var j = i + 1; j < srvs.Length; j++)
            {
                if (!_srvToVtId.TryGetValue(srvs[j], out var compVtId) || compVtId == anchorVtId || compVtId >= (uint)textures.Length)
                {
                    continue;
                }

                ref readonly var comp = ref textures[(int)compVtId];
                if (!comp.isActive || comp.groupAnchorVtId != INVALID_VT_ID || comp.groupCompanions.Count > 0)
                {
                    continue;
                }

                SetFeedbackGroupAnchor(compVtId, anchorVtId);
            }
        }
    }

    internal void SetFeedbackGroupAnchor(uint companionVtId, uint anchorVtId)
    {
        if (companionVtId == anchorVtId || companionVtId >= (uint)_textures.Count || anchorVtId >= (uint)_textures.Count)
        {
            return;
        }

        var textures = _textures.AsSpan();
        ref var companion = ref textures[(int)companionVtId];
        ref var anchor = ref textures[(int)anchorVtId];
        if (!companion.isActive || !anchor.isActive)
        {
            return;
        }

        if (companion.width != anchor.width || companion.height != anchor.height || companion.tileWidthTexels != anchor.tileWidthTexels || companion.tileHeightTexels != anchor.tileHeightTexels || companion.arraySize != anchor.arraySize)
        {
            return;
        }

        if (companion.groupAnchorVtId != INVALID_VT_ID && companion.groupAnchorVtId != anchorVtId && companion.groupAnchorVtId < (uint)textures.Length)
        {
            RemoveFromList(ref textures[(int)companion.groupAnchorVtId].groupCompanions, companionVtId);
        }

        companion.groupAnchorVtId = anchorVtId;
        if (!ContainsValue(ref anchor.groupCompanions, companionVtId))
        {
            anchor.groupCompanions.Add(companionVtId);
        }

        // Suppress redundant UAV feedback writes for the companion while keeping its own MinMip clamp.
        if (companionVtId < (uint)_vtTableCpu.Length)
        {
            _vtTableCpu[(int)companionVtId].feedbackUav = RHIUtility.INVALID_BINDLESS_INDEX;
            MarkVtTableDirty(companionVtId);
        }
    }

    private static bool ContainsValue(ref UnsafeList<uint> list, uint value)
    {
        var span = list.AsSpan();
        for (var i = 0; i < span.Length; i++)
        {
            if (span[i] == value)
            {
                return true;
            }
        }
        return false;
    }

    private static void RemoveFromList(ref UnsafeList<uint> list, uint value)
    {
        for (var i = list.Count - 1; i >= 0; i--)
        {
            if (list[i] == value)
            {
                list.RemoveAtSwapBack(i);
            }
        }
    }

    internal void UnregisterVirtualTexture(uint vtId)
    {
        lock (_groupLock)
        {
            if (vtId >= (uint)_textures.Count)
            {
                return;
            }

            var textures = _textures.AsSpan();
            ref var reg = ref textures[(int)vtId];
            if (!reg.isActive)
            {
                return;
            }

            reg.isActive = false;

            if (reg.groupAnchorVtId != INVALID_VT_ID && reg.groupAnchorVtId < (uint)textures.Length)
            {
                RemoveFromList(ref textures[(int)reg.groupAnchorVtId].groupCompanions, vtId);
            }

            for (var i = 0; i < reg.groupCompanions.Count; i++)
            {
                var compId = reg.groupCompanions[i];
                if (compId < (uint)textures.Length)
                {
                    ref var comp = ref textures[(int)compId];
                    if (comp.isActive)
                    {
                        comp.groupAnchorVtId = INVALID_VT_ID;
                        if (compId < (uint)_vtTableCpu.Length)
                        {
                            _vtTableCpu[(int)compId].feedbackUav = comp.feedbackUavIndex;
                            MarkVtTableDirty(compId);
                        }
                    }
                }
            }

            for (var i = 0; i < reg.residentSlots.Length; i++)
            {
                var slot = reg.residentSlots[i];
                if (slot != VirtualTextureTilePool.INVALID_SLOT)
                {
                    _tilePool.ReleaseSlot(slot, _currentFrame, immediateFree: false);
                    reg.residentSlots[i] = VirtualTextureTilePool.INVALID_SLOT;
                }
            }

            for (var i = 0; i < reg.packedTailSlots.Length; i++)
            {
                _tilePool.ReleaseSlot(reg.packedTailSlots[i], _currentFrame, immediateFree: false);
            }

            _srvToVtId.Remove(reg.srvIndex);
            UnregisterMaterialGroupsForSrvLocked(reg.srvIndex);
            if (vtId < (uint)_vtTableCpu.Length)
            {
                _vtTableCpu[(int)vtId] = new VirtualTextureGpuRecord { minMipOffset = INVALID_MIN_MIP_OFFSET, feedbackUav = RHIUtility.INVALID_BINDLESS_INDEX };
                MarkVtTableDirty(vtId);
            }
            if (reg.srvIndex < (uint)_vtIndirectionCpu.Length)
            {
                _vtIndirectionCpu[(int)reg.srvIndex] = INVALID_VT_ID;
                MarkVtIndirectionDirty(reg.srvIndex);
            }

            FreeMinMipSlice(reg.minMipOffset, reg.minMipAlignedSize);

            for (var i = _tileRequests.Count - 1; i >= 0; i--)
            {
                var req = _tileRequests[i];
                if (req.vtId == vtId && req.vtGeneration == reg.generation)
                {
                    RemoveTileRequestAt(i);
                }
            }

            while (_vtTableCount > 0 && _vtTableCpu[(int)(_vtTableCount - 1u)].minMipOffset == INVALID_MIN_MIP_OFFSET)
            {
                _vtTableCount--;
            }

            while (_vtIndirectionCount > 0 && _vtIndirectionCpu[(int)(_vtIndirectionCount - 1u)] == INVALID_VT_ID)
            {
                _vtIndirectionCount--;
            }

            if (reg.feedbackTexture.IsValid)
            {
                _resourceDatabase.ReleaseResource(reg.feedbackTexture.AsResource());
            }

            reg.Dispose();
            reg = default;
            _freeTextureIds.Enqueue(vtId);
        }
    }
}
