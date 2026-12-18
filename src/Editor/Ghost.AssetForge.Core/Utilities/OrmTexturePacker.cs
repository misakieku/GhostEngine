using Ghost.Core;
using Ghost.StbI;
using System.Runtime.InteropServices;
using System.Text;

namespace Ghost.AssetForge.Core.Utilities;

public readonly record struct OrmChannelInput(string? FilePath, byte[]? MemoryBytes = null, int SourceChannel = 0, bool Invert = false, byte DefaultValue = 255)
{
    public bool HasSource => !string.IsNullOrWhiteSpace(FilePath) || (MemoryBytes != null && MemoryBytes.Length > 0);
}

public readonly record struct OrmPackRequest(OrmChannelInput Occlusion, OrmChannelInput Roughness, OrmChannelInput Metallic, string OutputFilePath);

public readonly record struct DetectedOrmGroup(string Stem, string? OcclusionPath, string? RoughnessPath, bool InvertRoughness, string? MetallicPath, string OutputFileName);

/// <summary>
/// Packs separate Occlusion (R), Roughness (G), and Metallic (B) textures into a single linear PNG matching <c>StandardLit.gshdr</c>.
/// </summary>
public static unsafe class OrmTexturePacker
{
    private readonly struct DecodedImage
    {
        public readonly byte* Pixels;
        public readonly int Width;
        public readonly int Height;

        public DecodedImage(byte* pixels, int width, int height)
        {
            Pixels = pixels;
            Width = width;
            Height = height;
        }
    }

    private static readonly HashSet<string> s_imageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".tga", ".bmp",
    };

    private static readonly string[] s_aoSuffixes = ["_ambientocclusion", "_occlusion", "_occ", "_ao"];
    private static readonly string[] s_roughSuffixes = ["_roughness", "_rough", "_r"];
    private static readonly string[] s_glossSuffixes = ["_glossiness", "_gloss", "_g"];
    private static readonly string[] s_metalSuffixes = ["_metalness", "_metallic", "_metal", "_m"];

    public static Result<string> PackToPngFile(OrmPackRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.OutputFilePath))
        {
            return Result.Failure("ORM output path cannot be empty.");
        }

        if (!request.Occlusion.HasSource && !request.Roughness.HasSource && !request.Metallic.HasSource)
        {
            return Result.Failure("At least one source texture must be provided to pack an ORM texture.");
        }

        DecodedImage? aoImg = null;
        DecodedImage? roughImg = null;
        DecodedImage? metalImg = null;

        try
        {
            if (request.Occlusion.HasSource)
            {
                var res = DecodeImage(request.Occlusion);
                if (res.IsFailure)
                {
                    return Result.Failure(res.Message);
                }

                aoImg = res.Value;
            }

            if (request.Roughness.HasSource)
            {
                var res = DecodeImage(request.Roughness);
                if (res.IsFailure)
                {
                    return Result.Failure(res.Message);
                }

                roughImg = res.Value;
            }

            if (request.Metallic.HasSource)
            {
                var res = DecodeImage(request.Metallic);
                if (res.IsFailure)
                {
                    return Result.Failure(res.Message);
                }

                metalImg = res.Value;
            }

            var targetWidth = Math.Max(aoImg?.Width ?? 0, Math.Max(roughImg?.Width ?? 0, metalImg?.Width ?? 0));
            var targetHeight = Math.Max(aoImg?.Height ?? 0, Math.Max(roughImg?.Height ?? 0, metalImg?.Height ?? 0));
            if (targetWidth <= 0 || targetHeight <= 0)
            {
                return Result.Failure("Decoded ORM input textures have invalid dimensions.");
            }

            var outDir = Path.GetDirectoryName(request.OutputFilePath);
            if (!string.IsNullOrEmpty(outDir))
            {
                Directory.CreateDirectory(outDir);
            }

            const int components = 4;
            var stride = targetWidth * components;
            var outputBytes = GC.AllocateUninitializedArray<byte>(stride * targetHeight);

            for (var y = 0; y < targetHeight; y++)
            {
                var v = targetHeight > 1 ? (float)y / (targetHeight - 1) : 0.0f;
                var rowOffset = y * stride;

                for (var x = 0; x < targetWidth; x++)
                {
                    var u = targetWidth > 1 ? (float)x / (targetWidth - 1) : 0.0f;
                    var px = rowOffset + x * components;

                    outputBytes[px + 0] = SampleChannel(aoImg, u, v, request.Occlusion);
                    outputBytes[px + 1] = SampleChannel(roughImg, u, v, request.Roughness);
                    outputBytes[px + 2] = SampleChannel(metalImg, u, v, request.Metallic);
                    outputBytes[px + 3] = 255;
                }
            }

            var pathUtf8 = Encoding.UTF8.GetBytes(request.OutputFilePath + '\0');
            fixed (byte* pPath = pathUtf8)
            fixed (byte* pPixels = outputBytes)
            {
                var writeOk = StbIApi.WritePng((sbyte*)pPath, targetWidth, targetHeight, components, pPixels, stride);
                if (writeOk == 0)
                {
                    return Result.Failure($"StbIApi.WritePng failed for '{request.OutputFilePath}'.");
                }
            }

            return Result.Success(request.OutputFilePath);
        }
        catch (Exception ex)
        {
            return Result.Failure($"Failed to pack ORM texture '{request.OutputFilePath}': {ex.Message}");
        }
        finally
        {
            if (aoImg is { Pixels: var pAo } && pAo != null)
            {
                StbIApi.ImageFree(pAo);
            }

            if (roughImg is { Pixels: var pRough } && pRough != null)
            {
                StbIApi.ImageFree(pRough);
            }

            if (metalImg is { Pixels: var pMetal } && pMetal != null)
            {
                StbIApi.ImageFree(pMetal);
            }
        }
    }

    public static List<DetectedOrmGroup> DetectOrmGroups(IEnumerable<string> filePaths)
    {
        var grouped = new Dictionary<(string Dir, string Stem), (string? Ao, string? Rough, bool InvertRough, string? Metal)>();

        foreach (var rawPath in filePaths)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                continue;
            }

            var ext = Path.GetExtension(rawPath);
            if (!s_imageExtensions.Contains(ext))
            {
                continue;
            }

            var dir = Path.GetDirectoryName(rawPath) ?? string.Empty;
            var fileNameNoExt = Path.GetFileNameWithoutExtension(rawPath);

            if (TryStripRoleSuffix(fileNameNoExt, out var stem, out var role, out var invert))
            {
                var key = (dir.ToLowerInvariant(), stem.ToLowerInvariant());
                grouped.TryGetValue(key, out var slot);
                slot = role switch
                {
                    OrmRole.Occlusion => (rawPath, slot.Rough, slot.InvertRough, slot.Metal),
                    OrmRole.Roughness => (slot.Ao, rawPath, invert, slot.Metal),
                    OrmRole.Metallic => (slot.Ao, slot.Rough, slot.InvertRough, rawPath),
                    _ => slot,
                };
                grouped[key] = slot;
            }
        }

        var results = new List<DetectedOrmGroup>();
        foreach (var (key, slot) in grouped)
        {
            var presentCount = (slot.Ao != null ? 1 : 0) + (slot.Rough != null ? 1 : 0) + (slot.Metal != null ? 1 : 0);
            if (presentCount < 2)
            {
                continue;
            }

            var samplePath = slot.Rough ?? slot.Metal ?? slot.Ao!;
            var sampleStem = TryStripRoleSuffix(Path.GetFileNameWithoutExtension(samplePath), out var originalCaseStem, out _, out _)
                ? originalCaseStem
                : key.Stem;

            results.Add(new DetectedOrmGroup(sampleStem, slot.Ao, slot.Rough, slot.InvertRough, slot.Metal, $"{sampleStem}_orm.png"));
        }

        results.Sort((a, b) => string.Compare(a.Stem, b.Stem, StringComparison.OrdinalIgnoreCase));
        return results;
    }

    private enum OrmRole : byte
    {
        Occlusion,
        Roughness,
        Metallic,
    }

    private static bool TryStripRoleSuffix(string stem, out string baseStem, out OrmRole role, out bool invert)
    {
        for (var i = 0; i < s_aoSuffixes.Length; i++)
        {
            if (stem.EndsWith(s_aoSuffixes[i], StringComparison.OrdinalIgnoreCase) && stem.Length > s_aoSuffixes[i].Length)
            {
                baseStem = stem[..^s_aoSuffixes[i].Length];
                role = OrmRole.Occlusion;
                invert = false;
                return true;
            }
        }

        for (var i = 0; i < s_roughSuffixes.Length; i++)
        {
            if (stem.EndsWith(s_roughSuffixes[i], StringComparison.OrdinalIgnoreCase) && stem.Length > s_roughSuffixes[i].Length)
            {
                baseStem = stem[..^s_roughSuffixes[i].Length];
                role = OrmRole.Roughness;
                invert = false;
                return true;
            }
        }

        for (var i = 0; i < s_glossSuffixes.Length; i++)
        {
            if (stem.EndsWith(s_glossSuffixes[i], StringComparison.OrdinalIgnoreCase) && stem.Length > s_glossSuffixes[i].Length)
            {
                baseStem = stem[..^s_glossSuffixes[i].Length];
                role = OrmRole.Roughness;
                invert = true;
                return true;
            }
        }

        for (var i = 0; i < s_metalSuffixes.Length; i++)
        {
            if (stem.EndsWith(s_metalSuffixes[i], StringComparison.OrdinalIgnoreCase) && stem.Length > s_metalSuffixes[i].Length)
            {
                baseStem = stem[..^s_metalSuffixes[i].Length];
                role = OrmRole.Metallic;
                invert = false;
                return true;
            }
        }

        baseStem = stem;
        role = default;
        invert = false;
        return false;
    }

    private static Result<DecodedImage> DecodeImage(in OrmChannelInput input)
    {
        int width, height, channels;
        byte* pixels;

        if (input.MemoryBytes is { Length: > 0 } bytes)
        {
            pixels = StbIApi.LoadFromMemory(bytes, &width, &height, &channels, 4);
            if (pixels == null)
            {
                return Result.Failure("Failed to decode in-memory image for ORM packing.");
            }

            return Result.Success(new DecodedImage(pixels, width, height));
        }

        if (string.IsNullOrWhiteSpace(input.FilePath) || !File.Exists(input.FilePath))
        {
            return Result.Failure($"ORM input image does not exist: '{input.FilePath}'.");
        }

        var pathUtf8 = Encoding.UTF8.GetBytes(input.FilePath + '\0');
        fixed (byte* pPath = pathUtf8)
        {
            pixels = StbIApi.Load((sbyte*)pPath, &width, &height, &channels, 4);
        }

        if (pixels == null)
        {
            return Result.Failure($"Failed to decode image '{input.FilePath}' using StbI.");
        }

        return Result.Success(new DecodedImage(pixels, width, height));
    }

    private static byte SampleChannel(DecodedImage? image, float u, float v, in OrmChannelInput input)
    {
        if (image is not { Pixels: var pPixels, Width: var w, Height: var h } || pPixels == null || w <= 0 || h <= 0)
        {
            return input.DefaultValue;
        }

        var ch = Math.Clamp(input.SourceChannel, 0, 3);
        var fx = u * Math.Max(0, w - 1);
        var fy = v * Math.Max(0, h - 1);
        var x0 = (int)MathF.Floor(fx);
        var y0 = (int)MathF.Floor(fy);
        var x1 = Math.Min(x0 + 1, w - 1);
        var y1 = Math.Min(y0 + 1, h - 1);
        var tx = fx - x0;
        var ty = fy - y0;

        var c00 = pPixels[(y0 * w + x0) * 4 + ch];
        var c10 = pPixels[(y0 * w + x1) * 4 + ch];
        var c01 = pPixels[(y1 * w + x0) * 4 + ch];
        var c11 = pPixels[(y1 * w + x1) * 4 + ch];

        var top = c00 + (c10 - c00) * tx;
        var bot = c01 + (c11 - c01) * tx;
        var val = (byte)Math.Clamp((int)MathF.Round(top + (bot - top) * ty), 0, 255);
        return input.Invert ? (byte)(255 - val) : val;
    }
}
