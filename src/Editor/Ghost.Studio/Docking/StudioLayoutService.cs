using Ghost.Core;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using TKCode.Arc;

namespace Ghost.Studio.Docking;

/// <summary>
/// Built-in workspace layout arrangements for GhostStudio.
/// </summary>
public enum StudioLayoutPreset
{
    Default,
    TwoByThree,
    Wide,
    Tall,
}

/// <summary>
/// Handles per-project automatic layout persistence under <c>&lt;ProjectRoot&gt;/.ghoststudio/layout.json</c>
/// and user-named layout presets stored globally in <c>%LocalAppData%\GhostEngine\Ghost.Studio\Layouts</c>.
/// </summary>
public static class StudioLayoutService
{
    private const string PROJECT_LAYOUT_DIR = ".ghoststudio";
    private const string PROJECT_LAYOUT_FILE = "layout.json";

    public static string GetPresetsDirectory()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "GhostEngine", "Ghost.Studio", "Layouts");
    }

    public static string? GetProjectLayoutPath(string? projectRoot)
    {
        if (string.IsNullOrWhiteSpace(projectRoot))
        {
            return null;
        }

        return Path.Combine(projectRoot, PROJECT_LAYOUT_DIR, PROJECT_LAYOUT_FILE);
    }

    public static bool SaveProjectLayout(string? projectRoot, DockLayout dockLayout)
    {
        var path = GetProjectLayoutPath(projectRoot);
        if (string.IsNullOrEmpty(path) || dockLayout.Workspace == null)
        {
            return false;
        }

        try
        {
            var json = dockLayout.SaveLayout();
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.WriteAllText(path, json);
            return true;
        }
        catch (Exception ex)
        {
            Logger.Warning($"Failed to save project layout to '{path}': {ex.Message}");
            return false;
        }
    }

    public static bool TryLoadProjectLayout(string? projectRoot, DockLayout dockLayout, StudioDockFactory dockFactory)
    {
        var path = GetProjectLayoutPath(projectRoot);
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return false;
        }

        return TryLoadFromFile(path, dockLayout, dockFactory);
    }

    public static IReadOnlyList<string> ListPresetNames()
    {
        var dir = GetPresetsDirectory();
        if (!Directory.Exists(dir))
        {
            return Array.Empty<string>();
        }

        try
        {
            var files = Directory.GetFiles(dir, "*.json", SearchOption.TopDirectoryOnly);
            var names = new List<string>(files.Length);
            for (var i = 0; i < files.Length; i++)
            {
                var name = Path.GetFileNameWithoutExtension(files[i]);
                if (!string.IsNullOrWhiteSpace(name))
                {
                    names.Add(name);
                }
            }

            names.Sort(StringComparer.OrdinalIgnoreCase);
            return names;
        }
        catch (Exception ex)
        {
            Logger.Warning($"Failed to enumerate layout presets in '{dir}': {ex.Message}");
            return Array.Empty<string>();
        }
    }

    public static bool SavePreset(string presetName, DockLayout dockLayout)
    {
        var safeName = SanitizePresetName(presetName);
        if (string.IsNullOrEmpty(safeName) || dockLayout.Workspace == null)
        {
            return false;
        }

        var dir = GetPresetsDirectory();
        var path = Path.Combine(dir, $"{safeName}.json");
        try
        {
            Directory.CreateDirectory(dir);
            var json = dockLayout.SaveLayout();
            File.WriteAllText(path, json);
            Logger.Info($"Saved layout preset '{safeName}'.");
            return true;
        }
        catch (Exception ex)
        {
            Logger.Warning($"Failed to save layout preset '{safeName}': {ex.Message}");
            return false;
        }
    }

    public static bool TryLoadPreset(string presetName, DockLayout dockLayout, StudioDockFactory dockFactory)
    {
        var safeName = SanitizePresetName(presetName);
        if (string.IsNullOrEmpty(safeName))
        {
            return false;
        }

        var path = Path.Combine(GetPresetsDirectory(), $"{safeName}.json");
        if (!File.Exists(path))
        {
            return false;
        }

        return TryLoadFromFile(path, dockLayout, dockFactory);
    }

    public static bool DeletePreset(string presetName)
    {
        var safeName = SanitizePresetName(presetName);
        if (string.IsNullOrEmpty(safeName))
        {
            return false;
        }

        var path = Path.Combine(GetPresetsDirectory(), $"{safeName}.json");
        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception ex)
        {
            Logger.Warning($"Failed to delete layout preset '{safeName}': {ex.Message}");
            return false;
        }
    }

    public static void OpenPresetsFolder()
    {
        var dir = GetPresetsDirectory();
        try
        {
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Logger.Warning($"Failed to open layout presets folder '{dir}': {ex.Message}");
        }
    }

    private static bool TryLoadFromFile(string path, DockLayout dockLayout, StudioDockFactory dockFactory)
    {
        try
        {
            var json = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(json))
            {
                return false;
            }

            if (!dockLayout.LoadLayout(json))
            {
                return false;
            }

            dockFactory.EnsureBuiltInPaneContents();
            return true;
        }
        catch (Exception ex)
        {
            Logger.Warning($"Failed to load layout from '{path}': {ex.Message}");
            return false;
        }
    }

    public static string SanitizePresetName(string rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return string.Empty;
        }

        var trimmed = rawName.Trim();
        var invalid = Path.GetInvalidFileNameChars();
        var chars = trimmed.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (Array.IndexOf(invalid, chars[i]) >= 0)
            {
                chars[i] = '_';
            }
        }

        return new string(chars).Trim().Trim('.');
    }
}
