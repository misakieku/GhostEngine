using Ghost.Core.Graphics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ghost.Core;

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(Manifest))]
internal partial class SourceGenerationContext : JsonSerializerContext { }

public enum AssetType
{
    Unknown,
    Texture,
    Mesh,
    Material,
    Shader,
    Scene,
    Audio,
    Video,
    Json,
    EntityPrefab,
    ComputeShader,
    WorkGraph,
    VirtualTexture,
    Skeleton,
    AnimationClip,
    BlendSpace
}

public enum CompressionMethod
{
    None = 0,
    Zstd = 1,
    LZ4 = 2
}

public enum TextureDimension : uint
{
    Unknown = unchecked((uint)-1),
    None = 0,
    Texture1D = 1,
    Texture2D = 2,
    Texture3D = 3,
    TextureCube = 4,
    Texture2DArray = 5,
    TextureCubeArray = 6
}
public enum ShaderType : uint
{
    Graphics = 0,
    Compute = 1,
    WorkGraph = 2,
}

[Flags]
public enum ShaderStageMask : byte
{
    None = 0,
    Amplification = 1 << 0,
    Mesh = 1 << 1,
    Pixel = 1 << 2,
    Compute = 1 << 3,
}

public enum ShaderStage : uint
{
    AmplificationShader,
    MeshShader,
    PixelShader,
    ComputeShader,
    Library // For ray tracing shaders or work graph shaders that don't fit into the traditional shader stages
}

public readonly struct AssetInfo()
{
    public Guid AssetId { get; init; }
    public AssetType AssetType { get; init; }
    public CompressionMethod Compression { get; init; } = CompressionMethod.None;
    public string PackFileName { get; init; } = string.Empty;
    public long Offset { get; init; }
    public long Size { get; init; }
    public long UncompressedSize { get; init; }
    public long HeaderOffset { get; init; }
    public uint HeaderSize { get; init; }
    public Guid[] Dependencies { get; init; } = Array.Empty<Guid>();
}

public static class AudioFileFormats
{
    public const string WAV = ".wav";
    public const string OGG = ".ogg";
    public const string FLAC = ".flac";
    public const string MP3 = ".mp3";

    public static readonly string[] SupportedExtensions = [WAV, OGG, FLAC, MP3];

    public static bool IsSupportedExtension(string pathOrExt)
    {
        var ext = pathOrExt.StartsWith('.') ? pathOrExt : Path.GetExtension(pathOrExt);
        for (var i = 0; i < SupportedExtensions.Length; i++)
        {
            if (ext.Equals(SupportedExtensions[i], StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsCompressedExtension(string pathOrExt)
    {
        var ext = pathOrExt.StartsWith('.') ? pathOrExt : Path.GetExtension(pathOrExt);
        return ext.Equals(OGG, StringComparison.OrdinalIgnoreCase)
            || ext.Equals(FLAC, StringComparison.OrdinalIgnoreCase)
            || ext.Equals(MP3, StringComparison.OrdinalIgnoreCase);
    }
}

public enum AudioBus : byte
{
    Master = 0,
    Music = 1,
    SFX = 2,
    UI = 3,
    Ambience = 4,
    Voice = 5,
}

public enum AudioLoadMode : byte
{
    /// <summary>Short, frequent SFX decoded into RAM on a background thread for zero trigger latency.</summary>
    Sample = 0,
    /// <summary>Medium SFX kept compressed in RAM and decoded on demand while playing.</summary>
    CompressedSample = 1,
    /// <summary>Long music, ambience, or VO streamed from disk or pack in small ring buffers.</summary>
    Stream = 2,
}

/// <summary>
/// The uncompressed header stored alongside a baked audio asset (<c>GAUD</c>).
/// </summary>
[StructLayout(LayoutKind.Sequential, Size = 64)]
public struct AudioContentHeader()
{
    public const uint MAGIC = 0x44554147; // "GAUD"
    public const uint VERSION = 1;

    public uint magic = MAGIC;
    public uint version = VERSION;

    public AudioLoadMode loadMode = AudioLoadMode.Sample;
    public AudioBus defaultBus = AudioBus.SFX;
    public byte channels;
    public byte bitDepth;
    public uint sampleRate;
    public float durationSeconds;
    public uint loopStartSamples;
    public uint loopEndSamples;
    public uint reserved;
    public long dataOffset;
    public long dataSize;
}

/// <summary>
/// The header for a texture asset, containing metadata about the texture's properties.
/// </summary>
/// <remarks>
/// For <see cref="VERSION"/> (1), the binary layout is:
/// [TextureContentHeader][DDS or raw texture data].
/// For <see cref="TILED_VERSION"/> (2), the binary layout is:
/// [TextureContentHeader][VirtualTextureHeader][VirtualTextureMipInfo[]][VirtualTextureTileEntry[]][TailData][TilePayloads].
/// </remarks>
[StructLayout(LayoutKind.Sequential, Size = 64)]
public struct TextureContentHeader()
{
    public const uint MAGIC = 0x58455447; // GTEX
    public const uint VERSION = 1;
    public const uint TILED_VERSION = 2;

    public uint magic = MAGIC;
    public uint version = VERSION;

    public uint width;
    public uint height;
    public uint bpc;
    public uint mipLevels;

    public TextureDimension dimension;
    public uint colorComponents;
    public uint dxgiFormat;
    public uint arraySize;
}

/// <summary>
/// The header for a shader asset, containing metadata about the shader's properties and its passes.
/// </summary>
/// <remarks>
/// The layout of the shader asset in binary will be:
/// [ShaderContentHeader]
/// For each pass:
///   [PassHeader]
///   [EntryPointHeader * entryPointCount]
///   [Bytecode]
/// </remarks>
[StructLayout(LayoutKind.Sequential, Size = 64)]
public struct ShaderContentHeader()
{
    public struct PassHeader
    {
        public uint entryPointCount;
        public PassSemantic semantic;
        public ShaderStageMask stageMask;
        public ushort variantCount;
        public ulong passId;
        public PipelineState localPipeline;
        public long nameOffset; // Offset relative to the start of the asset
        public uint nameSize;
        public uint shadingModelId;
        public long dataOffset; // Offset relative to the start of the asset
        public long dataSize;
    }

    public struct VariantHeader
    {
        public uint entryPointCount;
        public uint keywordCount;
        public long keywordOffset; // Offset relative to the start of the asset
        public uint keywordSize;
        public long dataOffset;    // Offset relative to the start of the asset
        public long dataSize;
    }

    public struct EntryPointHeader
    {
        public ShaderStage stage;
        public uint reserved;
        public ulong bytecodeHash;
        public long byteCodeOffset; // Offset to the shader bytecode for this entry point, relative to the start of the pass data
        public long byteCodeSize;
    }

    public const uint MAGIC = 0x52484453; // SHDR
    public const uint VERSION = 6;

    public uint magic = MAGIC;
    public uint version = VERSION;

    public ShaderType shaderType;
    public uint passCount;
    public uint propertyBufferSize;
    public ulong shaderId;
    public ulong familyId;
    public ulong layoutHash;
    public long nameOffset; // Offset relative to the start of the asset
    public uint nameSize;
}

[Flags]
public enum CacheFileFlags : uint
{
    None = 0,
    SkipPackCompression = 1 << 0,
}

/// <summary>
/// The header written at offset 0 of every cache file produced by the asset baker.
/// </summary>
/// <remarks>
/// The layout of the cache file in binary will be:
/// [CacheFileHeader]
/// [Baker bulk payload]
///
/// Any uncompressed asset header written via <c>AssetBakerContext.SetAssetHeader</c> is stored
/// alongside the cache file in a <c>.header</c> sidecar and concatenated into <c>headers.bin</c>
/// during packing.
///
/// The <see cref="bakerVersion"/> is a stable FNV-1a hash of the baker class name and
/// settings type name, so cache files produced by an older baker version or a different
/// settings type are detected and force a rebake instead of silently producing corrupt packs.
/// </remarks>
[StructLayout(LayoutKind.Sequential, Size = 16)]
public struct CacheFileHeader()
{
    public const uint MAGIC = 0x46435347; // "GSCF" — little-endian byte order, matching GTEX/SHDR
    public const int SIZE = 16;

    public uint magic = MAGIC;
    public uint bakerVersion;
    public CacheFileFlags flags = CacheFileFlags.None;
    public AssetType outputAssetType = AssetType.Unknown;

    /// <summary>
    /// Computes a stable content-format version for a baker/settings type pair.
    /// </summary>
    /// <param name="bakerType">The concrete baker implementation type.</param>
    /// <param name="settingsType">The concrete bake-settings type consumed by the baker.</param>
    /// <returns>
    /// A 32-bit FNV-1a hash over the UTF-8 bytes of <c>bakerType.FullName + ":" + settingsType.FullName</c>.
    /// </returns>
    public static uint ComputeBakerVersion(Type bakerType, Type settingsType)
    {
        return Fnv1a($"v6:{bakerType.FullName}:{settingsType.FullName}");
    }

    /// <summary>
    /// Computes a stable 32-bit FNV-1a hash over the UTF-8 bytes of <paramref name="value"/>.
    /// </summary>
    /// <remarks>
    /// Unlike <see cref="string.GetHashCode"/> (which is randomized per process), this is
    /// deterministic across runs and frameworks, making it safe to persist to disk.
    /// </remarks>
    public static uint Fnv1a(string value)
    {
        const uint OFFSET_BASIS = 2166136261;
        const uint PRIME = 16777619;

        var hash = OFFSET_BASIS;
        foreach (var b in Encoding.UTF8.GetBytes(value))
        {
            hash ^= b;
            hash *= PRIME;
        }

        return hash;
    }

    /// <summary>
    /// Writes this header to the given stream at its current position.
    /// </summary>
    public readonly void WriteTo(Stream stream)
    {
        Span<byte> bytes = stackalloc byte[SIZE];
        MemoryMarshal.Write(bytes, in this);
        stream.Write(bytes);
    }

    /// <summary>
    /// Attempts to read a <see cref="CacheFileHeader"/> from the given stream at its current position.
    /// </summary>
    /// <returns><c>true</c> when a full header was read; <c>false</c> at end-of-stream or on a short read.</returns>
    public static bool TryReadFrom(Stream stream, out CacheFileHeader header)
    {
        Span<byte> bytes = stackalloc byte[SIZE];
        var totalRead = 0;
        while (totalRead < SIZE)
        {
            var read = stream.Read(bytes[totalRead..]);
            if (read == 0)
            {
                header = default;
                return false;
            }
            totalRead += read;
        }

        header = MemoryMarshal.Read<CacheFileHeader>(bytes);
        return true;
    }
}

/// <summary>
/// The header written at offset 0 of every pack file.
/// </summary>
/// <remarks>
/// Layout:
/// [4] Magic "GSPK"
/// [4] Format version
/// [8] Reserved
/// [N] Packed asset payloads — manifest offsets are absolute stream positions that include this header.
/// </remarks>
[StructLayout(LayoutKind.Sequential, Size = 16)]
public struct PackFileHeader()
{
    public const uint MAGIC = 0x4B505347; // "GSPK" — little-endian byte order, matching GTEX/SHDR
    public const uint VERSION = 1;
    public const int SIZE = 16;

    public uint magic = MAGIC;
    public uint version = VERSION;
    public ulong reserved;

    /// <summary>
    /// Writes this header to the given stream at its current position.
    /// </summary>
    public readonly void WriteTo(Stream stream)
    {
        Span<byte> bytes = stackalloc byte[SIZE];
        MemoryMarshal.Write(bytes, in this);
        stream.Write(bytes);
    }

    /// <summary>
    /// Attempts to read a <see cref="PackFileHeader"/> from the given stream at its current position.
    /// </summary>
    /// <returns><c>true</c> when a full header was read; <c>false</c> at end-of-stream or on a short read.</returns>
    public static bool TryReadFrom(Stream stream, out PackFileHeader header)
    {
        Span<byte> bytes = stackalloc byte[SIZE];
        var totalRead = 0;
        while (totalRead < SIZE)
        {
            var read = stream.Read(bytes[totalRead..]);
            if (read == 0)
            {
                header = default;
                return false;
            }
            totalRead += read;
        }

        header = MemoryMarshal.Read<PackFileHeader>(bytes);
        return true;
    }
}

/// <summary>
/// Constants for the shared shader bytecode pool asset.
/// </summary>
public static class ShaderBytecodePoolConstants
{
    public const uint MAGIC = 0x31504253; // "SBP1"
    public static readonly Guid POOL_ASSET_ID = new("A1B2C3D4-E5F6-7890-1234-56789ABCDEF0");
    public const string POOL_ASSET_KEY = "__shader_bytecode_pool__";
}

/// <summary>
/// Runtime metadata for one variant of a pass in a baked shader.
/// </summary>
public sealed class ShaderCatalogPassVariant
{
    public string[] Keywords { get; init; } = Array.Empty<string>();
    public ulong[] BytecodeHashes { get; init; } = Array.Empty<ulong>();
}

/// <summary>
/// Runtime metadata for one pass in a baked shader.
/// </summary>
public sealed class ShaderCatalogPass
{
    public string Name { get; init; } = string.Empty;
    public PassSemantic Semantic { get; init; }
    public ShaderStageMask StageMask { get; init; }
    public uint EntryPointCount { get; init; }
    public ulong PassId { get; init; }
    public PipelineState LocalPipeline { get; init; }
    public uint ShadingModelId { get; init; }
    public ulong[] BytecodeHashes { get; init; } = Array.Empty<ulong>();
    public ShaderCatalogPassVariant[] Variants { get; init; } = Array.Empty<ShaderCatalogPassVariant>();
}

/// <summary>
/// Metadata required to register a shader before its bytecode is streamed.
/// </summary>
public sealed class ShaderCatalogEntry
{
    public Guid AssetId { get; init; }
    public ShaderType ShaderType { get; init; }
    public string Name { get; init; } = string.Empty;
    public ulong ShaderId { get; init; }
    public ulong FamilyId { get; init; }
    public ulong LayoutHash { get; init; }
    public uint PropertyBufferSize { get; init; }
    public ShaderCatalogPass[] Passes { get; init; } = Array.Empty<ShaderCatalogPass>();
}

/// <summary>
/// Constants for the contiguous uncompressed asset header blob emitted during packing.
/// </summary>
public static class HeaderPackConstants
{
    public const string FILE_NAME = "headers.bin";
}

public class Manifest
{
    public CompressionMethod CompressionMethod { get; init; } = CompressionMethod.LZ4;
    public string HeaderFileName { get; set; } = string.Empty;
    public Dictionary<string, AssetInfo> Assets { get; init; } = new();
    public List<ShaderCatalogEntry> Shaders { get; init; } = new();

    public void AddAsset(string assetName, AssetInfo location)
    {
        Assets[assetName] = location;
    }

    public async Task SaveToDiskAsync(string path, CancellationToken cancellationToken = default)
    {
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(this, SourceGenerationContext.Default.Manifest), cancellationToken).ConfigureAwait(false);
    }

    public static async Task<Manifest> LoadFromDiskAsync(string path, CancellationToken cancellationToken = default)
    {
        var json = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize(json, SourceGenerationContext.Default.Manifest) ?? throw new InvalidOperationException("Failed to deserialize manifest.");
    }
}