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
    public float SyncPhaseOffset { get; set; }
}

/// <summary>
/// File-backed authoring document (<c>.gblend</c>) for 1D and 2D phase-synchronized animation blend spaces.
/// </summary>
public sealed class BlendSpaceDocument
{
    public const string EXTENSION = ".gblend";
    public const int CURRENT_VERSION = 1;

    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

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

    public string ToJson() => JsonSerializer.Serialize(this, s_jsonOptions);

    public static BlendSpaceDocument? FromJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }
        return JsonSerializer.Deserialize<BlendSpaceDocument>(json, s_jsonOptions);
    }
}
