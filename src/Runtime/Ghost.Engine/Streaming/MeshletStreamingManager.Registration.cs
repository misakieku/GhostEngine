using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Graphics.Core;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Streaming;

public sealed unsafe partial class MeshletStreamingManager
{
    internal void SetTranscodeShaderForTesting(Handle<ComputeShader> transcodeShader)
    {
        _transcodeShader = transcodeShader;
    }

    internal void ReleaseTranscodeShaderAsset()
    {
        if (_transcodeShaderAssetId != Guid.Empty && _assetManager != null)
        {
            _assetManager.ReleaseAsset(_transcodeShaderAssetId);
            _transcodeShaderAssetId = Guid.Empty;
            _transcodeShaderEntry = null;
            _transcodeShader = Handle<ComputeShader>.Invalid;
        }
    }

    private bool EnsureTranscodeShader()
    {
        if (_transcodeShader.IsValid)
        {
            return true;
        }

        if (_assetManager == null)
        {
            return false;
        }

        if (_transcodeShaderEntry == null)
        {
            if (!_assetManager.TryResolveAsset(TRANSCODE_SHADER_PATH, out var entry))
            {
                return false;
            }

            _transcodeShaderAssetId = entry.AssetId;
            _transcodeShaderEntry = entry;
        }

        if (_transcodeShaderEntry.State == AssetState.Ready)
        {
            _transcodeShaderEntry.ReadAssetData(ref _transcodeShader);
            return _transcodeShader.IsValid;
        }

        return false;
    }

    internal uint RegisterMesh(MeshAssetEntry mesh, uint pageCount, ReadOnlySpan<byte> rootPage0Data, ResourceManager? resourceManager = null, ICommandBuffer? copyCommandBuffer = null, bool pinRootInPool = true)
    {
        lock (_registeredMeshes)
        {
            var baseOffset = _pageTable.AllocatePageRange(pageCount);

            if (pinRootInPool)
            {
                if (!_pagePool.TryAllocateSlot(out var rootSlot))
                {
                    Logger.Error("GPUPagePool exhausted during Root Page 0 allocation!");
                    rootSlot = 0;
                }

                RemoveSlotFromLru(rootSlot);
                _slotInfos[rootSlot] = new SlotInfo
                {
                    globalPageID = baseOffset,
                    lastUsedFrame = ulong.MaxValue,
                    lruPrev = INVALID_LRU_SLOT,
                    lruNext = INVALID_LRU_SLOT,
                    isPinned = true, // Permanently pinned!
                    inFlight = false,
                    inLru = false,
                };

                _pageTable.SetPageResidency(baseOffset, rootSlot);

                if (!rootPage0Data.IsEmpty)
                {
                    if (copyCommandBuffer != null && copyCommandBuffer.Type == CommandBufferType.Copy && resourceManager != null)
                    {
                        var dstOffset = rootSlot * MeshletPageConstants.PAGE_SIZE;
                        UploadBufferRange(resourceManager, _resourceDatabase, copyCommandBuffer, _pagePool.Buffer, rootPage0Data, dstOffset);
                    }
                    else
                    {
                        var copy = new UnsafeArray<byte>(rootPage0Data.Length, AllocationHandle.Persistent);
                        copy.CopyFrom(rootPage0Data);

                        _pendingRootUploads.Add(new PendingRootUpload
                        {
                            physicalSlot = rootSlot,
                            meshHandle = mesh.MeshHandle,
                            data = copy,
                        });
                    }
                }
            }
            else
            {
                // Root Page 0 stays compactly inside Mesh_Buffer without pinning a 128 KB GPUPagePool slot.
                _pageTable.SetPageResidency(baseOffset, MeshletPageConstants.ROOT_PAGE_IN_MESH_BUFFER);
            }

            for (var p = 1u; p < pageCount; p++)
            {
                _pageTable.SetPageResidency(baseOffset + p, GPUPageTable.PAGE_NOT_RESIDENT);
            }

            var registered = new RegisteredMesh
            {
                mesh = mesh,
                baseGlobalPageOffset = baseOffset,
                pageCount = pageCount,
                generation = _nextGeneration++,
            };

            // Keep _registeredMeshes sorted by baseGlobalPageOffset for binary search in TryResolvePageUnlocked.
            var insertIndex = _registeredMeshes.Count;
            while (insertIndex > 0 && _registeredMeshes[insertIndex - 1].baseGlobalPageOffset > baseOffset)
            {
                insertIndex--;
            }

            _registeredMeshes.Insert(insertIndex, registered);

            return baseOffset;
        }
    }

    internal void RebindMeshEntry(uint baseGlobalPageOffset, MeshAssetEntry liveMesh)
    {
        lock (_registeredMeshes)
        {
            for (var i = 0; i < _registeredMeshes.Count; i++)
            {
                if (_registeredMeshes[i].baseGlobalPageOffset == baseGlobalPageOffset)
                {
                    var entry = _registeredMeshes[i];
                    entry.mesh = liveMesh;
                    _registeredMeshes[i] = entry;
                    break;
                }
            }
        }
    }

    internal void NotifyRootUploadComplete(Handle<Mesh> meshHandle)
    {
        _needPoolCacheInvalidate = true;
        RecordUploadedMesh(meshHandle);
    }

    internal void UnregisterMesh(uint baseGlobalPageOffset)
    {
        lock (_registeredMeshes)
        {
            for (var i = 0; i < _registeredMeshes.Count; i++)
            {
                if (_registeredMeshes[i].baseGlobalPageOffset == baseGlobalPageOffset)
                {
                    var entry = _registeredMeshes[i];
                    for (var p = 0u; p < entry.pageCount; p++)
                    {
                        var globalPageID = baseGlobalPageOffset + p;
                        var slot = _pageTable.GetPhysicalSlot(globalPageID);
                        if (slot != GPUPageTable.PAGE_NOT_RESIDENT)
                        {
                            if (slot < (uint)_slotInfos.Length)
                            {
                                RemoveSlotFromLru(slot);
                                _slotInfos[slot].isPinned = false;
                                _slotInfos[slot].residentChildCount = 0u;
                                _slotInfos[slot].globalPageID = GPUPageTable.PAGE_NOT_RESIDENT;
                                _pagePool.FreeSlot(slot);
                            }
                            _pageTable.SetPageResidency(globalPageID, GPUPageTable.PAGE_NOT_RESIDENT);
                        }
                    }

                    // Mark any in-flight slots belonging to this mesh so FinalizeInFlightBatch frees them once CopyQueue finishes.
                    var hasInFlight = false;
                    for (var slot = 0u; slot < (uint)_slotInfos.Length; slot++)
                    {
                        if (_slotInfos[slot].inFlight &&
                            _slotInfos[slot].globalPageID >= baseGlobalPageOffset &&
                            _slotInfos[slot].globalPageID < baseGlobalPageOffset + entry.pageCount)
                        {
                            _slotInfos[slot].globalPageID = GPUPageTable.PAGE_NOT_RESIDENT;
                            hasInFlight = true;
                        }
                    }

                    // Drop any queued requests pointing at the unregistered page range.
                    for (var r = _pendingRequests.Count - 1; r >= 0; r--)
                    {
                        var reqPage = _pendingRequests[r].globalPageID;
                        if (reqPage >= baseGlobalPageOffset && reqPage < baseGlobalPageOffset + entry.pageCount)
                        {
                            RemovePendingRequest(reqPage);
                        }
                    }

                    _registeredMeshes.RemoveAt(i);
                    if (hasInFlight)
                    {
                        _pendingFreePageRanges.Add((baseGlobalPageOffset, entry.pageCount));
                    }
                    else
                    {
                        _pageTable.FreePageRange(baseGlobalPageOffset, entry.pageCount);
                    }
                    break;
                }
            }
        }
    }

    private void RecordUploadedMesh(Handle<Mesh> meshHandle)
    {
        if (!meshHandle.IsValid)
        {
            return;
        }

        for (var i = 0; i < _uploadedMeshesThisFrame.Count; i++)
        {
            if (_uploadedMeshesThisFrame[i] == meshHandle)
            {
                return;
            }
        }

        _uploadedMeshesThisFrame.Add(meshHandle);
    }

    internal void ConsumeUploadedMeshes(List<Handle<Mesh>> dst)
    {
        if (_uploadedMeshesThisFrame.Count == 0)
        {
            return;
        }

        var span = _uploadedMeshesThisFrame.AsSpan();
        for (var i = 0; i < span.Length; i++)
        {
            dst.Add(span[i]);
        }
        _uploadedMeshesThisFrame.Clear();
    }

    internal void RecordInvalidatedMesh(Handle<Mesh> meshHandle)
    {
        if (!meshHandle.IsValid)
        {
            return;
        }

        lock (_invalidatedMeshesLock)
        {
            for (var i = 0; i < _releasedOrReplacedMeshes.Count; i++)
            {
                if (_releasedOrReplacedMeshes[i] == meshHandle)
                {
                    return;
                }
            }

            _releasedOrReplacedMeshes.Add(meshHandle);
        }
    }

    internal void ConsumeInvalidatedMeshes(List<Handle<Mesh>> dst)
    {
        lock (_invalidatedMeshesLock)
        {
            if (_releasedOrReplacedMeshes.Count == 0)
            {
                return;
            }

            var span = _releasedOrReplacedMeshes.AsSpan();
            for (var i = 0; i < span.Length; i++)
            {
                dst.Add(span[i]);
            }

            _releasedOrReplacedMeshes.Clear();
        }
    }

    private bool TryResolvePage(uint globalPageID, out MeshAssetEntry mesh, out uint localPageIndex, out uint generation)
    {
        lock (_registeredMeshes)
        {
            return TryResolvePageUnlocked(globalPageID, out mesh, out localPageIndex, out generation);
        }
    }

    private bool TryResolvePageUnlocked(uint globalPageID, out MeshAssetEntry mesh, out uint localPageIndex)
    {
        return TryResolvePageUnlocked(globalPageID, out mesh, out localPageIndex, out _);
    }

    private bool TryResolvePageUnlocked(uint globalPageID, out MeshAssetEntry mesh, out uint localPageIndex, out uint generation)
    {
        var span = CollectionsMarshal.AsSpan(_registeredMeshes);
        var lo = 0;
        var hi = span.Length - 1;
        while (lo <= hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            ref readonly var entry = ref span[mid];
            if (globalPageID < entry.baseGlobalPageOffset)
            {
                hi = mid - 1;
            }
            else if (globalPageID >= entry.baseGlobalPageOffset + entry.pageCount)
            {
                lo = mid + 1;
            }
            else
            {
                mesh = entry.mesh;
                localPageIndex = globalPageID - entry.baseGlobalPageOffset;
                generation = entry.generation;
                return true;
            }
        }

        mesh = null!;
        localPageIndex = 0;
        generation = 0;
        return false;
    }
}
