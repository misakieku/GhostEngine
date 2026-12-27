using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ghost.AssetForge.Core.Models;

public enum BlendSpaceDimension
{
    OneD = 1,
    TwoD = 2,
}

public sealed class BlendSpaceSampleEntry
{
    public Guid ClipGuid { get; set; } = Guid.Empty;
    public string ClipName { get; set; } = string.Empty;
    public float X { get; set; }
    public float Y { get; set; }
    public float RateScale { get; set; } = 1.0f;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public float SyncPhaseOffset { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(BlendSpaceDocument))]
internal partial class BlendSpaceDocumentJsonContext : JsonSerializerContext
{
}

/// <summary>
/// File-backed authoring document (<c>.gblend</c>) for 1D and 2D phase-synchronized animation blend spaces.
/// Plain human-readable JSON editable directly in text editors, scripts, or Ghost.Studio.
/// </summary>
public sealed class BlendSpaceDocument
{
    public const string EXTENSION = ".gblend";
    public const int CURRENT_VERSION = 1;

    public int Version { get; set; } = CURRENT_VERSION;
    public string Name { get; set; } = "New BlendSpace";
    public BlendSpaceDimension Dimension { get; set; } = BlendSpaceDimension.OneD;
    public string ParameterXName { get; set; } = "Speed";
    public string ParameterYName { get; set; } = "Direction";
    public float MinX { get; set; } = 0.0f;
    public float MaxX { get; set; } = 1.0f;
    public float MinY { get; set; } = -1.0f;
    public float MaxY { get; set; } = 1.0f;
    public List<BlendSpaceSampleEntry> Samples { get; set; } = new();

    public string ToJson() => JsonSerializer.Serialize(this, BlendSpaceDocumentJsonContext.Default.BlendSpaceDocument);

    public static BlendSpaceDocument? FromJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }
        return JsonSerializer.Deserialize(json, BlendSpaceDocumentJsonContext.Default.BlendSpaceDocument);
    }
}
