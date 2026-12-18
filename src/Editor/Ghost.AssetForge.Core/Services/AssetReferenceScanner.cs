namespace Ghost.AssetForge.Core.Services;

/// <summary>
/// Scans project documents and manifests for references to asset GUIDs prior to deletion.
/// </summary>
public static class AssetReferenceScanner
{
    private static readonly HashSet<string> s_scannableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".gscene", ".gmat", ".meta",
    };

    public static List<string> FindReferencingFiles(ProjectService projectService, IReadOnlyCollection<Guid> targetGuids, IReadOnlyCollection<string>? excludedSourcePaths = null)
    {
        var results = new List<string>();
        if (targetGuids.Count == 0)
        {
            return results;
        }

        var tokens = new string[targetGuids.Count];
        var idx = 0;
        foreach (var guid in targetGuids)
        {
            if (guid != Guid.Empty)
            {
                tokens[idx++] = guid.ToString("D");
            }
        }

        if (idx == 0)
        {
            return results;
        }

        var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (excludedSourcePaths != null)
        {
            foreach (var p in excludedSourcePaths)
            {
                if (!string.IsNullOrWhiteSpace(p))
                {
                    excluded.Add(Path.GetFullPath(p));
                }
            }
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var assetDirs = projectService.AssetDirectories;
        for (var d = 0; d < assetDirs.Count; d++)
        {
            var dir = assetDirs[d];
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                var full = Path.GetFullPath(file);
                if (excluded.Contains(full))
                {
                    continue;
                }

                var ext = Path.GetExtension(full);
                if (!s_scannableExtensions.Contains(ext))
                {
                    continue;
                }

                // Ignore the sidecar .meta of a deleted asset itself.
                if (string.Equals(ext, ".meta", StringComparison.OrdinalIgnoreCase) && excluded.Contains(full[..^5]))
                {
                    continue;
                }

                if (FileContainsAnyGuidToken(full, tokens, idx))
                {
                    var rel = Path.GetRelativePath(dir, full).Replace('\\', '/');
                    if (seen.Add(rel))
                    {
                        results.Add(rel);
                    }
                }
            }
        }

        results.Sort(StringComparer.OrdinalIgnoreCase);
        return results;
    }

    private static bool FileContainsAnyGuidToken(string filePath, string[] tokens, int tokenCount)
    {
        try
        {
            var text = File.ReadAllText(filePath);
            for (var i = 0; i < tokenCount; i++)
            {
                if (text.Contains(tokens[i], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        catch
        {
        }

        return false;
    }
}
