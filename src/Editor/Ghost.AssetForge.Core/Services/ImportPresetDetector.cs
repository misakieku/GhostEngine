using Ghost.AssetForge.Core.Bakers;
using Ghost.Core;

namespace Ghost.AssetForge.Core.Services;

public enum TextureImportPreset : byte
{
    DefaultSrgb = 0,
    NormalMap = 1,
    NormalMapOpenGL = 2,
    LinearMask = 3,
    SingleChannelLinear = 4,
    OrmPacked = 5,
    CubeMap = 6,
}

public enum AudioImportPreset : byte
{
    SfxShort = 0,
    SfxCompressed = 1,
    UiSfx = 2,
    MusicStream = 3,
    AmbienceStream = 4,
    VoiceStream = 5,
}

/// <summary>
/// Stateless preset definitions and filename-suffix heuristics for texture import settings.
/// </summary>
public static class ImportPresetDetector
{
    private static readonly char[] s_tokenSeparators = ['_', '-', '.', ' '];

    private static readonly HashSet<string> s_normalTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "n", "nrm", "norm", "normal", "normals", "normalmap", "normalgl", "normaldx", "normgl", "normdx", "bump", "ddn",
    };

    private static readonly HashSet<string> s_normalGlTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "normalgl", "normgl",
    };

    private static readonly HashSet<string> s_glSuffixTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "gl", "ogl", "opengl",
    };

    private static readonly HashSet<string> s_dxSuffixTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "dx", "directx",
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

    private static readonly HashSet<string> s_audioStreamTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "music", "bgm", "soundtrack", "amb", "ambience", "ambient", "vo", "voice", "dialog", "dialogue", "narration",
    };

    private static readonly HashSet<string> s_audioUiTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "ui", "hud", "menu", "button", "click", "hover",
    };

    private const long AUTO_STREAM_FILE_SIZE_THRESHOLD_BYTES = 1024L * 1024L;

    public static string GetPresetDisplayName(TextureImportPreset preset)
    {
        return preset switch
        {
            TextureImportPreset.DefaultSrgb => "Default (sRGB)",
            TextureImportPreset.NormalMap => "Normal Map (DirectX)",
            TextureImportPreset.NormalMapOpenGL => "Normal Map (OpenGL -> Flip G)",
            TextureImportPreset.LinearMask => "Linear Mask (Non-sRGB)",
            TextureImportPreset.SingleChannelLinear => "Single Channel (Linear)",
            TextureImportPreset.OrmPacked => "ORM Packed (Linear)",
            TextureImportPreset.CubeMap => "Cubemap",
            _ => preset.ToString(),
        };
    }

    public static string GetAudioPresetDisplayName(AudioImportPreset preset)
    {
        return preset switch
        {
            AudioImportPreset.SfxShort => "SFX (Short / Sample in RAM)",
            AudioImportPreset.SfxCompressed => "SFX (Medium / Compressed in RAM)",
            AudioImportPreset.UiSfx => "UI Sound (Sample in RAM)",
            AudioImportPreset.MusicStream => "Music (Streaming)",
            AudioImportPreset.AmbienceStream => "Ambience (Streaming)",
            AudioImportPreset.VoiceStream => "Voice / Dialogue (Streaming)",
            _ => preset.ToString(),
        };
    }

    public static bool ApplyAudioPreset(IBakeSettings? settings, AudioImportPreset preset)
    {
        if (settings is not AudioBakeSettings audio)
        {
            return false;
        }

        switch (preset)
        {
            case AudioImportPreset.SfxShort:
                audio.LoadMode = AudioLoadMode.Sample;
                audio.DefaultBus = AudioBus.SFX;
                return true;

            case AudioImportPreset.SfxCompressed:
                audio.LoadMode = AudioLoadMode.CompressedSample;
                audio.DefaultBus = AudioBus.SFX;
                return true;

            case AudioImportPreset.UiSfx:
                audio.LoadMode = AudioLoadMode.Sample;
                audio.DefaultBus = AudioBus.UI;
                return true;

            case AudioImportPreset.MusicStream:
                audio.LoadMode = AudioLoadMode.Stream;
                audio.DefaultBus = AudioBus.Music;
                return true;

            case AudioImportPreset.AmbienceStream:
                audio.LoadMode = AudioLoadMode.Stream;
                audio.DefaultBus = AudioBus.Ambience;
                return true;

            case AudioImportPreset.VoiceStream:
                audio.LoadMode = AudioLoadMode.Stream;
                audio.DefaultBus = AudioBus.Voice;
                return true;

            default:
                return false;
        }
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
            if (s_normalGlTokens.Contains(token))
            {
                preset = TextureImportPreset.NormalMapOpenGL;
                return true;
            }

            if (s_glSuffixTokens.Contains(token) && i > 0 && s_normalTokens.Contains(tokens[i - 1]))
            {
                preset = TextureImportPreset.NormalMapOpenGL;
                return true;
            }

            if (s_dxSuffixTokens.Contains(token) && i > 0 && s_normalTokens.Contains(tokens[i - 1]))
            {
                preset = TextureImportPreset.NormalMap;
                return true;
            }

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
                tex.Basic.NormalFormat = NormalMapFormat.DirectX;
                tex.Basic.IsSRGB = false;
                return true;

            case TextureImportPreset.NormalMapOpenGL:
                tex.Basic.TextureType = TextureType.Normal;
                tex.Basic.TextureShape = TextureShape.Texture2D;
                tex.Basic.NormalFormat = NormalMapFormat.OpenGL;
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
        else if (applyNamingRules && settings is AudioBakeSettings audio)
        {
            ApplyAudioHeuristics(filePath, audio);
        }

        return settings;
    }

    public static void ApplyAudioHeuristics(string filePath, AudioBakeSettings settings)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        var normalized = filePath.Replace('\\', '/');
        var stem = Path.GetFileNameWithoutExtension(filePath);
        var pathParts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var stemTokens = stem.Split(s_tokenSeparators, StringSplitOptions.RemoveEmptyEntries);

        var streamHint = false;
        var uiHint = false;
        var musicHint = false;
        var ambienceHint = false;
        var voiceHint = false;

        foreach (var part in pathParts.Concat(stemTokens))
        {
            if (s_audioStreamTokens.Contains(part))
            {
                streamHint = true;
                if (part.Equals("music", StringComparison.OrdinalIgnoreCase) || part.Equals("bgm", StringComparison.OrdinalIgnoreCase) || part.Equals("soundtrack", StringComparison.OrdinalIgnoreCase))
                {
                    musicHint = true;
                }
                else if (part.Equals("amb", StringComparison.OrdinalIgnoreCase) || part.Equals("ambience", StringComparison.OrdinalIgnoreCase) || part.Equals("ambient", StringComparison.OrdinalIgnoreCase))
                {
                    ambienceHint = true;
                }
                else
                {
                    voiceHint = true;
                }
            }
            else if (s_audioUiTokens.Contains(part))
            {
                uiHint = true;
            }
        }

        var isLargeFile = false;
        try
        {
            if (File.Exists(filePath))
            {
                isLargeFile = new FileInfo(filePath).Length >= AUTO_STREAM_FILE_SIZE_THRESHOLD_BYTES;
            }
        }
        catch
        {
            // Leave file-size heuristic unset when source file is inaccessible.
        }

        settings.LoadMode = streamHint || isLargeFile ? AudioLoadMode.Stream : AudioLoadMode.Sample;
        if (musicHint)
        {
            settings.DefaultBus = AudioBus.Music;
        }
        else if (ambienceHint)
        {
            settings.DefaultBus = AudioBus.Ambience;
        }
        else if (voiceHint)
        {
            settings.DefaultBus = AudioBus.Voice;
        }
        else if (uiHint)
        {
            settings.DefaultBus = AudioBus.UI;
        }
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
                TextureType.Normal => tex.Basic.NormalFormat == NormalMapFormat.OpenGL ? "Normal (GL)" : "Normal",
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

        if (settings is AudioBakeSettings audio)
        {
            return audio.LoadMode switch
            {
                AudioLoadMode.Stream => "Stream",
                AudioLoadMode.CompressedSample => "Comp",
                _ => "Sample",
            };
        }

        return string.Empty;
    }
}
