using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ghost.AssetForge.Core.Models;

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(MaterialAssetDocument))]
[JsonSerializable(typeof(RTAlphaMaskDocument))]
[JsonSerializable(typeof(float))]
[JsonSerializable(typeof(float[]))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(uint))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(string))]
public partial class MaterialAssetDocumentContext : JsonSerializerContext
{
}

public sealed class RTAlphaMaskDocument
{
    public Guid Texture { get; set; } = Guid.Empty;
    public int Channel { get; set; } = 3;
    public float Cutoff { get; set; } = 0.5f;
    public float[]? UvScaleOffset { get; set; }
    public bool PointSample { get; set; }
    public bool Invert { get; set; }
    public bool Clamp { get; set; }
}

public sealed class MaterialAssetDocument
{
    public const int CURRENT_VERSION = 1;

    public int Version { get; set; } = CURRENT_VERSION;
    public Guid Shader { get; set; } = Guid.Empty;

    public Dictionary<string, JsonElement> Properties { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, Guid> Textures { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public RTAlphaMaskDocument? RayTracingAlphaMask { get; set; }
}
