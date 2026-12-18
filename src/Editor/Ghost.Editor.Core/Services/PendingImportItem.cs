using Ghost.AssetForge.Core.Models;
using Ghost.Core;

namespace Ghost.Editor.Core.Services;

public enum ImportConflictAction : byte
{
    Overwrite = 0,
    Skip = 1,
    KeepBoth = 2,
}

/// <summary>
/// Editable item representing either an incoming drag-and-drop asset or an existing project asset
/// queued for batch import settings editing and baking.
/// </summary>
public sealed class PendingImportItem
{
    public required string SourcePath { get; init; }
    public required string TargetVirtualSubDir { get; init; }
    public required string TargetDirectory { get; init; }
    public string DisplayRelativePath { get; init; } = string.Empty;
    public required bool IsNewImport { get; init; }
    public bool IsAlreadyInAssets { get; init; }
    public required bool HasBaker { get; init; }
    public required bool AlreadyExists { get; init; }

    public string DisplayName => Path.GetFileName(SourcePath);
    public string Extension => Path.GetExtension(SourcePath);

    public ImportConflictAction ConflictAction { get; set; } = ImportConflictAction.Overwrite;
    public bool Included { get; set; } = true;
    public AssetMetadata? Metadata { get; set; }
    public string BaselineJson { get; set; } = string.Empty;
}

/// <summary>
/// Auto-detected or manually configured Occlusion/Roughness/Metallic channel packing job
/// executed during batch import before baking.
/// </summary>
public sealed class PendingOrmPackGroup
{
    public required string Stem { get; init; }
    public required string TargetDirectory { get; init; }
    public required string TargetVirtualSubDir { get; init; }
    public string? OcclusionPath { get; set; }
    public string? RoughnessPath { get; set; }
    public bool InvertRoughness { get; set; }
    public string? MetallicPath { get; set; }
    public string OutputFileName { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
    public bool SkipSourceFiles { get; set; } = true;
}
