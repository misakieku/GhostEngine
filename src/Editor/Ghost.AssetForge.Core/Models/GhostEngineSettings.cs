using System.Text.Json;

namespace Ghost.AssetForge.Core.Models;

/// <summary>
/// Machine-local user settings stored under <c>%LOCALAPPDATA%\GhostEngine\settings.json</c>.
/// Keeps proprietary SDK paths out of project files and git repositories.
/// </summary>
public sealed class GhostEngineSettings
{
    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        WriteIndented = true,
    };

    public string FmodSdkPath { get; set; } = string.Empty;
    public string NvttSdkPath { get; set; } = string.Empty;
    public string ThemePreference { get; set; } = "System";

    public static string SettingsDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GhostEngine");
    public static string SettingsFilePath => Path.Combine(SettingsDirectory, "settings.json");
    public static string EnginesFilePath => Path.Combine(SettingsDirectory, "engines.json");
    public static string RecentProjectsFilePath => Path.Combine(SettingsDirectory, "recent_projects.json");

    public static GhostEngineSettings Load()
    {
        try
        {
            if (File.Exists(SettingsFilePath))
            {
                var json = File.ReadAllText(SettingsFilePath);
                return JsonSerializer.Deserialize<GhostEngineSettings>(json, s_jsonOptions) ?? new GhostEngineSettings();
            }
        }
        catch
        {
        }

        return new GhostEngineSettings();
    }

    public void Save()
    {
        Directory.CreateDirectory(SettingsDirectory);
        File.WriteAllText(SettingsFilePath, JsonSerializer.Serialize(this, s_jsonOptions));
    }

    /// <summary>
    /// Resolves the effective FMOD Engine SDK directory (user setting → env var → default install path).
    /// </summary>
    public string? ResolveFmodSdkPath()
    {
        if (TryFindFmodCoreDll(FmodSdkPath) != null)
        {
            return FmodSdkPath;
        }

        var env = Environment.GetEnvironmentVariable("FMOD_SDK_DIR");
        if (TryFindFmodCoreDll(env) != null)
        {
            return env;
        }

        var defaultDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "FMOD SoundSystem", "FMOD Studio API Windows");
        return TryFindFmodCoreDll(defaultDir) != null ? defaultDir : null;
    }

    /// <summary>
    /// Resolves the effective NVTT3 SDK directory (user setting → env var → default install path).
    /// </summary>
    public string? ResolveNvttSdkPath()
    {
        if (TryFindNvttDll(NvttSdkPath) != null)
        {
            return NvttSdkPath;
        }

        var env = Environment.GetEnvironmentVariable("NVTT_SDK_DIR");
        if (TryFindNvttDll(env) != null)
        {
            return env;
        }

        var defaultDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVIDIA Texture Tools");
        return TryFindNvttDll(defaultDir) != null ? defaultDir : null;
    }

    public static string? TryFindFmodCoreDll(string? sdkDir)
    {
        if (string.IsNullOrWhiteSpace(sdkDir) || !Directory.Exists(sdkDir))
        {
            return null;
        }

        var dll = Path.Combine(sdkDir, "api", "core", "lib", "x64", "fmod.dll");
        return File.Exists(dll) ? dll : null;
    }

    public static string? TryFindNvttDll(string? sdkDir)
    {
        if (string.IsNullOrWhiteSpace(sdkDir) || !Directory.Exists(sdkDir))
        {
            return null;
        }

        try
        {
            return Directory.EnumerateFiles(sdkDir, "nvtt*.dll", SearchOption.TopDirectoryOnly)
                .Where(static p =>
                {
                    var name = Path.GetFileNameWithoutExtension(p);
                    return name.Equals("nvtt", StringComparison.OrdinalIgnoreCase)
                        || (name.StartsWith("nvtt", StringComparison.OrdinalIgnoreCase) && name.Length > 4 && name[4..].All(char.IsDigit));
                })
                .OrderByDescending(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Registers an engine installation or source checkout root under <c>%LOCALAPPDATA%\GhostEngine\engines.json</c>.
    /// </summary>
    public static void RegisterEngine(string version, string engineRoot)
    {
        if (string.IsNullOrWhiteSpace(version) || string.IsNullOrWhiteSpace(engineRoot))
        {
            return;
        }

        try
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (File.Exists(EnginesFilePath))
            {
                var existing = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(EnginesFilePath), s_jsonOptions);
                if (existing != null)
                {
                    foreach (var kvp in existing)
                    {
                        map[kvp.Key] = kvp.Value;
                    }
                }
            }

            var fullRoot = Path.GetFullPath(engineRoot);
            if (map.TryGetValue(version, out var current) && string.Equals(current, fullRoot, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            map[version] = fullRoot;
            Directory.CreateDirectory(SettingsDirectory);
            File.WriteAllText(EnginesFilePath, JsonSerializer.Serialize(map, s_jsonOptions));
        }
        catch
        {
        }
    }

    public static List<RecentProjectEntry> LoadRecentProjects()
    {
        try
        {
            if (File.Exists(RecentProjectsFilePath))
            {
                var list = JsonSerializer.Deserialize<List<RecentProjectEntry>>(File.ReadAllText(RecentProjectsFilePath), s_jsonOptions);
                if (list != null)
                {
                    list.Sort(static (a, b) => b.LastOpenedUtc.CompareTo(a.LastOpenedUtc));
                    return list;
                }
            }
        }
        catch
        {
        }

        return new List<RecentProjectEntry>();
    }

    public static void RecordRecentProject(Project project)
    {
        var path = !string.IsNullOrWhiteSpace(project.ProjectFilePath) ? project.ProjectFilePath : project.RootPath;
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            var fullPath = Path.GetFullPath(path);
            var list = LoadRecentProjects();
            list.RemoveAll(e => string.Equals(e.Path, fullPath, StringComparison.OrdinalIgnoreCase));
            list.Insert(0, new RecentProjectEntry
            {
                Name = string.IsNullOrWhiteSpace(project.Name) ? Path.GetFileNameWithoutExtension(fullPath) : project.Name,
                Path = fullPath,
                EngineVersion = project.EngineVersion ?? "0.1.0",
                LastOpenedUtc = DateTime.UtcNow,
            });

            if (list.Count > 30)
            {
                list.RemoveRange(30, list.Count - 30);
            }

            Directory.CreateDirectory(SettingsDirectory);
            File.WriteAllText(RecentProjectsFilePath, JsonSerializer.Serialize(list, s_jsonOptions));
        }
        catch
        {
        }
    }

    public static void RemoveRecentProject(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            var fullPath = Path.GetFullPath(path);
            var list = LoadRecentProjects();
            if (list.RemoveAll(e => string.Equals(e.Path, fullPath, StringComparison.OrdinalIgnoreCase)) > 0)
            {
                Directory.CreateDirectory(SettingsDirectory);
                File.WriteAllText(RecentProjectsFilePath, JsonSerializer.Serialize(list, s_jsonOptions));
            }
        }
        catch
        {
        }
    }
}

public sealed record RecentProjectEntry
{
    public string Name { get; init; } = string.Empty;
    public string Path { get; init; } = string.Empty;
    public string EngineVersion { get; init; } = "0.1.0";
    public DateTime LastOpenedUtc { get; init; }
}
