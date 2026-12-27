using Ghost.AssetForge.Core.Services;
using Ghost.Core.Graphics;
using Ghost.Editor.Core.Services;
using Misaki.HighPerformance.Mathematics;
using System.Numerics;
using System.Reflection;

namespace Ghost.Studio.Documents;

/// <summary>
/// Manages multi-target import settings editing, mixed-value inspection, patch-on-write mutation,
/// and preset application across one or more <see cref="PendingImportItem"/> entries.
/// </summary>
public sealed class MultiAssetSettingsSession
{
    private readonly ProjectService _projectService;
    private readonly List<PendingImportItem> _boundItems = new();

    public IReadOnlyList<PendingImportItem> BoundItems => _boundItems;

    public Type? ActiveSettingsType { get; private set; }

    public MultiAssetSettingsSession(ProjectService projectService)
    {
        _projectService = projectService;
    }

    public void SetTargets(IReadOnlyList<PendingImportItem> items)
    {
        _boundItems.Clear();
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i] != null)
            {
                _boundItems.Add(items[i]);
            }
        }

        var groups = GetSettingsTypeGroups();
        if (groups.Count == 0)
        {
            ActiveSettingsType = null;
            return;
        }

        if (ActiveSettingsType != null)
        {
            for (var i = 0; i < groups.Count; i++)
            {
                if (groups[i].SettingsType == ActiveSettingsType)
                {
                    return;
                }
            }
        }

        ActiveSettingsType = groups[0].SettingsType;
    }

    public void SetActiveSettingsType(Type settingsType)
    {
        ActiveSettingsType = settingsType;
    }

    public List<(Type SettingsType, int Count)> GetSettingsTypeGroups()
    {
        var counts = new Dictionary<Type, int>();
        var order = new List<Type>();

        for (var i = 0; i < _boundItems.Count; i++)
        {
            var settings = _boundItems[i].Metadata?.Settings;
            if (settings == null)
            {
                continue;
            }

            var type = settings.GetType();
            if (counts.TryGetValue(type, out var c))
            {
                counts[type] = c + 1;
            }
            else
            {
                counts[type] = 1;
                order.Add(type);
            }
        }

        var result = new List<(Type, int)>(order.Count);
        for (var i = 0; i < order.Count; i++)
        {
            var t = order[i];
            result.Add((t, counts[t]));
        }

        return result;
    }

    public List<PendingImportItem> GetActiveItems()
    {
        var result = new List<PendingImportItem>();
        if (ActiveSettingsType == null)
        {
            return result;
        }

        for (var i = 0; i < _boundItems.Count; i++)
        {
            var item = _boundItems[i];
            if (item.Metadata?.Settings != null && item.Metadata.Settings.GetType() == ActiveSettingsType)
            {
                result.Add(item);
            }
        }

        return result;
    }

    public object[] GetActiveSettingsObjects()
    {
        var active = GetActiveItems();
        var result = new object[active.Count];
        for (var i = 0; i < active.Count; i++)
        {
            result[i] = active[i].Metadata!.Settings!;
        }

        return result;
    }

    public bool IsItemDirty(PendingImportItem item)
    {
        if (item.Metadata == null)
        {
            return false;
        }

        if (item.IsNewImport)
        {
            return true;
        }

        return !string.Equals(_projectService.SerializeMetadata(item.Metadata), item.BaselineJson, StringComparison.Ordinal);
    }

    public bool ApplyPresetToActiveTargets(TextureImportPreset preset)
    {
        var active = GetActiveItems();
        var changed = false;
        for (var i = 0; i < active.Count; i++)
        {
            if (ImportPresetDetector.ApplyPreset(active[i].Metadata?.Settings, preset))
            {
                changed = true;
            }
        }

        return changed;
    }

    public bool ApplyAudioPresetToActiveTargets(AudioImportPreset preset)
    {
        var active = GetActiveItems();
        var changed = false;
        for (var i = 0; i < active.Count; i++)
        {
            if (ImportPresetDetector.ApplyAudioPreset(active[i].Metadata?.Settings, preset))
            {
                changed = true;
            }
        }

        return changed;
    }

    public bool ResetActiveTargetsToDefaults(bool applyNamingPresets)
    {
        var active = GetActiveItems();
        var changed = false;
        for (var i = 0; i < active.Count; i++)
        {
            var item = active[i];
            if (item.Metadata == null)
            {
                continue;
            }

            var defaults = ImportPresetDetector.CreateDefaultSettings(item.SourcePath, _projectService.BakerRegistry, applyNamingPresets);
            if (defaults != null)
            {
                item.Metadata = item.Metadata with { Settings = defaults };
                changed = true;
            }
        }

        return changed;
    }

    public bool RevertBoundItems()
    {
        var changed = false;
        for (var i = 0; i < _boundItems.Count; i++)
        {
            var item = _boundItems[i];
            if (string.IsNullOrEmpty(item.BaselineJson))
            {
                continue;
            }

            var reverted = _projectService.DeserializeMetadata(item.BaselineJson);
            if (reverted != null)
            {
                item.Metadata = reverted;
                changed = true;
            }
        }

        return changed;
    }

    public static bool TryGetSharedValue(object[] targets, PropertyInfo prop, out object? sharedValue, out bool isMixed)
    {
        if (targets.Length == 0)
        {
            sharedValue = null;
            isMixed = false;
            return false;
        }

        var first = prop.GetValue(targets[0]);
        for (var i = 1; i < targets.Length; i++)
        {
            var next = prop.GetValue(targets[i]);
            if (!ValuesEqual(first, next))
            {
                sharedValue = first;
                isMixed = true;
                return true;
            }
        }

        sharedValue = first;
        isMixed = false;
        return true;
    }

    public static void SetValueOnTargets(object[] targets, PropertyInfo prop, object? value)
    {
        for (var i = 0; i < targets.Length; i++)
        {
            var assigned = value is string[] arr ? (string[])arr.Clone() : value;
            prop.SetValue(targets[i], assigned);
        }
    }

    public static bool ValuesEqual(object? a, object? b)
    {
        if (ReferenceEquals(a, b))
        {
            return true;
        }

        if (a is null || b is null)
        {
            return false;
        }

        if (a is string[] sa && b is string[] sb)
        {
            if (sa.Length != sb.Length)
            {
                return false;
            }

            for (var i = 0; i < sa.Length; i++)
            {
                if (!string.Equals(sa[i], sb[i], StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        if (a is IDictionary<string, Guid> da && b is IDictionary<string, Guid> db)
        {
            if (da.Count != db.Count)
            {
                return false;
            }

            foreach (var (k, v) in da)
            {
                if (!db.TryGetValue(k, out var bv) || v != bv)
                {
                    return false;
                }
            }

            return true;
        }

        if (a is float fa && b is float fb)
        {
            return MathF.Abs(fa - fb) < 1e-5f;
        }

        if (a is double dda && b is double ddb)
        {
            return Math.Abs(dda - ddb) < 1e-7;
        }

        if (a is float2 f2a && b is float2 f2b) return f2a.Equals(f2b);
        if (a is float3 f3a && b is float3 f3b) return f3a.Equals(f3b);
        if (a is float4 f4a && b is float4 f4b) return f4a.Equals(f4b);
        if (a is int4 i4a && b is int4 i4b) return i4a.Equals(i4b);
        if (a is Vector2 v2a && b is Vector2 v2b) return v2a.Equals(v2b);
        if (a is Vector3 v3a && b is Vector3 v3b) return v3a.Equals(v3b);
        if (a is Vector4 v4a && b is Vector4 v4b) return v4a.Equals(v4b);
        if (a is Color32 c32a && b is Color32 c32b) return c32a.Equals(c32b);
        if (a is Color128 c128a && b is Color128 c128b) return c128a.Equals(c128b);

        return Equals(a, b);
    }
}
