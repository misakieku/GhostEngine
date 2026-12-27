namespace Ghost.Core.Graphics;

/// <summary>
/// Shared constants, packing helpers, and CPU reference transcoder for deduplicated meshlet disk pages.
/// </summary>
public static unsafe class DiskPageCodec
{
    public const uint REF_CODE_NEW_UNIQUE = 0u;
    public const uint REF_CODE_SAME_PAGE = 1u;
    public const uint REF_CODE_PARENT_PAGE = 2u;

    public const int MAX_PARENT_PAGES = 255;
    public const int MAX_LOCAL_MESHLETS = 1024;
    public const int MAX_LOCAL_VERTICES = 64;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Align4(int value) => (value + 3) & ~3;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Align4(uint value) => (value + 3u) & ~3u;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ByteWidth(uint maxDelta)
    {
        if (maxDelta == 0) return 0;
        if (maxDelta <= 0xFFu) return 1;
        if (maxDelta <= 0xFFFFu) return 2;
        return 3;
    }

    public const uint POS_FORMAT_HAS_COLOR_BIT = 1u << 24;
    public const uint POS_FORMAT_IS_SKINNED_BIT = 1u << 25;
    public const uint POS_FORMAT_SKIN_16BIT_BIT = 1u << 26;
    public const uint POS_FORMAT_HAS_SKINNED_BONES_BIT = 1u << 27;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint PackPosFormat(int bytesX, int bytesY, int bytesZ, bool hasAnyVertexColor, bool isSkinned = false, bool use16BitBones = false, bool hasSkinnedBones = false)
    {
        return ((uint)bytesX & 0xFFu)
            | (((uint)bytesY & 0xFFu) << 8)
            | (((uint)bytesZ & 0xFFu) << 16)
            | (hasAnyVertexColor ? POS_FORMAT_HAS_COLOR_BIT : 0u)
            | (isSkinned ? POS_FORMAT_IS_SKINNED_BIT : 0u)
            | (use16BitBones ? POS_FORMAT_SKIN_16BIT_BIT : 0u)
            | (hasSkinnedBones ? POS_FORMAT_HAS_SKINNED_BONES_BIT : 0u);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint PackParentRef(uint depIndex, uint parentLocalMeshletIndex, uint parentLocalVertexIndex)
    {
        return (parentLocalVertexIndex & 0x3Fu)
            | ((parentLocalMeshletIndex & 0x3FFu) << 6)
            | ((depIndex & 0xFFu) << 16);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void UnpackParentRef(uint packed, out uint depIndex, out uint parentLocalMeshletIndex, out uint parentLocalVertexIndex)
    {
        parentLocalVertexIndex = packed & 0x3Fu;
        parentLocalMeshletIndex = (packed >> 6) & 0x3FFu;
        depIndex = (packed >> 16) & 0xFFu;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void UnpackQuantOrigin(uint packed0, uint packed1, out uint minX, out uint minY, out uint minZ)
    {
        minX = packed0 & 0x1FFFFFu;
        minY = (packed0 >> 21) | ((packed1 & 0x3FFu) << 11);
        minZ = (packed1 >> 10) & 0x1FFFFFu;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint ReadBits(uint* pSrc, int bitOffset, int bitCount)
    {
        if (bitCount <= 0)
        {
            return 0u;
        }

        var wordIndex = bitOffset >> 5;
        var bitInWord = bitOffset & 31;
        var val = pSrc[wordIndex] >> bitInWord;
        if (bitInWord + bitCount > 32)
        {
            val |= pSrc[wordIndex + 1] << (32 - bitInWord);
        }

        return val & ((1u << bitCount) - 1u);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WriteBits(uint* pDst, int bitOffset, uint value, int bitCount)
    {
        if (bitCount <= 0)
        {
            return;
        }

        var wordIndex = bitOffset >> 5;
        var bitInWord = bitOffset & 31;
        var masked = value & ((1u << bitCount) - 1u);
        pDst[wordIndex] |= masked << bitInWord;
        if (bitInWord + bitCount > 32)
        {
            pDst[wordIndex + 1] |= masked >> (32 - bitInWord);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint ReadPackedDelta(byte* pArray, int index, int byteWidth)
    {
        var ptr = pArray + index * byteWidth;
        return byteWidth switch
        {
            1 => ptr[0],
            2 => ptr[0] | ((uint)ptr[1] << 8),
            3 => ptr[0] | ((uint)ptr[1] << 8) | ((uint)ptr[2] << 16),
            _ => 0u,
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WritePackedDelta(byte* pArray, int index, int byteWidth, uint value)
    {
        var ptr = pArray + index * byteWidth;
        switch (byteWidth)
        {
            case 1:
                ptr[0] = (byte)value;
                break;
            case 2:
                ptr[0] = (byte)value;
                ptr[1] = (byte)(value >> 8);
                break;
            case 3:
                ptr[0] = (byte)value;
                ptr[1] = (byte)(value >> 8);
                ptr[2] = (byte)(value >> 16);
                break;
        }
    }

    /// <summary>
    /// Reads the parent page indices listed inside a decompressed deduplicated disk page.
    /// </summary>
    public static bool TryReadParentPageIndices(ReadOnlySpan<byte> diskPage, Span<uint> dstParents, out int parentCount)
    {
        parentCount = 0;
        if (diskPage.Length < sizeof(DiskPageHeader))
        {
            return false;
        }

        fixed (byte* pDisk = diskPage)
        {
            var header = (DiskPageHeader*)pDisk;
            if (header->magic != DiskPageHeader.MAGIC)
            {
                return false;
            }

            parentCount = header->parentPageCount;
            if (parentCount == 0)
            {
                return true;
            }

            if (dstParents.Length < parentCount)
            {
                return false;
            }

            var tableEnd = header->parentTableOffset + (long)parentCount * sizeof(uint);
            if (tableEnd > diskPage.Length)
            {
                return false;
            }

            var pParents = (uint*)(pDisk + header->parentTableOffset);
            for (var i = 0; i < parentCount; i++)
            {
                dstParents[i] = pParents[i];
            }

            return true;
        }
    }

    /// <summary>
    /// Decodes a self-contained deduplicated disk page (with embedded Meshlet descriptors) into the runtime memory page layout.
    /// Parent pages must already be decoded in memory format when <c>parentPageCount &gt; 0</c>.
    /// </summary>
    public static bool TryDecodeToMemoryPage(
        ReadOnlySpan<byte> diskPage,
        ReadOnlySpan<nint> parentMemoryPages,
        Span<byte> dstMemoryPage,
        out int bytesWritten)
    {
        bytesWritten = 0;
        if (diskPage.Length < sizeof(DiskPageHeader))
        {
            return false;
        }

        fixed (byte* pDisk = diskPage)
        fixed (byte* pDst = dstMemoryPage)
        {
            var header = (DiskPageHeader*)pDisk;
            if (header->magic != DiskPageHeader.MAGIC)
            {
                return false;
            }

            if (dstMemoryPage.Length < (int)header->memoryPageSize || header->memoryPageSize < (uint)sizeof(PageHeader))
            {
                return false;
            }

            var mlCount = (int)header->meshletCount;
            var meshletTableBytes = mlCount * sizeof(Meshlet);
            if (header->meshletOffset + meshletTableBytes > diskPage.Length || sizeof(PageHeader) + meshletTableBytes > (int)header->memoryPageSize)
            {
                return false;
            }

            dstMemoryPage[..(int)header->memoryPageSize].Clear();

            var pMeshlets = (Meshlet*)(pDisk + header->meshletOffset);
            var pDstMeshlets = (Meshlet*)(pDst + sizeof(PageHeader));
            if (meshletTableBytes > 0)
            {
                Buffer.MemoryCopy(pMeshlets, pDstMeshlets, meshletTableBytes, meshletTableBytes);
            }

            var bytesX = (int)(header->packedPosFormat & 0xFFu);
            var bytesY = (int)((header->packedPosFormat >> 8) & 0xFFu);
            var bytesZ = (int)((header->packedPosFormat >> 16) & 0xFFu);
            var hasAnyColor = (header->packedPosFormat & POS_FORMAT_HAS_COLOR_BIT) != 0u;
            var isSkinned = (header->packedPosFormat & POS_FORMAT_IS_SKINNED_BIT) != 0u;
            var use16BitBones = (header->packedPosFormat & POS_FORMAT_SKIN_16BIT_BIT) != 0u;
            var hasSkinnedBones = (header->packedPosFormat & POS_FORMAT_HAS_SKINNED_BONES_BIT) != 0u;
            var skinBytes = isSkinned ? (use16BitBones ? SkinVertexWeights.PACKED_16BIT_BYTES : SkinVertexWeights.PACKED_8BIT_BYTES) : 0;
            var uniqueCount = (int)header->uniqueVertexCount;

            var pMlHeaders = (DiskMeshletHeader*)(pDisk + sizeof(DiskPageHeader));
            var pSameRefs = (ushort*)(pDisk + header->samePageRefOffset);
            var pParentRefs = (uint*)(pDisk + header->parentRefOffset);

            var pDx = pDisk + header->uniquePosOffset;
            var pDy = pDx + Align4(uniqueCount * bytesX);
            var pDz = pDy + Align4(uniqueCount * bytesY);

            var pNormals = (uint*)(pDisk + header->uniqueAttrOffset);
            var pUvs = pNormals + uniqueCount;
            var pColors = hasAnyColor ? (pUvs + uniqueCount) : null;

            uint* pSkin0 = null;
            uint* pSkin1 = null;
            uint* pSkin2 = null;
            if (isSkinned && header->uniqueSkinOffset != 0u)
            {
                pSkin0 = (uint*)(pDisk + header->uniqueSkinOffset);
                pSkin1 = pSkin0 + uniqueCount;
                pSkin2 = use16BitBones ? (pSkin1 + uniqueCount) : null;
            }

            var srcTriCursor = pDisk + header->triangleOffset;
            var totalTriangles = 0u;

            for (var m = 0; m < mlCount; m++)
            {
                ref readonly var ml = ref pDstMeshlets[m];
                ref readonly var dm = ref pMlHeaders[m];

                var bitsX = (int)(ml.packedFormat & 0x1Fu);
                var bitsY = (int)((ml.packedFormat >> 5) & 0x1Fu);
                var bitsZ = (int)((ml.packedFormat >> 10) & 0x1Fu);
                var totalPosBits = bitsX + bitsY + bitsZ;
                var hasColor = (ml.packedFormat & (1u << 15)) != 0u;
                var attrBase = ((ml.packedFormat >> 16) & 0x7FFFu) << 2;
                var baseAttrBytes = hasColor ? 12 : 8;
                var attrStride = baseAttrBytes + skinBytes;

                UnpackQuantOrigin(ml.packedQuantOrigin0, ml.packedQuantOrigin1, out var mlMinX, out var mlMinY, out var mlMinZ);

                var pPosDst = (uint*)(pDst + ml.vertexOffset);
                var pAttrDst = pDst + attrBase;
                var pCtrl = (uint*)(pDisk + dm.ctrlByteOffset);

                var localUnique = 0u;
                var localSame = 0u;
                var localParent = 0u;

                for (var v = 0; v < ml.vertexCount; v++)
                {
                    var code = (pCtrl[v >> 4] >> ((v & 15) * 2)) & 0x3u;
                    uint qx, qy, qz, normal, uv, color;
                    uint skin0 = 0u, skin1 = 0u, skin2 = 0u;

                    if (code == REF_CODE_NEW_UNIQUE || code == REF_CODE_SAME_PAGE)
                    {
                        var uIdx = code == REF_CODE_NEW_UNIQUE
                            ? (int)(dm.uniqueVertexStart + localUnique++)
                            : pSameRefs[dm.samePageRefStart + localSame++];

                        if ((uint)uIdx >= (uint)uniqueCount)
                        {
                            return false;
                        }

                        qx = header->pageMinX + ReadPackedDelta(pDx, uIdx, bytesX);
                        qy = header->pageMinY + ReadPackedDelta(pDy, uIdx, bytesY);
                        qz = header->pageMinZ + ReadPackedDelta(pDz, uIdx, bytesZ);
                        normal = pNormals[uIdx];
                        uv = pUvs[uIdx];
                        color = pColors != null ? pColors[uIdx] : 0xFFFFFFFFu;
                        if (isSkinned && pSkin0 != null)
                        {
                            skin0 = pSkin0[uIdx];
                            skin1 = pSkin1[uIdx];
                            skin2 = pSkin2 != null ? pSkin2[uIdx] : 0u;
                        }
                    }
                    else
                    {
                        var packedRef = pParentRefs[dm.parentRefStart + localParent++];
                        UnpackParentRef(packedRef, out var depIdx, out var parentLocalMl, out var parentLocalVert);
                        if ((int)depIdx >= parentMemoryPages.Length)
                        {
                            return false;
                        }

                        var pParentPage = (byte*)parentMemoryPages[(int)depIdx];
                        if (pParentPage == null)
                        {
                            return false;
                        }

                        var pParentHeader = (PageHeader*)pParentPage;
                        if (parentLocalMl >= pParentHeader->meshletCount)
                        {
                            return false;
                        }

                        var pParentMeshlets = (Meshlet*)(pParentPage + pParentHeader->meshletOffset);
                        ref readonly var pMl = ref pParentMeshlets[parentLocalMl];
                        var pBitsX = (int)(pMl.packedFormat & 0x1Fu);
                        var pBitsY = (int)((pMl.packedFormat >> 5) & 0x1Fu);
                        var pBitsZ = (int)((pMl.packedFormat >> 10) & 0x1Fu);
                        var pTotalPosBits = pBitsX + pBitsY + pBitsZ;
                        var pHasColor = (pMl.packedFormat & (1u << 15)) != 0u;
                        var pAttrBase = ((pMl.packedFormat >> 16) & 0x7FFFu) << 2;
                        var pBaseAttrBytes = pHasColor ? 12 : 8;
                        var pAttrStride = pBaseAttrBytes + skinBytes;

                        UnpackQuantOrigin(pMl.packedQuantOrigin0, pMl.packedQuantOrigin1, out var pMinX, out var pMinY, out var pMinZ);

                        var pPosSrc = (uint*)(pParentPage + pMl.vertexOffset);
                        var pBitOff = (int)parentLocalVert * pTotalPosBits;
                        qx = pMinX + ReadBits(pPosSrc, pBitOff, pBitsX);
                        qy = pMinY + ReadBits(pPosSrc, pBitOff + pBitsX, pBitsY);
                        qz = pMinZ + ReadBits(pPosSrc, pBitOff + pBitsX + pBitsY, pBitsZ);

                        var pAttrSrc = (uint*)(pParentPage + pAttrBase + parentLocalVert * (uint)pAttrStride);
                        normal = pAttrSrc[0];
                        uv = pAttrSrc[1];
                        color = pHasColor ? pAttrSrc[2] : 0xFFFFFFFFu;
                        if (isSkinned)
                        {
                            var pSkinSrc = (uint*)((byte*)pAttrSrc + pBaseAttrBytes);
                            skin0 = pSkinSrc[0];
                            skin1 = pSkinSrc[1];
                            if (use16BitBones)
                            {
                                skin2 = pSkinSrc[2];
                            }
                        }
                    }

                    if (totalPosBits > 0)
                    {
                        var baseBit = v * totalPosBits;
                        WriteBits(pPosDst, baseBit, qx - mlMinX, bitsX);
                        WriteBits(pPosDst, baseBit + bitsX, qy - mlMinY, bitsY);
                        WriteBits(pPosDst, baseBit + bitsX + bitsY, qz - mlMinZ, bitsZ);
                    }

                    var pOutAttr = (uint*)(pAttrDst + v * attrStride);
                    pOutAttr[0] = normal;
                    pOutAttr[1] = uv;
                    if (hasColor)
                    {
                        pOutAttr[2] = color;
                    }
                    if (isSkinned)
                    {
                        var pOutSkin = (uint*)((byte*)pOutAttr + baseAttrBytes);
                        pOutSkin[0] = skin0;
                        pOutSkin[1] = skin1;
                        if (use16BitBones)
                        {
                            pOutSkin[2] = skin2;
                        }
                    }
                }

                var triBits = ml.triangleCount * 18;
                var triBytes = triBits > 0 ? ((triBits + 31) >> 5) * 4 : 0;
                if (triBytes > 0)
                {
                    Buffer.MemoryCopy(srcTriCursor, pDst + ml.triangleOffset, triBytes, triBytes);
                    srcTriCursor += triBytes;
                }

                totalTriangles += ml.triangleCount;
            }

            var resolvedSkinnedBonesOffset = 0u;
            if (hasSkinnedBones && header->diskSkinnedBonesOffset != 0u && header->memorySkinnedBonesOffset != 0u && mlCount > 0)
            {
                var bonesBytes = mlCount * sizeof(SkinnedMeshletBones);
                if (header->diskSkinnedBonesOffset + bonesBytes > diskPage.Length || header->memorySkinnedBonesOffset + bonesBytes > (int)header->memoryPageSize)
                {
                    return false;
                }

                Buffer.MemoryCopy(pDisk + header->diskSkinnedBonesOffset, pDst + header->memorySkinnedBonesOffset, bonesBytes, bonesBytes);
                resolvedSkinnedBonesOffset = header->memorySkinnedBonesOffset;
            }

            var pHeader = (PageHeader*)pDst;
            pHeader->magic = PageHeader.MAGIC;
            pHeader->meshletCount = header->meshletCount;
            pHeader->vertexCount = (ushort)header->totalVertexRefCount;
            pHeader->triangleCount = totalTriangles;
            pHeader->meshletOffset = (uint)sizeof(PageHeader);
            pHeader->vertexOffset = mlCount > 0 ? pDstMeshlets[0].vertexOffset : (uint)(sizeof(PageHeader) + meshletTableBytes);
            pHeader->triangleOffset = mlCount > 0 ? pDstMeshlets[0].triangleOffset : (uint)(sizeof(PageHeader) + meshletTableBytes);
            pHeader->pageIndex = mlCount > 0 ? pDstMeshlets[0].pageIndex : 0u;
            pHeader->skinnedBonesOffset = resolvedSkinnedBonesOffset;

            bytesWritten = (int)header->memoryPageSize;
            return true;
        }
    }
}
