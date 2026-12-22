using Ghost.Core;
using K4os.Compression.LZ4;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Utilities;
using System.Collections.Concurrent;
using System.IO.Compression;

namespace Ghost.Engine.Streaming;

public class RuntimeContentProvider : IContentProvider
{
    private readonly Manifest _manifest;
    private readonly Dictionary<Guid, AssetInfo> _guidToInfo;
    private readonly Dictionary<Guid, string> _guidToVirtualPath;
    private readonly ConcurrentDictionary<string, PackFileMapping> _packFiles;
    private readonly PackFileMapping? _headerFileMapping;
    private readonly string _packDirectory;
    private readonly RandomAccessPageReader _pageReader;

    public IReadOnlyList<ShaderCatalogEntry> ShaderCatalog => _manifest.Shaders;
    public IAsyncPageReader? PageReader => _pageReader;

    internal IReadOnlyDictionary<string, AssetInfo> Assets => _manifest.Assets;

    public RuntimeContentProvider(string manifestPath, long pageCacheBudgetBytes = RandomAccessPageReader.DEFAULT_CACHE_BUDGET_BYTES)
    {
        _pageReader = new RandomAccessPageReader(pageCacheBudgetBytes);
        _manifest = Manifest.LoadFromDiskAsync(manifestPath).GetAwaiter().GetResult();
        _guidToInfo = new Dictionary<Guid, AssetInfo>(_manifest.Assets.Count);
        _guidToVirtualPath = new Dictionary<Guid, string>(_manifest.Assets.Count);
        _packFiles = new ConcurrentDictionary<string, PackFileMapping>(StringComparer.Ordinal);
        _packDirectory = Path.GetDirectoryName(manifestPath) ?? string.Empty;

        foreach (var (path, location) in _manifest.Assets)
        {
            _guidToInfo[location.AssetId] = location;
            _guidToVirtualPath[location.AssetId] = path;
        }

        if (!string.IsNullOrEmpty(_manifest.HeaderFileName))
        {
            var headerPath = ResolvePackPath(_manifest.HeaderFileName);
            if (File.Exists(headerPath))
            {
                _headerFileMapping = new PackFileMapping(headerPath, validateHeader: false);
            }
            else
            {
                Logger.Warning($"Header pack file '{headerPath}' referenced by manifest was not found.");
            }
        }
    }

    public Guid VirtualPathToGuid(string path)
    {
        return _manifest.Assets.GetValueOrDefault(path).AssetId;
    }

    public string VirtualPathFromGuid(Guid guid)
    {
        return _guidToVirtualPath[guid];
    }

    public AssetType GetAssetType(Guid guid)
    {
        return _guidToInfo.GetValueOrDefault(guid).AssetType;
    }

    public ReadOnlySpan<byte> GetAssetHeader(Guid guid)
    {
        if (_headerFileMapping == null || !_guidToInfo.TryGetValue(guid, out var info) || info.HeaderSize == 0)
        {
            return ReadOnlySpan<byte>.Empty;
        }

        return _headerFileMapping.GetSpan(info.HeaderOffset, (int)info.HeaderSize);
    }

    public Guid[] GetDependencies(Guid guid)
    {
        return _guidToInfo.TryGetValue(guid, out var info) && info.Dependencies != null ? info.Dependencies : Array.Empty<Guid>();
    }

    public bool HasAsset(Guid guid)
    {
        return _guidToInfo.ContainsKey(guid);
    }

    public unsafe Result<AssetPayload> OpenReadAsync(Guid guid, CancellationToken token = default)
    {
        if (!_guidToInfo.TryGetValue(guid, out var info))
        {
            return Result.Failure($"Asset with GUID {guid} not found in the manifest.");
        }

        var packPath = ResolvePackPath(info.PackFileName);
        var pack = GetOrOpenPackFile(packPath);
        if (pack is null)
        {
            return Result.Failure($"Pack file '{info.PackFileName}' could not be opened or mapped.");
        }

        if (info.Size <= 0)
        {
            return Result.Failure($"Asset with GUID {guid} has an invalid size ({info.Size}) in the manifest.");
        }

        var compression = info.Compression;
        switch (compression)
        {
            case CompressionMethod.None:
                return AssetPayload.FromMappedMemory(pack.GetPointer(info.Offset), info.Size, _pageReader.RegisterFile(packPath), info.Offset);

            case CompressionMethod.LZ4:
            {
                var uncompressedSize = info.UncompressedSize > 0 ? info.UncompressedSize : info.Size;
                var alignedSize = MemoryUtility.AlignUp((nuint)uncompressedSize, 16);
                var memoryBlock = new MemoryBlock(alignedSize, 16, AllocationHandle.Persistent);
                var srcPtr = pack.GetPointer(info.Offset);
                var dstPtr = (byte*)memoryBlock.GetUnsafePtr();

                var decodedBytes = LZ4Codec.Decode(srcPtr, (int)info.Size, dstPtr, (int)uncompressedSize);
                if (decodedBytes < 0)
                {
                    memoryBlock.Dispose();
                    return Result.Failure($"Failed to decompress LZ4 payload for asset {guid}.");
                }

                return AssetPayload.FromAllocatedMemory(memoryBlock, decodedBytes);
            }

            case CompressionMethod.Zstd:
            {
                var uncompressedSize = info.UncompressedSize > 0 ? info.UncompressedSize : info.Size;
                var alignedSize = MemoryUtility.AlignUp((nuint)uncompressedSize, 16);
                var memoryBlock = new MemoryBlock(alignedSize, 16, AllocationHandle.Persistent);
                var srcSpan = pack.GetSpan(info.Offset, (int)info.Size);
                var dstSpan = new Span<byte>(memoryBlock.GetUnsafePtr(), (int)uncompressedSize);

                if (!ZstandardDecoder.TryDecompress(srcSpan, dstSpan, out var bytesWritten))
                {
                    memoryBlock.Dispose();
                    return Result.Failure($"Failed to decompress Zstd payload for asset {guid}.");
                }

                return AssetPayload.FromAllocatedMemory(memoryBlock, bytesWritten);
            }

            default:
                return Result.Failure($"Unsupported compression method: {compression}");
        }
    }

    private string ResolvePackPath(string packFileName)
    {
        return Path.IsPathRooted(packFileName)
            ? packFileName
            : Path.Combine(_packDirectory, packFileName);
    }

    private PackFileMapping? GetOrOpenPackFile(string packPath)
    {
        try
        {
            return _packFiles.GetOrAdd(packPath, static path => new PackFileMapping(path));
        }
        catch (Exception ex)
        {
            Logger.Error($"Failed to open or map pack file '{packPath}': {ex.Message}");
            return null;
        }
    }

    public void Dispose()
    {
        _headerFileMapping?.Dispose();

        foreach (var packFile in _packFiles.Values)
        {
            packFile?.Dispose();
        }

        _packFiles.Clear();
        _pageReader.Dispose();
        GC.SuppressFinalize(this);
    }
}
