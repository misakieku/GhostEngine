using Ghost.Core.Graphics;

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
    public float[] LocalPosition { get; set; } = [0.0f, 0.0f, 0.0f];
    public float[] LocalRotationEulerDeg { get; set; } = [0.0f, 0.0f, 0.0f];
    public float[] LocalScale { get; set; } = [1.0f, 1.0f, 1.0f];
}

public sealed class ClipNotifyAuthoringEntry
{
    public string ClipName { get; set; } = string.Empty;
    public string Name { get; set; } = "Notify";
    public float Time { get; set; }
    public float Duration { get; set; }
    public uint UserData { get; set; }
}

public class MeshBakeSettings : IBakeSettings
{
    public const int VERSION = 5;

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

    public bool BakeAnimations { get; set; } = true;

    public float AnimationSampleRate { get; set; } = 30.0f;

    public bool TightenSkinnedBounds { get; set; } = false;

    public List<SocketAuthoringEntry> Sockets { get; set; } = new();

    public List<ClipNotifyAuthoringEntry> ClipNotifies { get; set; } = new();
}
