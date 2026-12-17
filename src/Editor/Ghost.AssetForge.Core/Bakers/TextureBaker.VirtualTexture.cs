using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Core.Utilities;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.AssetForge.Core.Bakers;

internal partial class TextureBaker
{
    private const int VIRTUAL_TEXTURE_TILE_ZSTD_QUALITY = 3;

    private readonly struct MortonTileOrder(uint flatTileIndex, uint mortonCode) : IComparable<MortonTileOrder>
    {
        public readonly uint flatTileIndex = flatTileIndex;
        public readonly uint mortonCode = mortonCode;

        public int CompareTo(MortonTileOrder other) => mortonCode.CompareTo(other.mortonCode);
    }

    internal static bool ShouldBakeAsVirtualTexture(TextureBakeSettings settings, uint width, uint height, TextureDimension dimension, uint dxgiFormat)
    {
        if (settings.Advanced.StreamingMode == TextureStreamingMode.Resident)
        {
            return false;
        }

        if (dimension != TextureDimension.Texture2D && dimension != TextureDimension.Texture2DArray)
        {
            return false;
        }

        if (!VirtualTextureConstants.TryGetStandardTileShape(dxgiFormat, out var tileWidth, out var tileHeight, out _))
        {
            return false;
        }

        // D3D12 Sampler Feedback requires MipRegion <= 0.5 * Mip0Dimension in both axes (also ensures >= 2x2 tiles).
        if (width < tileWidth * 2u || height < tileHeight * 2u)
        {
            return false;
        }

        if (settings.Advanced.StreamingMode == TextureStreamingMode.Virtual)
        {
            return true;
        }

        var minSize = (uint)settings.Advanced.MinVirtualSize;
        return Math.Max(width, height) >= minSize;
    }

    internal static uint ResolveDxgiFormatFromDds(in DDS_HEADER header, in DDS_HEADER_DXT10? dxt10)
    {
        if (dxt10.HasValue)
        {
            return dxt10.Value.dxgiFormat;
        }

        return header.ddspf.dwFourCC switch
        {
            DDSUtility.FOURCC_DXT1 => 71u,
            DDSUtility.FOURCC_DXT3 => 74u,
            DDSUtility.FOURCC_DXT5 => 77u,
            DDSUtility.FOURCC_ATI1 or DDSUtility.FOURCC_BC4U => 80u,
            DDSUtility.FOURCC_ATI2 or DDSUtility.FOURCC_BC5U => 83u,
            _ => 0u,
        };
    }

    internal static unsafe void WriteTiledVirtualTextureFromDds(ReadOnlySpan<byte> ddsBytes, Stream dst, TextureDimension dimension, uint bpc, uint colorComponents)
    {
        if (!DDSUtility.TryParseDdsHeader(ddsBytes, out var ddsHeader, out var dxt10, out var dataOffset))
        {
            throw new InvalidDataException("Compressed texture output is not a valid DDS payload.");
        }

        var dxgiFormat = ResolveDxgiFormatFromDds(in ddsHeader, in dxt10);
        if (!VirtualTextureConstants.TryGetStandardTileShape(dxgiFormat, out var tileWidthTexels, out var tileHeightTexels, out var bytesPerBlock))
        {
            throw new NotSupportedException($"DXGI format {dxgiFormat} is not supported for tiled virtual texturing.");
        }

        var width = Math.Max(1u, ddsHeader.dwWidth);
        var height = Math.Max(1u, ddsHeader.dwHeight);
        var mipLevels = Math.Max(1u, ddsHeader.dwMipMapCount);
        var arraySize = dxt10.HasValue ? Math.Max(1u, dxt10.Value.arraySize) : 1u;

        // Compute standard (tilable) mips vs resident packed tail mips.
        var standardMipCount = 0u;
        for (var m = 0u; m < mipLevels; m++)
        {
            var mipW = Math.Max(1u, width >> (int)m);
            var mipH = Math.Max(1u, height >> (int)m);
            if (mipW >= tileWidthTexels && mipH >= tileHeightTexels)
            {
                standardMipCount++;
            }
            else
            {
                break;
            }
        }

        var tailMipCount = mipLevels - standardMipCount;
        var mipInfos = new VirtualTextureMipInfo[standardMipCount];
        var totalTileCount = 0u;

        for (var m = 0u; m < standardMipCount; m++)
        {
            var mipW = Math.Max(1u, width >> (int)m);
            var mipH = Math.Max(1u, height >> (int)m);
            var tilesX = (mipW + tileWidthTexels - 1u) / tileWidthTexels;
            var tilesY = (mipH + tileHeightTexels - 1u) / tileHeightTexels;

            mipInfos[m] = new VirtualTextureMipInfo
            {
                tilesX = tilesX,
                tilesY = tilesY,
                firstTileIndex = totalTileCount,
            };

            totalTileCount += tilesX * tilesY * arraySize;
        }

        // Compute linear byte offsets for every (slice, mip) inside the DDS payload.
        var sliceMipOffsets = new int[arraySize * mipLevels];
        var sliceMipSizes = new int[arraySize * mipLevels];
        var ddsCursor = (int)dataOffset;

        for (var s = 0u; s < arraySize; s++)
        {
            for (var m = 0u; m < mipLevels; m++)
            {
                var mipW = Math.Max(1u, width >> (int)m);
                var mipH = Math.Max(1u, height >> (int)m);
                var blocksX = (mipW + VirtualTextureConstants.BC_BLOCK_DIMENSION - 1u) / VirtualTextureConstants.BC_BLOCK_DIMENSION;
                var blocksY = (mipH + VirtualTextureConstants.BC_BLOCK_DIMENSION - 1u) / VirtualTextureConstants.BC_BLOCK_DIMENSION;
                var byteSize = checked((int)(blocksX * blocksY * bytesPerBlock));

                var idx = (int)(s * mipLevels + m);
                sliceMipOffsets[idx] = ddsCursor;
                sliceMipSizes[idx] = byteSize;
                ddsCursor += byteSize;
            }
        }

        if (ddsCursor > ddsBytes.Length)
        {
            throw new InvalidDataException($"DDS payload truncated: expected {ddsCursor} bytes, got {ddsBytes.Length} bytes.");
        }

        // Build uncompressed resident tail buffer (all tail mips for all slices).
        var tailUncompressedSize = 0;
        for (var s = 0u; s < arraySize; s++)
        {
            for (var m = standardMipCount; m < mipLevels; m++)
            {
                tailUncompressedSize += sliceMipSizes[(int)(s * mipLevels + m)];
            }
        }

        var tailBytes = tailUncompressedSize > 0 ? new byte[tailUncompressedSize] : Array.Empty<byte>();
        var tailWritePos = 0;
        for (var s = 0u; s < arraySize; s++)
        {
            for (var m = standardMipCount; m < mipLevels; m++)
            {
                var idx = (int)(s * mipLevels + m);
                var len = sliceMipSizes[idx];
                ddsBytes.Slice(sliceMipOffsets[idx], len).CopyTo(tailBytes.AsSpan(tailWritePos, len));
                tailWritePos += len;
            }
        }

        var zstdScratch = new byte[(int)ZstandardEncoder.GetMaxCompressedLength(Math.Max(VirtualTextureConstants.TILE_SIZE_BYTES, tailUncompressedSize))];
        var tailCompression = VirtualTextureCompressionMethod.None;
        ReadOnlySpan<byte> tailPayloadSpan = tailBytes;

        if (tailUncompressedSize > 0 &&
            ZstandardEncoder.TryCompress(tailBytes, zstdScratch, out var tailZstdLen, VIRTUAL_TEXTURE_TILE_ZSTD_QUALITY, ZstandardCompressionOptions.DefaultWindowLog2) &&
            tailZstdLen < tailUncompressedSize)
        {
            tailCompression = VirtualTextureCompressionMethod.Zstd;
            tailPayloadSpan = zstdScratch.AsSpan(0, tailZstdLen);
        }

        // Buffer into a seekable stream if dst does not support seeking.
        using var fallbackBuffer = dst.CanSeek ? null : new MemoryStream();
        var targetStream = dst.CanSeek ? dst : fallbackBuffer!;
        var assetStartPos = targetStream.Position;

        var texHeader = new TextureContentHeader
        {
            version = TextureContentHeader.TILED_VERSION,
            width = width,
            height = height,
            bpc = bpc,
            colorComponents = colorComponents,
            mipLevels = mipLevels,
            dimension = dimension,
        };

        var vtHeader = new VirtualTextureHeader
        {
            dxgiFormat = dxgiFormat,
            arraySize = arraySize,
            tileWidthInTexels = tileWidthTexels,
            tileHeightInTexels = tileHeightTexels,
            bytesPerBlock = bytesPerBlock,
            standardMipCount = standardMipCount,
            tailMipCount = tailMipCount,
            totalTileCount = totalTileCount,
            tailCompressedSize = (uint)tailPayloadSpan.Length,
            tailUncompressedSize = (uint)tailUncompressedSize,
            tailCompressionMethod = tailCompression,
        };

        var tileEntries = totalTileCount > 0 ? new VirtualTextureTileEntry[totalTileCount] : Array.Empty<VirtualTextureTileEntry>();

        // Write placeholder headers + tables.
        targetStream.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref texHeader, 1)));
        var vtHeaderPos = targetStream.Position;
        targetStream.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref vtHeader, 1)));

        vtHeader.mipInfoOffset = (ulong)(targetStream.Position - assetStartPos);
        if (mipInfos.Length > 0)
        {
            targetStream.Write(MemoryMarshal.AsBytes(mipInfos.AsSpan()));
        }

        var tileDirPos = targetStream.Position;
        vtHeader.tileDirectoryOffset = (ulong)(tileDirPos - assetStartPos);
        if (tileEntries.Length > 0)
        {
            targetStream.Write(MemoryMarshal.AsBytes(tileEntries.AsSpan()));
        }

        vtHeader.tailDataOffset = (ulong)(targetStream.Position - assetStartPos);
        if (!tailPayloadSpan.IsEmpty)
        {
            targetStream.Write(tailPayloadSpan);
        }

        // Extract, deduplicate, and compress each 64 KB tile in Morton order per (mip, slice).
        var tileBuffer = new byte[VirtualTextureConstants.TILE_SIZE_BYTES];
        var tileWidthBlocks = tileWidthTexels / VirtualTextureConstants.BC_BLOCK_DIMENSION;
        var tileHeightBlocks = tileHeightTexels / VirtualTextureConstants.BC_BLOCK_DIMENSION;
        var tileRowPitchBytes = (int)(tileWidthBlocks * bytesPerBlock);
        var mortonOrder = new List<MortonTileOrder>();

        for (var m = 0u; m < standardMipCount; m++)
        {
            var mipW = Math.Max(1u, width >> (int)m);
            var mipH = Math.Max(1u, height >> (int)m);
            var mipBlocksX = (mipW + VirtualTextureConstants.BC_BLOCK_DIMENSION - 1u) / VirtualTextureConstants.BC_BLOCK_DIMENSION;
            var mipBlocksY = (mipH + VirtualTextureConstants.BC_BLOCK_DIMENSION - 1u) / VirtualTextureConstants.BC_BLOCK_DIMENSION;
            var mipRowPitchBytes = (int)(mipBlocksX * bytesPerBlock);

            ref readonly var mipInfo = ref mipInfos[m];
            var tilesPerSlice = mipInfo.tilesX * mipInfo.tilesY;

            for (var s = 0u; s < arraySize; s++)
            {
                var ddsMipOffset = sliceMipOffsets[(int)(s * mipLevels + m)];
                var ddsMipSpan = ddsBytes.Slice(ddsMipOffset, sliceMipSizes[(int)(s * mipLevels + m)]);

                mortonOrder.Clear();
                for (var ty = 0u; ty < mipInfo.tilesY; ty++)
                {
                    for (var tx = 0u; tx < mipInfo.tilesX; tx++)
                    {
                        var flatIndex = mipInfo.firstTileIndex + s * tilesPerSlice + ty * mipInfo.tilesX + tx;
                        mortonOrder.Add(new MortonTileOrder(flatIndex, VirtualTextureConstants.EncodeMorton2D(tx, ty)));
                    }
                }
                mortonOrder.Sort();

                for (var i = 0; i < mortonOrder.Count; i++)
                {
                    var flatIndex = mortonOrder[i].flatTileIndex;
                    var localIndex = flatIndex - mipInfo.firstTileIndex - s * tilesPerSlice;
                    var tx = localIndex % mipInfo.tilesX;
                    var ty = localIndex / mipInfo.tilesX;

                    ExtractLinearTile(ddsMipSpan, mipBlocksX, mipBlocksY, mipRowPitchBytes, tx, ty, tileWidthBlocks, tileHeightBlocks, tileRowPitchBytes, bytesPerBlock, tileBuffer);

                    ref var entry = ref tileEntries[flatIndex];
                    if (TryReadUniformBlock(tileBuffer, bytesPerBlock))
                    {
                        entry.compressionMethod = VirtualTextureCompressionMethod.UniformBlock;
                        fixed (byte* pTile = tileBuffer)
                        fixed (byte* pUniform = entry.uniformBlock)
                        {
                            Unsafe.CopyBlockUnaligned(pUniform, pTile, bytesPerBlock);
                        }
                        continue;
                    }

                    entry.dataOffset = (ulong)(targetStream.Position - assetStartPos);
                    if (ZstandardEncoder.TryCompress(tileBuffer, zstdScratch, out var zstdLen, VIRTUAL_TEXTURE_TILE_ZSTD_QUALITY, ZstandardCompressionOptions.DefaultWindowLog2) &&
                        zstdLen < VirtualTextureConstants.TILE_SIZE_BYTES)
                    {
                        entry.compressionMethod = VirtualTextureCompressionMethod.Zstd;
                        entry.compressedSize = (uint)zstdLen;
                        targetStream.Write(zstdScratch.AsSpan(0, zstdLen));
                    }
                    else
                    {
                        entry.compressionMethod = VirtualTextureCompressionMethod.None;
                        entry.compressedSize = VirtualTextureConstants.TILE_SIZE_BYTES;
                        targetStream.Write(tileBuffer);
                    }
                }
            }
        }

        // Backpatch VirtualTextureHeader and VirtualTextureTileEntry[] with real offsets.
        var endPos = targetStream.Position;

        targetStream.Position = vtHeaderPos;
        targetStream.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref vtHeader, 1)));

        if (tileEntries.Length > 0)
        {
            targetStream.Position = tileDirPos;
            targetStream.Write(MemoryMarshal.AsBytes(tileEntries.AsSpan()));
        }

        targetStream.Position = endPos;

        if (fallbackBuffer != null)
        {
            fallbackBuffer.Position = 0;
            fallbackBuffer.CopyTo(dst);
        }
    }

    private static void ExtractLinearTile(ReadOnlySpan<byte> mipSpan, uint mipBlocksX, uint mipBlocksY, int mipRowPitchBytes, uint tileX, uint tileY, uint tileWidthBlocks, uint tileHeightBlocks, int tileRowPitchBytes, uint bytesPerBlock, byte[] tileBuffer)
    {
        var startBlockX = tileX * tileWidthBlocks;
        var startBlockY = tileY * tileHeightBlocks;
        var copyBlocksX = Math.Min(tileWidthBlocks, mipBlocksX - startBlockX);
        var copyBlocksY = Math.Min(tileHeightBlocks, mipBlocksY - startBlockY);
        var copyRowBytes = (int)(copyBlocksX * bytesPerBlock);

        if (copyBlocksX < tileWidthBlocks || copyBlocksY < tileHeightBlocks)
        {
            Array.Clear(tileBuffer);
        }

        var srcXByteOffset = (int)(startBlockX * bytesPerBlock);
        for (var row = 0u; row < copyBlocksY; row++)
        {
            var srcOffset = (int)(startBlockY + row) * mipRowPitchBytes + srcXByteOffset;
            var dstOffset = (int)row * tileRowPitchBytes;
            mipSpan.Slice(srcOffset, copyRowBytes).CopyTo(tileBuffer.AsSpan(dstOffset, copyRowBytes));
        }
    }

    private static unsafe bool TryReadUniformBlock(ReadOnlySpan<byte> tileBuffer, uint bytesPerBlock)
    {
        fixed (byte* pTile = tileBuffer)
        {
            if (bytesPerBlock == 16u)
            {
                var pBlocks = (UInt128*)pTile;
                var first = pBlocks[0];
                var count = tileBuffer.Length / 16;
                for (var i = 1; i < count; i++)
                {
                    if (pBlocks[i] != first)
                    {
                        return false;
                    }
                }
                return true;
            }

            if (bytesPerBlock == 8u)
            {
                var pBlocks = (ulong*)pTile;
                var first = pBlocks[0];
                var count = tileBuffer.Length / 8;
                for (var i = 1; i < count; i++)
                {
                    if (pBlocks[i] != first)
                    {
                        return false;
                    }
                }
                return true;
            }
        }

        return false;
    }
}
