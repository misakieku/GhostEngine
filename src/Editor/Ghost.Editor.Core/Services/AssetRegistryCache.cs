using Ghost.Core;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ghost.Editor.Core.Services;

public sealed class CachedSubAssetRecord
{
    public string SubPath { get; set; } = string.Empty;
    public AssetType Type { get; set; }
    public Guid DerivedGuid { get; set; }
}

public sealed class CachedAssetRecord
{
    public string FullSourcePath { get; set; } = string.Empty;
    public string VirtualPath { get; set; } = string.Empty;
    public string Extension { get; set; } = string.Empty;
    public AssetType AssetType { get; set; }
    public Guid Guid { get; set; }
    public long SourceLastWriteTicks { get; set; }
    public long MetaLastWriteTicks { get; set; }
    public long SubJsonLastWriteTicks { get; set; }
    public List<CachedSubAssetRecord> SubAssets { get; set; } = new();
    public List<Guid> ReferencedGuids { get; set; } = new();
}

public sealed class AssetRegistryCacheData
{
    public const int CURRENT_VERSION = 1;

    public int Version { get; set; } = CURRENT_VERSION;
    public List<CachedAssetRecord> Records { get; set; } = new();
}

/// <summary>
/// Persistent timestamp-validated snapshot of <see cref="EditorAssetCatalog"/> stored under the project cache directory.
/// </summary>
public static class AssetRegistryCache
{
    private const string CACHE_FILE_NAME = "AssetRegistry.cache.json";

    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string GetCacheFilePath(string cacheDirectory)
    {
        return Path.Combine(cacheDirectory, CACHE_FILE_NAME);
    }

    public static AssetRegistryCacheData? TryLoad(string cacheDirectory)
    {
        if (string.IsNullOrWhiteSpace(cacheDirectory))
        {
            return null;
        }

        var filePath = GetCacheFilePath(cacheDirectory);
        if (!File.Exists(filePath))
        {
            return null;
        }

        try
        {
            var json = File.ReadAllText(filePath);
            var data = JsonSerializer.Deserialize<AssetRegistryCacheData>(json, s_jsonOptions);
            if (data == null || data.Version != AssetRegistryCacheData.CURRENT_VERSION)
            {
                return null;
            }

            return data;
        }
        catch
        {
            return null;
        }
    }

    public static void Save(string cacheDirectory, AssetRegistryCacheData data)
    {
        if (string.IsNullOrWhiteSpace(cacheDirectory))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(cacheDirectory);
            var filePath = GetCacheFilePath(cacheDirectory);
            var tempPath = filePath + ".tmp";
            var json = JsonSerializer.Serialize(data, s_jsonOptions);
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, filePath, overwrite: true);
        }
        catch (Exception ex)
        {
            Logger.Warning($"Failed to persist AssetRegistry cache: {ex.Message}");
        }
    }
}
