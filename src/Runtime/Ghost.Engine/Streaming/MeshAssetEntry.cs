using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Graphics;
using Ghost.Graphics.Core;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;
using Ghost.Graphics.Utilities;
using Misaki.HighPerformance.LowLevel;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.Mathematics;
using Misaki.HighPerformance.Mathematics.Geometry;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Streaming;

internal unsafe class MeshAssetEntry : AssetEntry, ILoadableAssetEntry, IUploadableAssetEntry
{
    private Handle<Mesh> _actualHandle;
    private Handle<Mesh> _tempHandle;

    private AssetPayload _payload;

    private struct ParentIndexRange
    {
        public int offset;
        public int count;
    }

    private MeshContentHeader _header;
    private uint _pageCount;
    private uint _globalPageTableOffset = uint.MaxValue;
    private uint _rootPageBufferOffset;
    private UnsafeHashMap<uint, ParentIndexRange> _pageParentIndexMap;
    private UnsafeList<uint> _pageParentIndexPool;

    internal Handle<Mesh> MeshHandle => _actualHandle;

    public MeshAssetEntry(AssetManager manager, IResourceDatabase resourceDatabase, ResourceManager resourceManager, Guid assetId, Guid[] dependencies, string assetName)
        : base(manager, resourceDatabase, resourceManager, assetId, AssetType.Mesh, dependencies, assetName)
    {
        var mesh = default(Mesh);

        mesh.MeshDataBuffer = resourceDatabase.CreateEmpty(name: $"{assetName}_MeshDataBuffer").AsBuffer();
        mesh.MeshBuffer = resourceDatabase.CreateEmpty(name: $"{assetName}_MeshBuffer").AsBuffer();

        _actualHandle = resourceManager.RegisterMesh(ref mesh);
    }

    internal void DisposeParentIndexCache()
    {
        _pageParentIndexMap.Dispose();
        _pageParentIndexPool.Dispose();
    }

    protected override void OnReleaseResource()
    {
        if (_globalPageTableOffset != uint.MaxValue)
        {
            Manager.MeshletStreamingManager.UnregisterMesh(_globalPageTableOffset);
            _globalPageTableOffset = uint.MaxValue;
        }

        if (_actualHandle.IsValid)
        {
            Manager.MeshletStreamingManager.RecordInvalidatedMesh(_actualHandle);
            ResourceManager.ReleaseMesh(_actualHandle);
            _actualHandle = Handle<Mesh>.Invalid;
        }
        if (_tempHandle.IsValid)
        {
            ResourceManager.ReleaseMesh(_tempHandle);
            _tempHandle = Handle<Mesh>.Invalid;
        }
        DisposeParentIndexCache();
        _pageCount = 0u;
        _payload.Dispose();
    }

    public override void ReadAssetData(Span<byte> dst)
    {
        Logger.DebugAssert(dst.Length == sizeof(Handle<Mesh>));
        Logger.DebugAssert(_actualHandle.IsValid);

        ref var address = ref MemoryMarshal.GetReference(dst);
        Unsafe.WriteUnaligned(ref address, _actualHandle);
    }

    public override void ReadAssetData<T>(ref T dst)
    {
        Logger.DebugAssert(typeof(T) == typeof(Handle<Mesh>));
        Logger.DebugAssert(_actualHandle.IsValid);

        dst = Unsafe.BitCast<Handle<Mesh>, T>(_actualHandle);
    }

    public Result OnLoadContent([Owner] ref AssetPayload payload)
    {
        static bool ValidateRange(long offset, long size, long contentSize)
        {
            return offset >= 0 && size >= 0 && offset <= contentSize && size <= contentSize - offset;
        }

        try
        {
            var contentSize = payload.Size;
            if (contentSize < sizeof(MeshContentHeader))
            {
                payload.Dispose();
                return Result.Failure("Mesh payload is too small to contain a valid header.");
            }

            var header = payload.Read<MeshContentHeader>(0);

            if (header.magic != MeshContentHeader.MAGIC || header.version != MeshContentHeader.VERSION)
            {
                payload.Dispose();
                return Result.Failure($"Unsupported mesh content format. Expected magic 0x{MeshContentHeader.MAGIC:X8} v{MeshContentHeader.VERSION}, got 0x{header.magic:X8} v{header.version}.");
            }

            if (header.meshletCount == 0 || header.meshletGroupCount == 0 ||
                header.meshletHierarchyNodeCount == 0 || header.pageCount == 0 ||
                header.rootPageCount == 0)
            {
                payload.Dispose();
                return Result.Failure("Mesh content is missing required meshlet or page data.");
            }

            if (!ValidateRange(header.hierarchyOffset, header.hierarchySize, contentSize) ||
                !ValidateRange(header.groupOffset, header.groupSize, contentSize) ||
                !ValidateRange(header.pageDirectoryOffset, header.pageDirectorySize, contentSize) ||
                !ValidateRange(header.rootPageOffset, header.rootPageSize, contentSize))
            {
                payload.Dispose();
                return Result.Failure("Mesh content contains an invalid data range.");
            }

            if (header.hierarchyBonesSize > 0 && !ValidateRange(header.hierarchyBonesOffset, header.hierarchyBonesSize, contentSize))
            {
                payload.Dispose();
                return Result.Failure("Mesh content contains an invalid hierarchy bones range.");
            }

            if (header.bulkPagesSize > 0 && !ValidateRange(header.bulkPagesOffset, header.bulkPagesSize, contentSize))
            {
                payload.Dispose();
                return Result.Failure("Mesh content contains an invalid bulk pages range.");
            }

            if (header.materialPartSize > 0 && !ValidateRange(header.materialPartOffset, header.materialPartSize, contentSize))
            {
                payload.Dispose();
                return Result.Failure("Mesh content contains an invalid material part range.");
            }

            if (header.rayTracingProxySize > 0 && !ValidateRange(header.rayTracingProxyOffset, header.rayTracingProxySize, contentSize))
            {
                payload.Dispose();
                return Result.Failure("Mesh content contains an invalid ray tracing proxy range.");
            }

            if (header.hierarchyUncompressedSize < 0 || header.groupUncompressedSize < 0 ||
                header.hierarchyBonesUncompressedSize < 0 || header.rayTracingProxyUncompressedSize < 0)
            {
                payload.Dispose();
                return Result.Failure("Mesh content contains invalid uncompressed section sizes.");
            }

            _payload = payload;
            _header = header;

            var pageDirRequiredBytes = (long)_header.pageCount * sizeof(PageDirectoryEntry);
            if (_header.pageDirectorySize < pageDirRequiredBytes)
            {
                _payload = default;
                payload.Dispose();
                return Result.Failure("Mesh content page directory size is smaller than pageCount * sizeof(PageDirectoryEntry).");
            }

            _pageCount = (uint)_header.pageCount;

            for (var p = 0u; p < _pageCount; p++)
            {
                var dir = ReadPageDirectoryEntry(p);
                if (!ValidateRange((long)dir.fileOffset, dir.compressedSize, contentSize) ||
                    dir.uncompressedSize > MeshletPageConstants.PAGE_SIZE ||
                    dir.memoryPageSize > MeshletPageConstants.PAGE_SIZE)
                {
                    _pageCount = 0u;
                    _payload = default;
                    payload.Dispose();
                    return Result.Failure($"Mesh content contains an invalid page directory entry at index {p}.");
                }
            }

            return Result.Success();
        }
        catch (Exception)
        {
            payload.Dispose();
            throw;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private PageDirectoryEntry ReadPageDirectoryEntry(uint pageIndex)
    {
        var offset = _header.pageDirectoryOffset + pageIndex * sizeof(PageDirectoryEntry);
        return Unsafe.ReadUnaligned<PageDirectoryEntry>(_payload.Pointer + offset);
    }

    internal int BackingFileId => _payload.BackingFileId;

    internal bool IsPageDeduplicated(uint pageIndex)
    {
        return _payload.IsValid && pageIndex < _pageCount && (ReadPageDirectoryEntry(pageIndex).flags & PageFlags.Deduplicated) != 0;
    }

    internal uint GetPageMemorySize(uint pageIndex)
    {
        if (!_payload.IsValid || pageIndex >= _pageCount)
        {
            return 0u;
        }

        var dir = ReadPageDirectoryEntry(pageIndex);
        return dir.memoryPageSize > 0u ? dir.memoryPageSize : dir.uncompressedSize;
    }

    internal uint GetPageMeshletStart(uint pageIndex)
    {
        return (_payload.IsValid && pageIndex < _pageCount) ? ReadPageDirectoryEntry(pageIndex).meshletStartIndex : 0u;
    }

    internal ushort GetPageMeshletCount(uint pageIndex)
    {
        return (_payload.IsValid && pageIndex < _pageCount) ? ReadPageDirectoryEntry(pageIndex).meshletCount : (ushort)0;
    }

    internal ushort GetPageParentCount(uint pageIndex)
    {
        return (_payload.IsValid && pageIndex < _pageCount) ? ReadPageDirectoryEntry(pageIndex).parentPageCount : (ushort)0;
    }

    internal uint RootPageBufferOffset => _rootPageBufferOffset;

    internal bool TryGetCachedPageParentIndices(uint pageIndex, out ReadOnlySpan<uint> parentIndices)
    {
        if (_pageParentIndexMap.IsCreated && _pageParentIndexMap.TryGetValue(pageIndex, out var range))
        {
            parentIndices = range.count > 0 ? _pageParentIndexPool.AsSpan().Slice(range.offset, range.count) : ReadOnlySpan<uint>.Empty;
            return true;
        }

        parentIndices = ReadOnlySpan<uint>.Empty;
        return false;
    }

    internal void CachePageParentIndices(uint pageIndex, ReadOnlySpan<uint> parentIndices)
    {
        if (!_payload.IsValid || pageIndex >= _pageCount)
        {
            return;
        }

        if (_pageParentIndexMap.IsCreated && _pageParentIndexMap.ContainsKey(pageIndex))
        {
            return;
        }

        if (!_pageParentIndexMap.IsCreated)
        {
            _pageParentIndexMap = new UnsafeHashMap<uint, ParentIndexRange>(8, AllocationHandle.Persistent);
        }

        var offset = _pageParentIndexPool.IsCreated ? _pageParentIndexPool.Count : 0;
        if (parentIndices.Length > 0)
        {
            if (!_pageParentIndexPool.IsCreated)
            {
                _pageParentIndexPool = new UnsafeList<uint>(Math.Max(16, parentIndices.Length), AllocationHandle.Persistent);
            }
            _pageParentIndexPool.AddRange(parentIndices);
        }

        _pageParentIndexMap[pageIndex] = new ParentIndexRange { offset = offset, count = parentIndices.Length };
    }

    internal bool TryGetMeshRawBufferBindlessIndex(ResourceManager resourceManager, IResourceDatabase resourceDatabase, out uint bindlessIndex)
    {
        var (meshRef, err) = resourceManager.GetMeshReference(_actualHandle);
        if (err.IsFailure)
        {
            bindlessIndex = RHIUtility.INVALID_BINDLESS_INDEX;
            return false;
        }

        ref readonly var mesh = ref meshRef.Get();
        if (!mesh.MeshBuffer.IsValid)
        {
            bindlessIndex = RHIUtility.INVALID_BINDLESS_INDEX;
            return false;
        }

        bindlessIndex = resourceDatabase.GetBindlessIndex(mesh.MeshBuffer.AsResource());
        return bindlessIndex != RHIUtility.INVALID_BINDLESS_INDEX;
    }

    internal bool TryGetPageReadDesc(uint pageIndex, out byte* pSrc, out int fileId, out long fileOffset, out int compressedSize, out int uncompressedSize, out PageCompressionMethod compressionMethod, out bool isDeduplicated)
    {
        if (!_payload.IsValid || pageIndex >= _pageCount)
        {
            pSrc = null;
            fileId = PageReadRequest.INVALID_FILE_ID;
            fileOffset = 0;
            compressedSize = 0;
            uncompressedSize = 0;
            compressionMethod = PageCompressionMethod.None;
            isDeduplicated = false;
            return false;
        }

        var dir = ReadPageDirectoryEntry(pageIndex);
        if (dir.uncompressedSize == 0 || dir.compressedSize == 0)
        {
            pSrc = null;
            fileId = PageReadRequest.INVALID_FILE_ID;
            fileOffset = 0;
            compressedSize = 0;
            uncompressedSize = 0;
            compressionMethod = PageCompressionMethod.None;
            isDeduplicated = false;
            return false;
        }

        pSrc = _payload.Pointer + (long)dir.fileOffset;
        fileId = _payload.BackingFileId;
        fileOffset = _payload.BackingFileOffset + (long)dir.fileOffset;
        compressedSize = (int)dir.compressedSize;
        uncompressedSize = (int)dir.uncompressedSize;
        compressionMethod = dir.compressionMethod;
        isDeduplicated = (dir.flags & PageFlags.Deduplicated) != 0;
        return true;
    }

    internal bool TryGetPageReadDesc(uint pageIndex, out byte* pSrc, out int compressedSize, out int uncompressedSize, out PageCompressionMethod compressionMethod, out bool isDeduplicated)
    {
        return TryGetPageReadDesc(pageIndex, out pSrc, out _, out _, out compressedSize, out uncompressedSize, out compressionMethod, out isDeduplicated);
    }

    internal bool TryGetPageReadDesc(uint pageIndex, out byte* pSrc, out int compressedSize, out int uncompressedSize, out PageCompressionMethod compressionMethod)
    {
        return TryGetPageReadDesc(pageIndex, out pSrc, out _, out _, out compressedSize, out uncompressedSize, out compressionMethod, out _);
    }

    internal byte GetPageLodLevel(uint pageIndex)
    {
        return (_payload.IsValid && pageIndex < _pageCount) ? ReadPageDirectoryEntry(pageIndex).lodLevel : (byte)0;
    }

    public int ReadPage(uint pageIndex, Span<byte> dst)
    {
        return ReadPageInternal(pageIndex, dst);
    }

    private int ReadPageInternal(uint pageIndex, Span<byte> dst)
    {
        if (!TryGetPageReadDesc(pageIndex, out var pSrc, out var compressedSize, out var uncompressedSize, out var compressionMethod, out var isDeduplicated))
        {
            return 0;
        }

        var srcSpan = new ReadOnlySpan<byte>(pSrc, compressedSize);
        if (!isDeduplicated)
        {
            if (dst.Length < uncompressedSize)
            {
                return 0;
            }

            if (compressionMethod == PageCompressionMethod.None)
            {
                srcSpan.CopyTo(dst);
                return uncompressedSize;
            }

            if (compressionMethod == PageCompressionMethod.Zstd)
            {
                if (ZstandardDecoder.TryDecompress(srcSpan, dst[..uncompressedSize], out var bytesWritten) && bytesWritten == uncompressedSize)
                {
                    return bytesWritten;
                }

                Logger.Error($"Failed to Zstd-decompress page {pageIndex} for mesh '{AssetName}'.");
                return 0;
            }

            Logger.Error($"Unsupported page compression method {compressionMethod} for mesh '{AssetName}'.");
            return 0;
        }

        // Deduplicated disk page: decompress disk payload then decode to memory page (Root Page 0 has 0 parents).
        var pDisk = (byte*)NativeMemory.Alloc((nuint)uncompressedSize);
        try
        {
            var diskSpan = new Span<byte>(pDisk, uncompressedSize);
            if (compressionMethod == PageCompressionMethod.None)
            {
                srcSpan.CopyTo(diskSpan);
            }
            else if (compressionMethod == PageCompressionMethod.Zstd)
            {
                if (!ZstandardDecoder.TryDecompress(srcSpan, diskSpan, out var diskBytes) || diskBytes != uncompressedSize)
                {
                    Logger.Error($"Failed to Zstd-decompress deduplicated page {pageIndex} for mesh '{AssetName}'.");
                    return 0;
                }
            }
            else
            {
                Logger.Error($"Unsupported page compression method {compressionMethod} for mesh '{AssetName}'.");
                return 0;
            }

            if (DiskPageCodec.TryDecodeToMemoryPage(diskSpan, default, dst, out var decodedBytes))
            {
                return decodedBytes;
            }

            Logger.Error($"Failed to decode deduplicated page {pageIndex} for mesh '{AssetName}'.");
            return 0;
        }
        finally
        {
            NativeMemory.Free(pDisk);
        }
    }

    private Result DecompressSection(long offset, long compressedSize, long uncompressedSize, bool isCompressed, Span<byte> dst)
    {
        if (uncompressedSize <= 0)
        {
            return Result.Success();
        }

        if (dst.Length < uncompressedSize)
        {
            return Result.Failure("Destination buffer is smaller than uncompressed mesh section size.");
        }

        var srcSpan = _payload.Slice(offset, (int)compressedSize);
        if (!isCompressed)
        {
            srcSpan.CopyTo(dst);
            return Result.Success();
        }

        if (!ZstandardDecoder.TryDecompress(srcSpan, dst[..(int)uncompressedSize], out var bytesWritten) || bytesWritten != uncompressedSize)
        {
            return Result.Failure($"Failed to Zstd-decompress mesh section for '{AssetName}'.");
        }

        return Result.Success();
    }

    public Result OnRecordUploadCommands(scoped in RenderContext context, ICommandBuffer copyCommandBuffer)
    {
        var hierarchyBytes = (uint)_header.hierarchyUncompressedSize;
        var groupBytes = (uint)_header.groupUncompressedSize;
        var hierarchyBonesBytes = (uint)_header.hierarchyBonesUncompressedSize;
        var hierarchyBonesOffset = hierarchyBytes + groupBytes;
        var metaBytes = hierarchyBonesOffset + hierarchyBonesBytes;
        var alignedMetaBytes = (metaBytes + 15u) & ~15u;

        var pageBufferBase = alignedMetaBytes;
        var rootPageBytes = _pageCount > 0u ? GetPageMemorySize(0) : 0u;
        var rootEndOffset = pageBufferBase + (ulong)rootPageBytes;

        var proxyBytes = (uint)_header.rayTracingProxyUncompressedSize;
        var proxyBaseOffset = (rootEndOffset + 15u) & ~15u;
        var totalGpuBufferSize = proxyBytes > 0 ? (proxyBaseOffset + proxyBytes) : rootEndOffset;

        var desc = new BufferDesc
        {
            Size = totalGpuBufferSize,
            Stride = 1,
            Usage = BufferUsage.Raw | BufferUsage.ShaderResource,
            HeapType = HeapType.Default,
        };

        // Allocate staging memory to assemble GPU buffer (Meshlet[] now lives inside each 128 KB page; Root Page 0 lives compactly here).
        var pStaging = (byte*)NativeMemory.AllocZeroed((nuint)totalGpuBufferSize);
        try
        {
            var mask = _header.metadataCompressionMask;
            var res = DecompressSection(_header.hierarchyOffset, _header.hierarchySize, hierarchyBytes, (mask & MeshContentHeader.METADATA_MASK_HIERARCHY) != 0, new Span<byte>(pStaging, (int)hierarchyBytes));
            if (res.IsFailure)
            {
                return res;
            }

            res = DecompressSection(_header.groupOffset, _header.groupSize, groupBytes, (mask & MeshContentHeader.METADATA_MASK_GROUP) != 0, new Span<byte>(pStaging + hierarchyBytes, (int)groupBytes));
            if (res.IsFailure)
            {
                return res;
            }

            if (hierarchyBonesBytes > 0)
            {
                res = DecompressSection(_header.hierarchyBonesOffset, _header.hierarchyBonesSize, hierarchyBonesBytes, (mask & MeshContentHeader.METADATA_MASK_HIERARCHY_BONES) != 0, new Span<byte>(pStaging + hierarchyBonesOffset, (int)hierarchyBonesBytes));
                if (res.IsFailure)
                {
                    return res;
                }
            }

            if (rootPageBytes > 0)
            {
                var rootRead = ReadPageInternal(0, new Span<byte>(pStaging + pageBufferBase, (int)rootPageBytes));
                if (rootRead != (int)rootPageBytes)
                {
                    return Result.Failure($"Failed to decode Root Page 0 for mesh '{AssetName}'.");
                }
            }

            _rootPageBufferOffset = pageBufferBase;

            if (proxyBytes > 0)
            {
                res = DecompressSection(_header.rayTracingProxyOffset, _header.rayTracingProxySize, proxyBytes, (mask & MeshContentHeader.METADATA_MASK_RAYTRACING_PROXY) != 0, new Span<byte>(pStaging + proxyBaseOffset, (int)proxyBytes));
                if (res.IsFailure)
                {
                    return res;
                }
            }

            var streamingManager = Manager.MeshletStreamingManager;
            var globalPageOffset = streamingManager.RegisterMesh(this, (uint)_header.pageCount, ReadOnlySpan<byte>.Empty, context.ResourceManager, copyCommandBuffer, pinRootInPool: false);
            _globalPageTableOffset = globalPageOffset;

            var meshBuffer = ResourceUtility.CreateBuffer(
                context.ResourceManager,
                context.ResourceDatabase,
                context.ResourceAllocator,
                copyCommandBuffer,
                pStaging,
                (nuint)totalGpuBufferSize,
                in desc,
                "Mesh_Buffer");

            if (meshBuffer.IsInvalid)
            {
                return Result.Failure("Failed to create mesh GPU buffer.");
            }

            var meshData = new MeshData
            {
                worldBoundsMin = _header.boundsMin,
                worldBoundsMax = _header.boundsMax,
                globalPageTableOffset = globalPageOffset,
                pageCount = (uint)_header.pageCount,
                rawBuffer = context.ResourceDatabase.GetBindlessIndex(meshBuffer.AsResource()),
                meshletHierarchyBufferOffset = 0,
                meshletGroupBufferOffset = hierarchyBytes,
                meshletBufferOffset = pageBufferBase,
                meshletVerticesBufferOffset = pageBufferBase,
                hierarchyNodeBonesBufferOffset = hierarchyBonesBytes > 0 ? hierarchyBonesOffset : 0u,
                meshletCount = (uint)_header.meshletCount,
                meshletGroupCount = (uint)_header.meshletGroupCount,
                lodLevelCount = (uint)_header.lodLevelCount,
                materialSlotCount = (uint)_header.materialSlotCount,
                positionQuantStep = _header.positionQuantStep,
                meshFlags = (uint)_header.meshFlags,
            };

            var meshDataBufferDesc = new BufferDesc
            {
                Size = (ulong)sizeof(MeshData),
                Stride = (uint)sizeof(MeshData),
                Usage = BufferUsage.Raw | BufferUsage.ShaderResource,
                HeapType = HeapType.Default,
            };

            var meshDataBuffer = ResourceUtility.CreateBuffer(
                context.ResourceManager,
                context.ResourceDatabase,
                context.ResourceAllocator,
                copyCommandBuffer,
                &meshData,
                (nuint)sizeof(MeshData),
                in meshDataBufferDesc,
                "Mesh_MeshDataBuffer");

            if (meshDataBuffer.IsInvalid)
            {
                return Result.Failure("Failed to create mesh data buffer.");
            }

            var mesh = new Mesh
            {
                IsMeshDataDirty = true,
                VertexCount = 0,
                IndexCount = 0,
                MeshBuffer = meshBuffer,
                MeshDataBuffer = meshDataBuffer,
                BoundingBox = new AABB(_header.boundsMin, _header.boundsMax),
                MeshFlags = _header.meshFlags,
                MeshletData = new MeshletMeshData
                {
                    meshletCount = _header.meshletCount,
                    meshletGroupCount = _header.meshletGroupCount,
                    lodLevelCount = _header.lodLevelCount,
                    materialSlotCount = _header.materialSlotCount,
                },
                MeshletBufferOffset = pageBufferBase,
                MeshletVerticesBufferOffset = pageBufferBase,
                MeshletTrianglesBufferOffset = pageBufferBase,
                MeshletGroupBufferOffset = hierarchyBytes,
                MeshletHierarchyBufferOffset = 0,
                RayTracingProxyVertexBufferOffset = proxyBytes > 0 ? proxyBaseOffset : 0,
                RayTracingProxyIndexBufferOffset = proxyBytes > 0 ? (proxyBaseOffset + (ulong)(_header.rayTracingProxyVertexCount * sizeof(float3))) : 0,
                RayTracingProxyUvBufferOffset = (proxyBytes > 0 && (_header.rayTracingProxyFlags & MeshContentHeader.RT_PROXY_FLAG_HAS_UV0) != 0)
                    ? (proxyBaseOffset + (ulong)(_header.rayTracingProxyVertexCount * sizeof(float3)) + (ulong)(_header.rayTracingProxyIndexCount * sizeof(uint)))
                    : 0,
                RayTracingProxyMaterialSlotBufferOffset = (proxyBytes > 0 && (_header.rayTracingProxyFlags & MeshContentHeader.RT_PROXY_FLAG_HAS_MATERIAL_SLOTS) != 0)
                    ? (proxyBaseOffset + (ulong)(_header.rayTracingProxyVertexCount * sizeof(float3)) + (ulong)(_header.rayTracingProxyIndexCount * sizeof(uint))
                        + (((_header.rayTracingProxyFlags & MeshContentHeader.RT_PROXY_FLAG_HAS_UV0) != 0) ? (ulong)(_header.rayTracingProxyVertexCount * sizeof(uint)) : 0ul))
                    : 0,
                RayTracingProxySkinWeightsBufferOffset = (proxyBytes > 0 && (_header.rayTracingProxyFlags & MeshContentHeader.RT_PROXY_FLAG_HAS_SKIN_WEIGHTS) != 0)
                    ? (proxyBaseOffset + (ulong)(_header.rayTracingProxyVertexCount * sizeof(float3)) + (ulong)(_header.rayTracingProxyIndexCount * sizeof(uint))
                        + (((_header.rayTracingProxyFlags & MeshContentHeader.RT_PROXY_FLAG_HAS_UV0) != 0) ? (ulong)(_header.rayTracingProxyVertexCount * sizeof(uint)) : 0ul)
                        + (((_header.rayTracingProxyFlags & MeshContentHeader.RT_PROXY_FLAG_HAS_MATERIAL_SLOTS) != 0) ? (ulong)(((_header.rayTracingProxyIndexCount / 3) + 3) & ~3) : 0ul))
                    : 0,
                RayTracingProxyVertexCount = _header.rayTracingProxyVertexCount,
                RayTracingProxyIndexCount = _header.rayTracingProxyIndexCount,
            };

            var newHandle = context.ResourceManager.RegisterMesh(ref mesh);
            if (newHandle.IsInvalid)
            {
                return Result.Failure("Failed to register uploaded mesh.");
            }

            _tempHandle = newHandle;

            return Result.Success();
        }
        finally
        {
            NativeMemory.Free(pStaging);
        }
    }

    public void OnUploadComplete(scoped in RenderContext context, ICommandBuffer copyCommandBuffer)
    {
        ApplyUploadedMesh(this, in context, copyCommandBuffer, isReplace: false);
    }

    internal override Result ReplaceFrom(AssetEntry stagingEntry, scoped in RenderContext context, ICommandBuffer? commandBuffer)
    {
        var staging = (MeshAssetEntry)stagingEntry;
        Logger.DebugAssert(commandBuffer != null);
        if (!staging._tempHandle.IsValid)
        {
            return Result.Failure($"Staging mesh '{AssetName}' has no uploaded mesh handle.");
        }

        ApplyUploadedMesh(staging, in context, commandBuffer!, isReplace: true);
        return Result.Success();
    }

    private void ApplyUploadedMesh(MeshAssetEntry src, scoped in RenderContext context, ICommandBuffer copyCommandBuffer, bool isReplace)
    {
        if (!src._tempHandle.IsValid)
        {
            return;
        }

        var (dstMeshRef, dstError) = context.ResourceManager.GetMeshReference(_actualHandle);
        var (srcMeshRef, srcError) = context.ResourceManager.GetMeshReference(src._tempHandle);
        if (dstError.IsFailure || srcError.IsFailure)
        {
            return;
        }

        if (isReplace && _globalPageTableOffset != uint.MaxValue)
        {
            Manager.MeshletStreamingManager.UnregisterMesh(_globalPageTableOffset);
            _globalPageTableOffset = uint.MaxValue;
        }

        ref var dstMesh = ref dstMeshRef.Get();
        ref var srcMesh = ref srcMeshRef.Get();

        var temp = dstMesh;

        Logger.DebugAssert(!dstMesh.Vertices.IsCreated);
        Logger.DebugAssert(!dstMesh.Indices.IsCreated);

        dstMesh = srcMesh.Clone();
        dstMesh.IsMeshDataDirty = false;

        dstMesh.MeshBuffer = context.ResourceDatabase.Replace(temp.MeshBuffer.AsResource(), srcMesh.MeshBuffer.AsResource()).AsBuffer();
        dstMesh.MeshDataBuffer = context.ResourceDatabase.Replace(temp.MeshDataBuffer.AsResource(), srcMesh.MeshDataBuffer.AsResource()).AsBuffer();

        dstMesh.ReleaseCpuResources();
        context.ResourceManager.ReleaseMesh(src._tempHandle);
        src._tempHandle = Handle<Mesh>.Invalid;

        if (isReplace)
        {
            Manager.MeshletStreamingManager.RecordInvalidatedMesh(_actualHandle);
            _payload.Dispose();
            _payload = src._payload;
            src._payload = default;

            _header = src._header;
            _pageCount = src._pageCount;
            src._pageCount = 0u;
            _pageParentIndexMap.Dispose();
            _pageParentIndexPool.Dispose();
            _pageParentIndexMap = src._pageParentIndexMap;
            _pageParentIndexPool = src._pageParentIndexPool;
            src._pageParentIndexMap = default;
            src._pageParentIndexPool = default;
            _rootPageBufferOffset = src._rootPageBufferOffset;
            _globalPageTableOffset = src._globalPageTableOffset;
            src._globalPageTableOffset = uint.MaxValue;

            if (_globalPageTableOffset != uint.MaxValue)
            {
                Manager.MeshletStreamingManager.RebindMeshEntry(_globalPageTableOffset, this);
            }
        }

        copyCommandBuffer.Barrier(
            BarrierDesc.Buffer(dstMesh.MeshBuffer, BarrierSync.Copy, BarrierSync.AllShading, BarrierAccess.CopyDest, BarrierAccess.ShaderResource),
            BarrierDesc.Buffer(dstMesh.MeshDataBuffer, BarrierSync.Copy, BarrierSync.AllShading, BarrierAccess.CopyDest, BarrierAccess.ShaderResource));

        Manager.MeshletStreamingManager.NotifyRootUploadComplete(_actualHandle);
    }
}
