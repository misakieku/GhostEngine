using Ghost.AssetForge.Core.Bakers;
using Ghost.AssetForge.Core.Models;
using Ghost.Core;
using System.Runtime.InteropServices;
using System.Runtime.Loader;

namespace Ghost.AssetForge.Core.Services;

/// <summary>
/// Selects the active <see cref="ITextureCompressor"/> backend (<c>BCnEncoder</c> default or optional <c>Nvtt</c>)
/// without copying proprietary <c>nvtt.dll</c> binaries into engine folders.
/// </summary>
public static class TextureCompressorLoader
{
    public const string BACKEND_BCN_ENCODER = "BCnEncoder";
    public const string BACKEND_NVTT = "Nvtt";

    private static nint s_nvttNativeHandle;
    private static bool s_resolverRegistered;

    /// <summary>
    /// Configures <see cref="TextureCompressorRegistry.Default"/> for <paramref name="backendName"/>.
    /// Returns <c>true</c> if the requested backend is active; falls back to <see cref="BcEncoderTextureCompressor.Instance"/>
    /// and returns <c>false</c> when <c>Nvtt</c> is requested but unavailable.
    /// </summary>
    public static bool Configure(string? backendName, string? explicitNvttSdkDir = null)
    {
        if (!string.Equals(backendName, BACKEND_NVTT, StringComparison.OrdinalIgnoreCase))
        {
            TextureCompressorRegistry.Default = BcEncoderTextureCompressor.Instance;
            return true;
        }

        var settings = GhostEngineSettings.Load();
        var sdkDir = !string.IsNullOrWhiteSpace(explicitNvttSdkDir) ? explicitNvttSdkDir : settings.ResolveNvttSdkPath();
        var nvttDllPath = GhostEngineSettings.TryFindNvttDll(sdkDir);
        if (string.IsNullOrEmpty(nvttDllPath))
        {
            Logger.Warning("[TextureCompressor] NVTT3 requested, but nvtt.dll was not found. Falling back to BCnEncoder.Net.");
            TextureCompressorRegistry.Default = BcEncoderTextureCompressor.Instance;
            return false;
        }

        var pluginPath = FindNvttPluginAssembly();
        if (string.IsNullOrEmpty(pluginPath))
        {
            Logger.Warning("[TextureCompressor] NVTT3 requested, but Ghost.AssetForge.Nvtt.dll was not found. Falling back to BCnEncoder.Net.");
            TextureCompressorRegistry.Default = BcEncoderTextureCompressor.Instance;
            return false;
        }

        try
        {
            if (s_nvttNativeHandle == 0 && !NativeLibrary.TryLoad(nvttDllPath, out s_nvttNativeHandle))
            {
                Logger.Warning($"[TextureCompressor] Failed to load '{nvttDllPath}'. Falling back to BCnEncoder.Net.");
                TextureCompressorRegistry.Default = BcEncoderTextureCompressor.Instance;
                return false;
            }

            if (!s_resolverRegistered)
            {
                s_resolverRegistered = true;
                AssemblyLoadContext.Default.ResolvingUnmanagedDll += static (_, name) =>
                {
                    if (s_nvttNativeHandle != 0 && (name.Equals("nvtt", StringComparison.OrdinalIgnoreCase) || name.Equals("nvtt.dll", StringComparison.OrdinalIgnoreCase)))
                    {
                        return s_nvttNativeHandle;
                    }

                    return 0;
                };
            }

            var pluginAsm = AssemblyLoadContext.Default.LoadFromAssemblyPath(pluginPath);
            var compressorType = pluginAsm.GetType("Ghost.AssetForge.Nvtt.NvttTextureCompressor", throwOnError: false);
            var instanceProp = compressorType?.GetProperty("Instance", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            if (instanceProp?.GetValue(null) is ITextureCompressor nvttCompressor)
            {
                TextureCompressorRegistry.Default = nvttCompressor;
                Logger.Info($"[TextureCompressor] Using NVTT3 from '{nvttDllPath}'.");
                return true;
            }

            Logger.Warning("[TextureCompressor] Ghost.AssetForge.Nvtt.dll did not expose NvttTextureCompressor.Instance. Falling back to BCnEncoder.Net.");
        }
        catch (Exception ex)
        {
            Logger.Warning($"[TextureCompressor] Failed to initialize NVTT3 plugin: {ex.Message}. Falling back to BCnEncoder.Net.");
        }

        TextureCompressorRegistry.Default = BcEncoderTextureCompressor.Instance;
        return false;
    }

    private static string? FindNvttPluginAssembly()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, "Ghost.AssetForge.Nvtt.dll"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "SDK", "Optional", "Ghost.AssetForge.Nvtt.dll")),
        };

        for (var i = 0; i < candidates.Length; i++)
        {
            if (File.Exists(candidates[i]))
            {
                return candidates[i];
            }
        }

        // Source-checkout fallback: locate sibling build output if compiled locally.
        var dir = new DirectoryInfo(baseDir);
        while (dir != null)
        {
            var nvttProjDir = Path.Combine(dir.FullName, "src", "Editor", "Ghost.AssetForge.Nvtt", "bin");
            if (Directory.Exists(nvttProjDir))
            {
                var built = Directory.EnumerateFiles(nvttProjDir, "Ghost.AssetForge.Nvtt.dll", SearchOption.AllDirectories)
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .FirstOrDefault();
                if (!string.IsNullOrEmpty(built))
                {
                    return built;
                }
            }

            dir = dir.Parent;
        }

        return null;
    }
}
