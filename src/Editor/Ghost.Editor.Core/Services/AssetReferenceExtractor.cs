using Ghost.AssetForge.Core.Bakers;
using Ghost.AssetForge.Core.Models;

namespace Ghost.Editor.Core.Services;

/// <summary>
/// Extracts referenced asset GUIDs from project assets (<c>.gmat</c>, <c>.gscene</c>, <c>.meta</c>, and <c>.sub.json</c>)
/// without requiring a full project-wide scan at deletion time.
/// </summary>
public static class AssetReferenceExtractor
{
    public static List<Guid> ExtractReferencedGuids(string sourcePath, AssetMetadata? metadata, SubAssetManifest? subManifest, Guid selfGuid)
    {
        var refs = new HashSet<Guid>();

        if (subManifest != null)
        {
            for (var i = 0; i < subManifest.Dependencies.Count; i++)
            {
                AddIfValid(subManifest.Dependencies[i]);
            }

            for (var s = 0; s < subManifest.SubAssets.Count; s++)
            {
                var subDeps = subManifest.SubAssets[s].Dependencies;
                if (subDeps == null)
                {
                    continue;
                }

                for (var d = 0; d < subDeps.Count; d++)
                {
                    AddIfValid(subDeps[d]);
                }
            }
        }

        if (metadata?.Settings is MeshBakeSettings meshSettings && meshSettings.MaterialSlotRemap.Count > 0)
        {
            foreach (var mappedGuid in meshSettings.MaterialSlotRemap.Values)
            {
                AddIfValid(mappedGuid);
            }
        }

        var ext = Path.GetExtension(sourcePath);
        if ((string.Equals(ext, MaterialAssetDocumentExtension, StringComparison.OrdinalIgnoreCase)
            || string.Equals(ext, SceneAssetDocument.EXTENSION, StringComparison.OrdinalIgnoreCase))
            && File.Exists(sourcePath))
        {
            try
            {
                var text = File.ReadAllText(sourcePath);
                ExtractGuidsFromText(text.AsSpan(), selfGuid, refs);
            }
            catch
            {
            }
        }

        if (refs.Count == 0)
        {
            return new List<Guid>();
        }

        var result = new List<Guid>(refs.Count);
        foreach (var g in refs)
        {
            result.Add(g);
        }

        return result;

        void AddIfValid(Guid g)
        {
            if (g != Guid.Empty && g != selfGuid)
            {
                refs.Add(g);
            }
        }
    }

    private const string MaterialAssetDocumentExtension = ".gmat";

    private static void ExtractGuidsFromText(ReadOnlySpan<char> text, Guid selfGuid, HashSet<Guid> destination)
    {
        // Standard "D" format GUID length is 36: 8-4-4-4-12.
        const int guidLen = 36;
        if (text.Length < guidLen)
        {
            return;
        }

        for (var i = 0; i <= text.Length - guidLen; i++)
        {
            if (text[i + 8] != '-' || text[i + 13] != '-' || text[i + 18] != '-' || text[i + 23] != '-')
            {
                continue;
            }

            if (Guid.TryParseExact(text.Slice(i, guidLen), "D", out var parsed) && parsed != Guid.Empty && parsed != selfGuid)
            {
                destination.Add(parsed);
                i += guidLen - 1;
            }
        }
    }
}
