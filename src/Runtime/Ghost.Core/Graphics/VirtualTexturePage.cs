using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.Core.Graphics;

public static class VirtualTextureConstants
{
    /// <summary>
    /// Standard D3D12 tiled resource tile size in bytes (64 KB).
    /// </summary>
    public const int TILE_SIZE_BYTES = 64 * 1024;

    /// <summary>
    /// Block-compressed formats always use 4x4 texel blocks.
    /// </summary>
    public const uint BC_BLOCK_DIMENSION = 4u;

    /// <summary>
    /// Computes the D3D12 standard 64 KB tile shape in texels and block byte size for supported BC DXGI formats.
    /// </summary>
    public static bool TryGetStandardTileShape(uint dxgiFormat, out uint tileWidthTexels, out uint tileHeightTexels, out uint bytesPerBlock)
    {
        // DXGI_FORMAT values:
        // 71/72 = BC1, 74/75 = BC2, 77/78 = BC3, 80/81 = BC4, 83/84 = BC5, 95/96 = BC6H, 98/99 = BC7
        switch (dxgiFormat)
        {
            case 71:
            case 72:
            case 80:
            case 81:
                tileWidthTexels = 512u;
                tileHeightTexels = 256u;
                bytesPerBlock = 8u;
                return true;

            case 74:
            case 75:
            case 77:
            case 78:
            case 83:
            case 84:
            case 95:
            case 96:
            case 98:
            case 99:
                tileWidthTexels = 256u;
                tileHeightTexels = 256u;
                bytesPerBlock = 16u;
                return true;

            default:
                tileWidthTexels = 0u;
                tileHeightTexels = 0u;
                bytesPerBlock = 0u;
                return false;
        }
    }

    /// <summary>
    /// Encodes 2D tile coordinates into a 32-bit Morton (Z-order) index.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint EncodeMorton2D(uint x, uint y)
    {
        return Part1By1(x) | (Part1By1(y) << 1);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Part1By1(uint n)
    {
        n &= 0x0000FFFFu;
        n = (n ^ (n << 8)) & 0x00FF00FFu;
        n = (n ^ (n << 4)) & 0x0F0F0F0Fu;
        n = (n ^ (n << 2)) & 0x33333333u;
        n = (n ^ (n << 1)) & 0x55555555u;
        return n;
    }
}

/// <summary>
/// Compression or deduplication encoding applied to a virtual texture tile or mip tail on disk.
/// </summary>
public enum VirtualTextureCompressionMethod : byte
{
    None = 0,
    Zstd = 1,
    UniformBlock = 2,
}

/// <summary>
/// Header immediately following <see cref="TextureContentHeader"/> when <c>version == TextureContentHeader.TILED_VERSION</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Size = 80)]
public struct VirtualTextureHeader
{
    public uint dxgiFormat;
    public uint arraySize;
    public uint tileWidthInTexels;
    public uint tileHeightInTexels;
    public uint bytesPerBlock;
    public uint standardMipCount;
    public uint tailMipCount;
    public uint totalTileCount;
    public ulong mipInfoOffset;
    public ulong tileDirectoryOffset;
    public ulong tailDataOffset;
    public uint tailCompressedSize;
    public uint tailUncompressedSize;
    public VirtualTextureCompressionMethod tailCompressionMethod;
    public byte reserved0;
    public ushort reserved1;
    public ulong reserved2;
}

/// <summary>
/// Per-mip tile grid metadata for a standard (non-packed) virtual texture mip level.
/// </summary>
[StructLayout(LayoutKind.Sequential, Size = 16)]
public struct VirtualTextureMipInfo
{
    public uint tilesX;
    public uint tilesY;
    public uint firstTileIndex;
    public uint reserved;
}

/// <summary>
/// Directory entry describing one 64 KB virtual texture tile on disk.
/// </summary>
/// <remarks>
/// When <see cref="compressionMethod"/> is <see cref="VirtualTextureCompressionMethod.UniformBlock"/>,
/// <see cref="uniformBlock"/> stores the repeating 8-byte or 16-byte BC block inline and no tile payload is stored on disk.
/// </remarks>
[StructLayout(LayoutKind.Explicit, Size = 24)]
public unsafe struct VirtualTextureTileEntry
{
    [FieldOffset(0)]
    public ulong dataOffset;

    [FieldOffset(8)]
    public uint compressedSize;

    [FieldOffset(12)]
    public uint reserved0;

    [FieldOffset(0)]
    public fixed byte uniformBlock[16];

    [FieldOffset(16)]
    public VirtualTextureCompressionMethod compressionMethod;

    [FieldOffset(17)]
    public byte reserved1;

    [FieldOffset(18)]
    public ushort reserved2;

    [FieldOffset(20)]
    public uint reserved3;
}
