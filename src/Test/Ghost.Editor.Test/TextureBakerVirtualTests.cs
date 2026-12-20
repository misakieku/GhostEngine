using Ghost.AssetForge.Core.Bakers;
using Ghost.AssetForge.Core.Models;
using Ghost.AssetForge.Core.Services;
using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Core.Utilities;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.Editor.Test;

[TestClass]
[DoNotParallelize]
public class TextureBakerVirtualTests
{
    private string _tempDir = string.Empty;

    [TestInitialize]
    public void SetUp()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "GhostTextureBakerVT_" + Guid.NewGuid());
        Directory.CreateDirectory(_tempDir);
    }

    [TestCleanup]
    public void TearDown()
    {
        if (Directory.Exists(_tempDir))
        {
            try
            {
                Directory.Delete(_tempDir, true);
            }
            catch { }
        }
    }

    [TestMethod]
    public void TestShouldBakeAsVirtualTextureRules()
    {
        var autoSettings = new TextureBakeSettings();

        // BC7 (98): 256x256 tile -> 512x512 is valid and meets default MinVirtualSize=512
        Assert.IsTrue(TextureBaker.ShouldBakeAsVirtualTexture(autoSettings, 512, 512, TextureDimension.Texture2D, 98));
        Assert.IsFalse(TextureBaker.ShouldBakeAsVirtualTexture(autoSettings, 256, 256, TextureDimension.Texture2D, 98));

        // BC4 (80): 512x256 tile -> 512x512 violates MipRegion <= 0.5 * Mip0Width, 1024x512 is valid
        Assert.IsFalse(TextureBaker.ShouldBakeAsVirtualTexture(autoSettings, 512, 512, TextureDimension.Texture2D, 80));
        Assert.IsTrue(TextureBaker.ShouldBakeAsVirtualTexture(autoSettings, 1024, 512, TextureDimension.Texture2D, 80));

        // Cubemaps and Resident mode never virtualize
        Assert.IsFalse(TextureBaker.ShouldBakeAsVirtualTexture(autoSettings, 1024, 1024, TextureDimension.TextureCube, 95));

        var residentSettings = new TextureBakeSettings
        {
            Advanced = new TextureBakeSettings.AdvancedSettings { StreamingMode = TextureStreamingMode.Resident }
        };
        Assert.IsFalse(TextureBaker.ShouldBakeAsVirtualTexture(residentSettings, 2048, 2048, TextureDimension.Texture2D, 98));
    }

    [TestMethod]
    public unsafe void TestTiledRepackingRoundTripUniformAndMorton()
    {
        const uint width = 1024;
        const uint height = 1024;
        const uint mipLevels = 11; // 1024 -> 1
        const uint dxgiBc7 = 98;
        const uint bytesPerBlock = 16;

        // Build synthetic DDS10 payload
        var mipOffsets = new int[mipLevels];
        var mipSizes = new int[mipLevels];
        var totalBlockBytes = 0;

        for (var m = 0u; m < mipLevels; m++)
        {
            var mw = Math.Max(1u, width >> (int)m);
            var mh = Math.Max(1u, height >> (int)m);
            var bx = (mw + 3u) / 4u;
            var by = (mh + 3u) / 4u;
            var sz = (int)(bx * by * bytesPerBlock);
            mipOffsets[m] = totalBlockBytes;
            mipSizes[m] = sz;
            totalBlockBytes += sz;
        }

        var ddsHeaderSize = sizeof(uint) + sizeof(DDS_HEADER) + sizeof(DDS_HEADER_DXT10);
        var ddsBytes = new byte[ddsHeaderSize + totalBlockBytes];

        fixed (byte* pDds = ddsBytes)
        {
            *(uint*)pDds = DDSUtility.DDS_MAGIC;
            var pHeader = (DDS_HEADER*)(pDds + sizeof(uint));
            pHeader->dwSize = (uint)sizeof(DDS_HEADER);
            pHeader->dwFlags = 0x1 | 0x2 | 0x4 | 0x1000 | 0x20000;
            pHeader->dwHeight = height;
            pHeader->dwWidth = width;
            pHeader->dwMipMapCount = mipLevels;
            pHeader->ddspf.dwSize = (uint)sizeof(DDS_PIXELFORMAT);
            pHeader->ddspf.dwFlags = 0x4; // DDPF_FOURCC
            pHeader->ddspf.dwFourCC = DDSUtility.FOURCC_DX10;

            var pDx10 = (DDS_HEADER_DXT10*)(pDds + sizeof(uint) + sizeof(DDS_HEADER));
            pDx10->dxgiFormat = dxgiBc7;
            pDx10->resourceDimension = 3; // Texture2D
            pDx10->arraySize = 1;
        }

        // Fill mip 0 with alternating uniform tiles (tx == 0) and unique pattern tiles (tx > 0), and mips 1..10 with unique patterns.
        for (var m = 0u; m < mipLevels; m++)
        {
            var mw = Math.Max(1u, width >> (int)m);
            var mh = Math.Max(1u, height >> (int)m);
            var bx = (mw + 3u) / 4u;
            var by = (mh + 3u) / 4u;
            var mipSpan = ddsBytes.AsSpan(ddsHeaderSize + mipOffsets[m], mipSizes[m]);

            for (var y = 0u; y < by; y++)
            {
                for (var x = 0u; x < bx; x++)
                {
                    var blockOffset = (int)((y * bx + x) * bytesPerBlock);
                    var blockSpan = mipSpan.Slice(blockOffset, (int)bytesPerBlock);

                    // Make tile (0, *) in mip 0 uniform constant 0x7E
                    if (m == 0 && x < 64u)
                    {
                        blockSpan.Fill(0x7E);
                    }
                    else
                    {
                        for (var b = 0; b < (int)bytesPerBlock; b++)
                        {
                            blockSpan[b] = (byte)((m * 31u + x * 17u + y * 13u + (uint)b) & 0xFFu);
                        }
                    }
                }
            }
        }

        using var outStream = new MemoryStream();
        TextureBaker.WriteTiledVirtualTextureFromDds(ddsBytes, outStream, TextureDimension.Texture2D, 8, 4, out var texHeader, out var vtHeader);
        var packed = outStream.ToArray();
        var packedSpan = packed.AsSpan();

        Assert.AreEqual(TextureContentHeader.MAGIC, texHeader.magic);
        Assert.AreEqual(TextureContentHeader.TILED_VERSION, texHeader.version);
        Assert.AreEqual(width, texHeader.width);
        Assert.AreEqual(height, texHeader.height);
        Assert.AreEqual(mipLevels, texHeader.mipLevels);
        Assert.AreEqual(dxgiBc7, texHeader.dxgiFormat);
        Assert.AreEqual(1u, texHeader.arraySize);

        Assert.AreEqual(dxgiBc7, vtHeader.dxgiFormat);
        Assert.AreEqual(256u, vtHeader.tileWidthInTexels);
        Assert.AreEqual(256u, vtHeader.tileHeightInTexels);
        Assert.AreEqual(16u, vtHeader.bytesPerBlock);
        Assert.AreEqual(3u, vtHeader.standardMipCount); // 1024, 512, 256
        Assert.AreEqual(8u, vtHeader.tailMipCount);     // 128..1
        Assert.AreEqual(21u, vtHeader.totalTileCount);  // 16 + 4 + 1

        var mipInfos = MemoryMarshal.Cast<byte, VirtualTextureMipInfo>(packedSpan.Slice((int)vtHeader.mipInfoOffset, (int)(vtHeader.standardMipCount * sizeof(VirtualTextureMipInfo))));
        var tileEntries = MemoryMarshal.Cast<byte, VirtualTextureTileEntry>(packedSpan.Slice((int)vtHeader.tileDirectoryOffset, (int)(vtHeader.totalTileCount * sizeof(VirtualTextureTileEntry))));

        // Verify tile (tx=0, ty=0..3) in mip 0 were deduplicated as UniformBlock
        for (var ty = 0u; ty < 4u; ty++)
        {
            var entry = tileEntries[(int)(mipInfos[0].firstTileIndex + ty * mipInfos[0].tilesX)];
            Assert.AreEqual(VirtualTextureCompressionMethod.UniformBlock, entry.compressionMethod);
            for (var b = 0; b < 16; b++)
            {
                Assert.AreEqual(0x7E, entry.uniformBlock[b]);
            }
        }

        // Verify Morton order disk offsets in mip 0
        var prevOffset = 0UL;
        var coords = new List<(uint morton, uint tx, uint ty)>();
        for (var ty = 0u; ty < 4u; ty++)
        {
            for (var tx = 0u; tx < 4u; tx++)
            {
                coords.Add((VirtualTextureConstants.EncodeMorton2D(tx, ty), tx, ty));
            }
        }
        coords.Sort((a, b) => a.morton.CompareTo(b.morton));
        foreach (var (_, tx, ty) in coords)
        {
            var entry = tileEntries[(int)(mipInfos[0].firstTileIndex + ty * 4u + tx)];
            if (entry.compressionMethod != VirtualTextureCompressionMethod.UniformBlock)
            {
                Assert.IsGreaterThan(prevOffset, entry.dataOffset);
                prevOffset = entry.dataOffset;
            }
        }

        // Decode and verify every single block of every standard tile against source DDS
        var decodedTile = new byte[VirtualTextureConstants.TILE_SIZE_BYTES];
        for (var m = 0u; m < vtHeader.standardMipCount; m++)
        {
            var mw = Math.Max(1u, width >> (int)m);
            var bx = (mw + 3u) / 4u;
            var mipRowBytes = (int)(bx * bytesPerBlock);
            var ddsMip = ddsBytes.AsSpan(ddsHeaderSize + mipOffsets[m], mipSizes[m]);
            ref readonly var info = ref mipInfos[(int)m];

            for (var ty = 0u; ty < info.tilesY; ty++)
            {
                for (var tx = 0u; tx < info.tilesX; tx++)
                {
                    var entry = tileEntries[(int)(info.firstTileIndex + ty * info.tilesX + tx)];
                    if (entry.compressionMethod == VirtualTextureCompressionMethod.UniformBlock)
                    {
                        for (var block = 0; block < VirtualTextureConstants.TILE_SIZE_BYTES; block += 16)
                        {
                            new ReadOnlySpan<byte>(entry.uniformBlock, 16).CopyTo(decodedTile.AsSpan(block, 16));
                        }
                    }
                    else if (entry.compressionMethod == VirtualTextureCompressionMethod.Zstd)
                    {
                        var ok = ZstandardDecoder.TryDecompress(packedSpan.Slice((int)entry.dataOffset, (int)entry.compressedSize), decodedTile, out var written);
                        Assert.IsTrue(ok);
                        Assert.AreEqual(VirtualTextureConstants.TILE_SIZE_BYTES, written);
                    }
                    else
                    {
                        packedSpan.Slice((int)entry.dataOffset, VirtualTextureConstants.TILE_SIZE_BYTES).CopyTo(decodedTile);
                    }

                    const int tileRowBytes = 64 * 16;
                    for (var row = 0; row < 64; row++)
                    {
                        var expectedRow = ddsMip.Slice((int)((ty * 64 + row) * mipRowBytes + tx * tileRowBytes), tileRowBytes);
                        var actualRow = decodedTile.AsSpan(row * tileRowBytes, tileRowBytes);
                        Assert.IsTrue(expectedRow.SequenceEqual(actualRow), $"Mismatch at mip {m} tile ({tx},{ty}) row {row}");
                    }
                }
            }
        }

        // Verify packed tail bytes match DDS tail mips
        var decodedTail = new byte[vtHeader.tailUncompressedSize];
        if (vtHeader.tailCompressionMethod == VirtualTextureCompressionMethod.Zstd)
        {
            var ok = ZstandardDecoder.TryDecompress(packedSpan.Slice((int)vtHeader.tailDataOffset, (int)vtHeader.tailCompressedSize), decodedTail, out var written);
            Assert.IsTrue(ok);
            Assert.AreEqual((int)vtHeader.tailUncompressedSize, written);
        }
        else
        {
            packedSpan.Slice((int)vtHeader.tailDataOffset, (int)vtHeader.tailUncompressedSize).CopyTo(decodedTail);
        }

        var expectedTail = ddsBytes.AsSpan(ddsHeaderSize + mipOffsets[(int)vtHeader.standardMipCount]);
        Assert.IsTrue(expectedTail.SequenceEqual(decodedTail), "Tail mip data mismatch.");
    }

    [TestMethod]
    public async Task TestTextureBakerAndPackServicePerAssetVirtualCompression()
    {
        var registry = new BakerRegistry();
        var projectService = new ProjectService(registry);
        var projectDir = Path.Combine(_tempDir, "TextureVTProject");
        projectService.CreateProject(projectDir, "TextureVTProject");
        projectService.CurrentProject!.BakeSettings.Compression = CompressionMethod.Zstd;

        var assetDir = projectService.AssetDirectories[0];
        foreach (var dir in Directory.GetDirectories(assetDir))
        {
            Directory.Delete(dir, true);
        }

        var texDir = Path.Combine(assetDir, "Textures");
        Directory.CreateDirectory(texDir);

        var smallPath = Path.Combine(texDir, "small.tga");
        var largePath = Path.Combine(texDir, "large.tga");
        WriteSolidTga(smallPath, 64, 64, 255, 0, 0, 255);
        WriteCheckerTga(largePath, 512, 512);

        projectService.SaveMetadata(smallPath + ".meta", new AssetMetadata
        {
            Id = Guid.NewGuid(),
            Type = AssetType.Texture,
            Settings = new TextureBakeSettings
            {
                Advanced = new TextureBakeSettings.AdvancedSettings
                {
                    MaxSize = TextureSize.Size512,
                    CompressionLevel = TextureCompressionLevel.Low,
                }
            }
        });

        projectService.SaveMetadata(largePath + ".meta", new AssetMetadata
        {
            Id = Guid.NewGuid(),
            Type = AssetType.Texture,
            Settings = new TextureBakeSettings
            {
                Advanced = new TextureBakeSettings.AdvancedSettings
                {
                    MaxSize = TextureSize.Size512,
                    CompressionLevel = TextureCompressionLevel.Low,
                }
            }
        });

        var bakeService = new BakeService(projectService.GetContext(), registry);
        var bakeResult = await bakeService.BakeProjectAsync();
        Assert.AreEqual(2, bakeResult.Succeeded);

        var packService = new PackService(projectService.GetContext(), registry);
        await packService.PackProjectAsync();

        var manifest = await Manifest.LoadFromDiskAsync(Path.Combine(projectService.BuildDirectory, "manifest.json"));
        Assert.AreEqual(HeaderPackConstants.FILE_NAME, manifest.HeaderFileName);
        var headersPath = Path.Combine(projectService.BuildDirectory, manifest.HeaderFileName);
        Assert.IsTrue(File.Exists(headersPath));
        var headersBytes = await File.ReadAllBytesAsync(headersPath);

        var smallInfo = manifest.Assets["Textures/small"];
        var largeInfo = manifest.Assets["Textures/large"];
        Assert.AreEqual(AssetType.Texture, smallInfo.AssetType);
        Assert.AreEqual(CompressionMethod.Zstd, smallInfo.Compression);
        Assert.AreEqual((uint)Unsafe.SizeOf<TextureContentHeader>(), smallInfo.HeaderSize);

        Assert.AreEqual(AssetType.VirtualTexture, largeInfo.AssetType);
        Assert.AreEqual(CompressionMethod.None, largeInfo.Compression);
        Assert.AreEqual((uint)(Unsafe.SizeOf<TextureContentHeader>() + Unsafe.SizeOf<VirtualTextureHeader>()), largeInfo.HeaderSize);

        var smallTexHeader = MemoryMarshal.Read<TextureContentHeader>(headersBytes.AsSpan((int)smallInfo.HeaderOffset, (int)smallInfo.HeaderSize));
        Assert.AreEqual(TextureContentHeader.MAGIC, smallTexHeader.magic);
        Assert.AreEqual(TextureContentHeader.VERSION, smallTexHeader.version);
        Assert.AreNotEqual(0u, smallTexHeader.dxgiFormat);
        Assert.AreEqual(1u, smallTexHeader.arraySize);

        var largeHeaderSpan = headersBytes.AsSpan((int)largeInfo.HeaderOffset, (int)largeInfo.HeaderSize);
        var largeTexHeader = MemoryMarshal.Read<TextureContentHeader>(largeHeaderSpan);
        var largeVtHeader = MemoryMarshal.Read<VirtualTextureHeader>(largeHeaderSpan[Unsafe.SizeOf<TextureContentHeader>()..]);
        Assert.AreEqual(TextureContentHeader.TILED_VERSION, largeTexHeader.version);
        Assert.AreEqual(largeVtHeader.dxgiFormat, largeTexHeader.dxgiFormat);
        Assert.AreEqual(largeVtHeader.arraySize, largeTexHeader.arraySize);

        // Source .meta files are updated from the baker's OutputAssetType.
        Assert.AreEqual(AssetType.Texture, ProjectContext.LoadMetadata(smallPath + ".meta")!.Type);
        Assert.AreEqual(AssetType.VirtualTexture, ProjectContext.LoadMetadata(largePath + ".meta")!.Type);
    }

    private static void WriteSolidTga(string path, ushort width, ushort height, byte r, byte g, byte b, byte a)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        var header = new byte[18];
        header[2] = 2; // uncompressed true-color
        BitConverter.TryWriteBytes(header.AsSpan(12, 2), width);
        BitConverter.TryWriteBytes(header.AsSpan(14, 2), height);
        header[16] = 32;
        header[17] = 8;
        fs.Write(header);

        var row = new byte[width * 4];
        for (var x = 0; x < width; x++)
        {
            row[x * 4 + 0] = b;
            row[x * 4 + 1] = g;
            row[x * 4 + 2] = r;
            row[x * 4 + 3] = a;
        }
        for (var y = 0; y < height; y++)
        {
            fs.Write(row);
        }
    }

    private static void WriteCheckerTga(string path, ushort width, ushort height)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        var header = new byte[18];
        header[2] = 2;
        BitConverter.TryWriteBytes(header.AsSpan(12, 2), width);
        BitConverter.TryWriteBytes(header.AsSpan(14, 2), height);
        header[16] = 32;
        header[17] = 8;
        fs.Write(header);

        var row = new byte[width * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var v = (byte)(((x ^ y) & 16) != 0 ? 220 : 40);
                row[x * 4 + 0] = v;
                row[x * 4 + 1] = (byte)(x & 0xFF);
                row[x * 4 + 2] = (byte)(y & 0xFF);
                row[x * 4 + 3] = 255;
            }
            fs.Write(row);
        }
    }
}
