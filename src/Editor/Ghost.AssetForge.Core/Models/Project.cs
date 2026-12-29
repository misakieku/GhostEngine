using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ghost.AssetForge.Core.Models;

public record Project
{
    public const string EXTENSION = ".ghostproj";

    public int SchemaVersion { get; init; } = 1;

    public string Name { get; init; } = "New Project";

    public string CsprojPath { get; init; } = string.Empty;

    public string RuntimeCsprojPath { get; init; } = string.Empty;

    public string EditorCsprojPath { get; init; } = string.Empty;

    public string LaunchProfileType { get; init; } = string.Empty;

    public string EngineVersion { get; init; } = "0.1.0";

    public string AudioBackend { get; init; } = "Miniaudio";

    public string TextureCompressor { get; init; } = "BCnEncoder";

    public string[] AssetDirectories { get; init; } = new[] { "Assets" };

    public string CacheDirectory { get; init; } = "obj/AssetCache";

    public string BuildDirectory { get; init; } = "bin/Assets";

    public string DefaultScene { get; init; } = string.Empty;

    public ProjectWindowSettings Window { get; init; } = new();

    public ProjectGraphicsSettings Graphics { get; init; } = new();

    public ProjectRuntimeSettings Runtime { get; init; } = new();

    /// <summary>
    /// Reflection-driven settings overrides keyed by settings type full name, then member name.
    /// Stores only non-default entries for render pipeline, streaming, physics, audio, animation, and custom settings.
    /// </summary>
    public Dictionary<string, Dictionary<string, JsonElement>> Settings { get; init; } = new(StringComparer.Ordinal);

    public BakeSettings BakeSettings { get; init; } = new BakeSettings();

    // Non-serialized runtime properties
    [JsonIgnore]
    public string RootPath { get; set; } = string.Empty;

    [JsonIgnore]
    public string ProjectFilePath { get; set; } = string.Empty;
}

public sealed record ProjectWindowSettings
{
    public string Title { get; init; } = string.Empty;
    public int Width { get; init; } = 1280;
    public int Height { get; init; } = 720;
}

public sealed record ProjectGraphicsSettings
{
    public uint FrameBufferCount { get; init; } = 2;

    /// <summary>
    /// Full type name of the active <c>IRenderPipelineSettings</c> implementation.
    /// Empty defaults to <c>Ghost.Engine.RenderPipeline.GhostRenderPipelineSettings</c>.
    /// </summary>
    public string RenderPipelineSettingsType { get; init; } = string.Empty;
}

public sealed record ProjectRuntimeSettings
{
    public int WorkerThreadCount { get; init; } = 0; // 0 = auto (ProcessorCount - 2)
    public int InitialWorldCapacity { get; init; } = 1024;
}
