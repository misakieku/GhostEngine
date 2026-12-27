using Ghost.Core.Graphics;
using System.Text.Json.Serialization;

namespace Ghost.AssetForge.Core.Bakers;

public enum CoordinateAxis
{
    PositiveX,
    PositiveY,
    PositiveZ,
    NegativeX,
    NegativeY,
    NegativeZ
}

public enum VertexDataSource
{
    Imported,
    Computed,
    ComputedIfMissing
}

public sealed class SocketAuthoringEntry
{
    public string Name { get; set; } = "Socket";
    public string BoneName { get; set; } = string.Empty;
    public float[] LocalPosition { get; set; } = new float[] { 0.0f, 0.0f, 0.0f };
    public float[] LocalRotationEulerDeg { get; set; } = new float[] { 0.0f, 0.0f, 0.0f };
    public float[] LocalScale { get; set; } = new float[] { 1.0f, 1.0f, 1.0f };
}

/// <summary>
/// Plain-JSON animation notify entry authored in a model's <c>.meta</c> file.
/// Supports both code-driven tags (<see cref="Name"/> + <see cref="UserData"/>) and optional data-driven payloads (<see cref="Socket"/>, <see cref="AssetGuid"/>, <see cref="Param0"/>).
/// </summary>
public sealed class ClipNotifyAuthoringEntry
{
    public string ClipName { get; set; } = string.Empty;
    public string Name { get; set; } = "Notify";
    public float Time { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public float Duration { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public uint UserData { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public float Param0 { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string Socket { get; set; } = string.Empty;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public Guid AssetGuid { get; set; } = Guid.Empty;
}

/// <summary>
/// Per-clip import override stored in <see cref="MeshBakeSettings"/> (<c>.meta</c>).
/// Leave <see cref="ClipName"/> empty to apply as the default for all clips in the model.
/// </summary>
public sealed class ClipImportSettingsEntry
{
    public string ClipName { get; set; } = string.Empty;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Looping { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string RootBoneName { get; set; } = string.Empty;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool EnableRootMotion { get; set; }
}

public class MeshBakeSettings : IBakeSettings
{
    public const int VERSION = 6;

    public int Version { get; set; } = VERSION;

    public CoordinateAxis ObjectUpAxis { get; set; } = CoordinateAxis.PositiveY;

    public CoordinateAxis ObjectForwardAxis { get; set; } = CoordinateAxis.NegativeZ;

    public CoordinateAxis ObjectRightAxis { get; set; } = CoordinateAxis.PositiveX;

    public float UnitMeterScale { get; set; } = 1.0f;

    public VertexDataSource NormalDataSource { get; set; } = VertexDataSource.ComputedIfMissing;

    public VertexDataSource TangentDataSource { get; set; } = VertexDataSource.ComputedIfMissing;

    public float SimplifyRatio { get; set; } = 0.5f;

    public float SimplifyThreshold { get; set; } = 0.85f;

    public int PartitionSize { get; set; } = 32;

    public float SimplifyErrorMergePrevious { get; set; } = 1.0f;

    public float SimplifyErrorFactorSloppy { get; set; } = 2.0f;

    public bool SimplifyPermissive { get; set; } = true;

    public bool SimplifyFallbackPermissive { get; set; } = false;

    public bool SimplifyFallbackSloppy { get; set; } = true;

    public bool OptimizeClusters { get; set; } = true;

    public bool FlipUVs { get; set; } = true;

    public float FallbackPercentage { get; set; } = 0.0f;

    public float FallbackRelativeError { get; set; } = 0.01f;

    public bool ExtractMaterials { get; set; } = false;

    public bool ExtractEmbeddedTextures { get; set; } = false;

    public PageCompressionMethod PageCompression { get; set; } = PageCompressionMethod.Zstd;

    public int PageCompressionQuality { get; set; } = 3;

    public int PositionQuantizationBits { get; set; } = 21;

    public Dictionary<string, Guid> MaterialSlotRemap { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public Guid ExternalSkeletonGuid { get; set; } = Guid.Empty;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string RetargetProfilePath { get; set; } = string.Empty;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public Guid RetargetProfileGuid { get; set; } = Guid.Empty;

    public bool BakeAnimations { get; set; } = true;

    public float AnimationSampleRate { get; set; } = 30.0f;

    public List<SocketAuthoringEntry> Sockets { get; set; } = new();

    public List<ClipNotifyAuthoringEntry> ClipNotifies { get; set; } = new();

    public List<ClipImportSettingsEntry> ClipSettings { get; set; } = new();
}
