using Ghost.AssetForge.Core.Bakers;
using Ghost.AssetForge.Core.Models;

namespace Ghost.AssetForge.Core.Services;

public enum TextureImportPreset : byte
{
    DefaultSrgb = 0,
    NormalMap = 1,
    LinearMask = 2,
    SingleChannelLinear = 3,
    OrmPacked = 4,
    CubeMap = 5,
}

/// <summary>
/// Stateless preset definitions and filename-suffix heuristics for texture import settings.
/// </summary>
public static class ImportPresetDetector
{
    private static readonly char[] s_tokenSeparators = ['_', '-', '.', ' '];

    private static readonly HashSet<string> s_normalTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "n", "nrm", "norm", "normal", "normals", "normalmap", "normalgl", "normaldx", "bump", "ddn",
    };

    private static readonly HashSet<string> s_ormTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "orm", "arm", "mro", "rma",
    };

    private static readonly HashSet<string> s_singleChannelLinearTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "ao", "occ", "occlusion", "ambientocclusion",
        "r", "rough", "roughness",
        "g", "gloss", "glossiness",
        "m", "metal", "metallic", "metalness",
        "spec", "specular", "height", "disp", "displacement", "opacity", "alpha",
    };

    private static readonly HashSet<string> s_linearMaskTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "mask", "masks", "detail", "id",
    };

    private static readonly HashSet<string> s_cubeTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "cube", "cubemap", "skybox", "hdri", "env",
    };

    public static string GetPresetDisplayName(TextureImportPreset preset)
    {
        return preset switch
        {
            TextureImportPreset.DefaultSrgb => "Default (sRGB)",
            TextureImportPreset.NormalMap => "Normal Map",
            TextureImportPreset.LinearMask => "Linear Mask (Non-sRGB)",
            TextureImportPreset.SingleChannelLinear => "Single Channel (Linear)",
            TextureImportPreset.OrmPacked => "ORM Packed (Linear)",
            TextureImportPreset.CubeMap => "Cubemap",
            _ => preset.ToString(),
        };
    }

    public static bool TryDetectTexturePreset(string filePath, out TextureImportPreset preset)
    {
        preset = TextureImportPreset.DefaultSrgb;
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return false;
        }

        var ext = Path.GetExtension(filePath);
        var stem = Path.GetFileNameWithoutExtension(filePath);
        var tokens = stem.Split(s_tokenSeparators, StringSplitOptions.RemoveEmptyEntries);

        for (var i = tokens.Length - 1; i >= 0; i--)
        {
            var token = tokens[i];
            if (s_normalTokens.Contains(token))
            {
                preset = TextureImportPreset.NormalMap;
                return true;
            }

            if (s_ormTokens.Contains(token))
            {
                preset = TextureImportPreset.OrmPacked;
                return true;
            }

            if (s_singleChannelLinearTokens.Contains(token))
            {
                preset = TextureImportPreset.SingleChannelLinear;
                return true;
            }

            if (s_linearMaskTokens.Contains(token))
            {
                preset = TextureImportPreset.LinearMask;
                return true;
            }

            if (s_cubeTokens.Contains(token))
            {
                preset = TextureImportPreset.CubeMap;
                return true;
            }

            // Only inspect up to the last two tokens so prefixes like "normal_brick_albedo" do not misclassify.
            if (tokens.Length - i >= 2)
            {
                break;
            }
        }

        if (string.Equals(ext, ".hdr", StringComparison.OrdinalIgnoreCase) || string.Equals(ext, ".exr", StringComparison.OrdinalIgnoreCase))
        {
            preset = TextureImportPreset.LinearMask;
            return true;
        }

        return false;
    }

    public static bool ApplyPreset(IBakeSettings? settings, TextureImportPreset preset)
    {
        if (settings is not TextureBakeSettings tex)
        {
            return false;
        }

        switch (preset)
        {
            case TextureImportPreset.DefaultSrgb:
                tex.Basic.TextureType = TextureType.Default;
                tex.Basic.TextureShape = TextureShape.Texture2D;
                tex.Basic.IsSRGB = true;
                return true;

            case TextureImportPreset.NormalMap:
                tex.Basic.TextureType = TextureType.Normal;
                tex.Basic.TextureShape = TextureShape.Texture2D;
                tex.Basic.IsSRGB = false;
                return true;

            case TextureImportPreset.LinearMask:
            case TextureImportPreset.OrmPacked:
                tex.Basic.TextureType = TextureType.Default;
                tex.Basic.TextureShape = TextureShape.Texture2D;
                tex.Basic.IsSRGB = false;
                return true;

            case TextureImportPreset.SingleChannelLinear:
                tex.Basic.TextureType = TextureType.SingleChannel;
                tex.Basic.TextureShape = TextureShape.Texture2D;
                tex.Basic.IsSRGB = false;
                return true;

            case TextureImportPreset.CubeMap:
                tex.Basic.TextureType = TextureType.Default;
                tex.Basic.TextureShape = TextureShape.TextureCube;
                tex.Basic.IsSRGB = false;
                return true;

            default:
                return false;
        }
    }

    public static IBakeSettings? CreateDefaultSettings(string filePath, BakerRegistry registry, bool applyNamingRules = true)
    {
        var ext = Path.GetExtension(filePath);
        var settings = registry.CreateDefaultSettings(ext);
        if (settings == null)
        {
            return null;
        }

        if (applyNamingRules && settings is TextureBakeSettings && TryDetectTexturePreset(filePath, out var preset))
        {
            ApplyPreset(settings, preset);
        }

        return settings;
    }

    public static string GetSettingsBadge(IBakeSettings? settings)
    {
        if (settings is TextureBakeSettings tex)
        {
            if (tex.Basic.TextureShape == TextureShape.TextureCube)
            {
                return "Cube";
            }

            return tex.Basic.TextureType switch
            {
                TextureType.Normal => "Normal",
                TextureType.SingleChannel => "1-Ch",
                _ => tex.Basic.IsSRGB ? "sRGB" : "Linear",
            };
        }

        if (settings is MeshBakeSettings)
        {
            return "Mesh";
        }

        if (settings is MaterialBakeSettings)
        {
            return "Mat";
        }

        return string.Empty;
    }
}
