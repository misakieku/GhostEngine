using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Ghost.AssetForge.Core.Bakers;
using Ghost.AssetForge.Core.Services;
using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Editor.Core.Services;
using Ghost.Studio.Controls;
using Ghost.Studio.Services;
using Misaki.HighPerformance.Mathematics;
using System.Collections;
using System.Numerics;
using System.Reflection;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;

namespace Ghost.Studio.Documents;

/// <summary>
/// Reflection-driven multi-object editor for inspecting and editing <see cref="IBakeSettings"/>
/// across one or more <see cref="PendingImportItem"/> entries with mixed-value indicators and presets.
/// </summary>
public sealed partial class AssetImportSettingsControl : UserControl
{
    private readonly StudioWorkspaceContext _workspace;
    private readonly MultiAssetSettingsSession _session;
    private readonly TextBlock _headerTitle;
    private readonly TextBlock _headerSubtitle;
    private readonly StackPanel _typeFilterBar;
    private readonly StackPanel _presetBar;
    private readonly StackPanel _bodyContent;

    private readonly Dictionary<string, bool> _sectionExpandedStates = new(StringComparer.Ordinal);
    private string _newRemapSlotName = string.Empty;

    public event Action? SettingsMutated;
    public event Action? MeshExtractionRequested;

    public AssetImportSettingsControl(StudioWorkspaceContext workspace)
    {
        _workspace = workspace;
        _session = new MultiAssetSettingsSession(workspace.ProjectService);

        _headerTitle = new TextBlock { FontSize = 13.5, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        _headerSubtitle = new TextBlock { FontSize = 11, FontFamily = new FontFamily("JetBrainsMono NFM, Consolas, Monospace"), TextTrimming = TextTrimming.CharacterEllipsis };
        ArcTokens.Bind(_headerSubtitle, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);

        _typeFilterBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, 4, 0, 0), IsVisible = false };
        _presetBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 6, 0, 0), IsVisible = false };

        var headerStack = new StackPanel { Spacing = 2, Margin = new Thickness(12, 10, 12, 8) };
        headerStack.Children.Add(_headerTitle);
        headerStack.Children.Add(_headerSubtitle);
        headerStack.Children.Add(_typeFilterBar);
        headerStack.Children.Add(_presetBar);

        var headerBorder = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = headerStack };
        ArcTokens.Bind(headerBorder, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        ArcTokens.Bind(headerBorder, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);

        _bodyContent = new StackPanel { Spacing = 0 };
        var bodyScroll = new ScrollViewer
        {
            Content = _bodyContent,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };

        var dock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(headerBorder, global::Avalonia.Controls.Dock.Top);
        dock.Children.Add(headerBorder);
        dock.Children.Add(bodyScroll);

        Content = dock;
        ArcTokens.Bind(this, BackgroundProperty, ArcDesignTokenKind.Surface);

        RebuildUI();
    }

    public void BindTargets(IReadOnlyList<PendingImportItem> targets)
    {
        _session.SetTargets(targets);
        _newRemapSlotName = string.Empty;
        RebuildUI();
    }

    public void RefreshDisplay()
    {
        RebuildUI();
    }

    public void ApplyPreset(TextureImportPreset preset)
    {
        if (_session.ApplyPresetToActiveTargets(preset))
        {
            NotifyMutated(rebuildTree: true);
        }
    }

    public void ApplyAudioPreset(AudioImportPreset preset)
    {
        if (_session.ApplyAudioPresetToActiveTargets(preset))
        {
            NotifyMutated(rebuildTree: true);
        }
    }

    public void ResetDefaults(bool applyNamingPresets)
    {
        if (_session.ResetActiveTargetsToDefaults(applyNamingPresets))
        {
            NotifyMutated(rebuildTree: true);
        }
    }

    public void RevertBound()
    {
        if (_session.RevertBoundItems())
        {
            NotifyMutated(rebuildTree: true);
        }
    }

    private void NotifyMutated(bool rebuildTree = false)
    {
        UpdateHeader();
        SettingsMutated?.Invoke();
        if (rebuildTree)
        {
            RebuildUI();
        }
    }

    private void UpdateHeader()
    {
        var allBound = _session.BoundItems;
        var groups = _session.GetSettingsTypeGroups();
        var activeItems = _session.GetActiveItems();

        _typeFilterBar.Children.Clear();
        _presetBar.Children.Clear();

        if (allBound.Count == 0)
        {
            _headerTitle.Text = "No Asset Selected";
            _headerSubtitle.Text = "Select one or more assets in the list to edit import settings.";
            _typeFilterBar.IsVisible = false;
            _presetBar.IsVisible = false;
            return;
        }

        if (groups.Count == 0)
        {
            _headerTitle.Text = allBound.Count == 1 ? allBound[0].DisplayName : $"{allBound.Count} Assets Selected";
            _headerSubtitle.Text = "No configurable bake settings for the selected asset(s).";
            _typeFilterBar.IsVisible = false;
            _presetBar.IsVisible = false;
            return;
        }

        if (activeItems.Count == 1)
        {
            var single = activeItems[0];
            var dirtyMark = _session.IsItemDirty(single) ? " *" : string.Empty;
            var version = GetSettingsVersion(single.Metadata?.Settings);
            _headerTitle.Text = $"{single.DisplayName}{dirtyMark}";
            _headerSubtitle.Text = version >= 0
                ? $"{single.Metadata!.Type}  |  v{version}  |  {single.DisplayRelativePath}"
                : $"{single.Metadata!.Type}  |  {single.DisplayRelativePath}";
        }
        else
        {
            var dirtyCount = 0;
            for (var i = 0; i < activeItems.Count; i++)
            {
                if (_session.IsItemDirty(activeItems[i]))
                {
                    dirtyCount++;
                }
            }

            var typeLabel = FormatDisplayName(_session.ActiveSettingsType?.Name.Replace("BakeSettings", string.Empty) ?? "Asset");
            _headerTitle.Text = dirtyCount > 0 ? $"{activeItems.Count} {typeLabel} Assets *" : $"{activeItems.Count} {typeLabel} Assets";
            _headerSubtitle.Text = "Editing shared properties — differing values are marked as Mixed.";
        }

        if (groups.Count > 1)
        {
            _typeFilterBar.IsVisible = true;
            for (var i = 0; i < groups.Count; i++)
            {
                var (settingsType, count) = groups[i];
                var isSelected = settingsType == _session.ActiveSettingsType;
                var shortName = FormatDisplayName(settingsType.Name.Replace("BakeSettings", string.Empty));
                var btn = new ArcButton
                {
                    Content = $"{shortName} ({count})",
                    Variant = isSelected ? ButtonVariant.Primary : ButtonVariant.Secondary,
                    Size = ControlSize.Small,
                };
                var capturedType = settingsType;
                btn.Click += (_, _) =>
                {
                    _session.SetActiveSettingsType(capturedType);
                    RebuildUI();
                };
                _typeFilterBar.Children.Add(btn);
            }
        }
        else
        {
            _typeFilterBar.IsVisible = false;
        }

        if (_session.ActiveSettingsType == typeof(TextureBakeSettings) && activeItems.Count > 0)
        {
            _presetBar.IsVisible = true;
            var presetLabel = new TextBlock
            {
                Text = "Preset:",
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
            };
            ArcTokens.Bind(presetLabel, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);

            var presetOptions = new[]
            {
                TextureImportPreset.DefaultSrgb,
                TextureImportPreset.NormalMap,
                TextureImportPreset.NormalMapOpenGL,
                TextureImportPreset.LinearMask,
                TextureImportPreset.SingleChannelLinear,
                TextureImportPreset.OrmPacked,
                TextureImportPreset.CubeMap,
            };

            var presetSelect = new Select
            {
                ItemsSource = presetOptions,
                SelectedItem = null,
                Placeholder = "Apply Texture Preset...",
                Size = ControlSize.Small,
                MinWidth = 175,
                TextSelector = v => v is TextureImportPreset p ? ImportPresetDetector.GetPresetDisplayName(p) : string.Empty,
            };
            presetSelect.SelectionChanged += (_, _) =>
            {
                if (presetSelect.SelectedItem is TextureImportPreset chosen)
                {
                    ApplyPreset(chosen);
                }
            };

            _presetBar.Children.Add(presetLabel);
            _presetBar.Children.Add(presetSelect);
        }
        else if (_session.ActiveSettingsType == typeof(AudioBakeSettings) && activeItems.Count > 0)
        {
            _presetBar.IsVisible = true;
            var presetLabel = new TextBlock
            {
                Text = "Preset:",
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
            };
            ArcTokens.Bind(presetLabel, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);

            var audioPresets = new[]
            {
                AudioImportPreset.SfxShort,
                AudioImportPreset.SfxCompressed,
                AudioImportPreset.UiSfx,
                AudioImportPreset.MusicStream,
                AudioImportPreset.AmbienceStream,
                AudioImportPreset.VoiceStream,
            };

            var presetSelect = new Select
            {
                ItemsSource = audioPresets,
                SelectedItem = null,
                Placeholder = "Apply Audio Preset...",
                Size = ControlSize.Small,
                MinWidth = 210,
                TextSelector = v => v is AudioImportPreset p ? ImportPresetDetector.GetAudioPresetDisplayName(p) : string.Empty,
            };
            presetSelect.SelectionChanged += (_, _) =>
            {
                if (presetSelect.SelectedItem is AudioImportPreset chosen)
                {
                    ApplyAudioPreset(chosen);
                }
            };

            _presetBar.Children.Add(presetLabel);
            _presetBar.Children.Add(presetSelect);
        }
        else
        {
            _presetBar.IsVisible = false;
        }
    }

    private void RebuildUI()
    {
        _bodyContent.Children.Clear();
        UpdateHeader();

        var settingsTargets = _session.GetActiveSettingsObjects();
        if (settingsTargets.Length == 0)
        {
            var bound = _session.BoundItems;
            _bodyContent.Children.Add(new EmptyState
            {
                Margin = new Thickness(16, 32),
                Icon = new ArcGlyph { Data = ArcIcons.SlidersHorizontal, Size = 22 },
                Title = bound.Count == 0 ? "No Asset Selected" : "No Import Settings",
                Description = bound.Count == 0
                    ? "Select an asset on the left to inspect or batch-edit its import settings."
                    : "The selected asset(s) have no configurable bake settings.",
            });
            return;
        }

        if (_session.ActiveSettingsType == typeof(MeshBakeSettings))
        {
            _bodyContent.Children.Add(BuildMeshExtractionSection(settingsTargets));
        }

        var drawnAny = AppendSettingsObject(_bodyContent, settingsTargets, isRoot: true);
        if (!drawnAny)
        {
            _bodyContent.Children.Add(new EmptyState
            {
                Margin = new Thickness(16, 32),
                Icon = new ArcGlyph { Data = ArcIcons.SlidersHorizontal, Size = 22 },
                Title = "No Configurable Settings",
                Description = "No configurable import settings for this asset type.",
            });
        }
    }

    private Control BuildMeshExtractionSection(object[] settingsTargets)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(12, 8, 12, 10) };
        var extractMatBtn = new ArcButton { Content = "Extract Materials", Variant = ButtonVariant.Secondary, Size = ControlSize.Small };
        extractMatBtn.Click += (_, _) =>
        {
            for (var i = 0; i < settingsTargets.Length; i++)
            {
                if (settingsTargets[i] is MeshBakeSettings mesh)
                {
                    mesh.ExtractMaterials = true;
                }
            }

            NotifyMutated(rebuildTree: true);
            MeshExtractionRequested?.Invoke();
        };

        var extractTexBtn = new ArcButton { Content = "Extract Embedded Textures", Variant = ButtonVariant.Secondary, Size = ControlSize.Small };
        extractTexBtn.Click += (_, _) =>
        {
            for (var i = 0; i < settingsTargets.Length; i++)
            {
                if (settingsTargets[i] is MeshBakeSettings mesh)
                {
                    mesh.ExtractEmbeddedTextures = true;
                }
            }

            NotifyMutated(rebuildTree: true);
            MeshExtractionRequested?.Invoke();
        };

        row.Children.Add(extractMatBtn);
        row.Children.Add(extractTexBtn);

        const string key = "__MeshExtraction";
        var expanded = !_sectionExpandedStates.TryGetValue(key, out var stored) || stored;
        return StudioInspectorWidgets.CreateFlatCollapsibleSection("Sub-Asset Extraction", row, ArcIcons.Package, ArcDesignTokenKind.Accent, expanded, next => _sectionExpandedStates[key] = next);
    }

    private bool AppendSettingsObject(StackPanel parent, object[] targets, bool isRoot)
    {
        if (targets.Length == 0)
        {
            return false;
        }

        var type = targets[0].GetType();
        var props = type.GetProperties(BindingFlags.Instance | BindingFlags.Public);

        var scalarProps = new List<PropertyInfo>();
        var nestedProps = new List<PropertyInfo>();

        for (var i = 0; i < props.Length; i++)
        {
            var prop = props[i];
            if (!prop.CanRead || prop.GetIndexParameters().Length > 0)
            {
                continue;
            }

            if (isRoot && string.Equals(prop.Name, "Version", StringComparison.Ordinal))
            {
                continue;
            }

            if (prop.GetCustomAttribute<HideInInspectorAttribute>() != null)
            {
                continue;
            }

            if (!EvaluateShowWhenAny(targets, prop))
            {
                continue;
            }

            if (IsNestedSettingsObject(prop.PropertyType))
            {
                nestedProps.Add(prop);
            }
            else
            {
                scalarProps.Add(prop);
            }
        }

        var drawnAny = false;
        if (scalarProps.Count > 0)
        {
            var propStack = new StackPanel { Spacing = 6, Margin = isRoot ? new Thickness(12, 10) : new Thickness(0) };
            string? lastGroup = null;

            for (var i = 0; i < scalarProps.Count; i++)
            {
                var prop = scalarProps[i];
                var meta = InspectorPropertyMetadata.FromMember(prop, prop.PropertyType);
                var groupName = meta.GroupName;
                if (!string.IsNullOrEmpty(groupName) && !string.Equals(groupName, lastGroup, StringComparison.Ordinal))
                {
                    lastGroup = groupName;
                    propStack.Children.Add(StudioInspectorWidgets.CreateGroupHeader(groupName, new Thickness(0, i == 0 ? 0 : 6, 0, 2)));
                }

                if (meta.SpaceHeight > 0.0)
                {
                    propStack.Children.Add(new Border { Height = meta.SpaceHeight });
                }

                propStack.Children.Add(BuildPropertyRow(targets, prop, meta));
            }

            if (isRoot && nestedProps.Count > 0)
            {
                var rootBorder = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = propStack };
                ArcTokens.Bind(rootBorder, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);
                parent.Children.Add(rootBorder);
            }
            else
            {
                parent.Children.Add(propStack);
            }

            drawnAny = true;
        }

        for (var i = 0; i < nestedProps.Count; i++)
        {
            var nestedProp = nestedProps[i];
            var subTargets = new List<object>(targets.Length);
            for (var t = 0; t < targets.Length; t++)
            {
                var sub = nestedProp.GetValue(targets[t]);
                if (sub != null)
                {
                    subTargets.Add(sub);
                }
            }

            if (subTargets.Count == 0)
            {
                continue;
            }

            var headerLabel = nestedProp.GetCustomAttribute<InspectorNameAttribute>()?.Name ?? FormatDisplayName(nestedProp.Name);
            var nestedStack = new StackPanel { Spacing = 6, Margin = new Thickness(12, 8, 12, 10) };
            AppendSettingsObject(nestedStack, subTargets.ToArray(), isRoot: false);

            var key = nestedProp.Name;
            var expanded = !_sectionExpandedStates.TryGetValue(key, out var stored) || stored;
            parent.Children.Add(StudioInspectorWidgets.CreateFlatCollapsibleSection(headerLabel, nestedStack, ArcIcons.SlidersHorizontal, ArcDesignTokenKind.TextSecondary, expanded, next => _sectionExpandedStates[key] = next));
            drawnAny = true;
        }

        return drawnAny;
    }

    private static int GetSettingsVersion(IBakeSettings? settings)
    {
        if (settings == null)
        {
            return -1;
        }

        var prop = settings.GetType().GetProperty("Version", BindingFlags.Instance | BindingFlags.Public);
        if (prop != null && prop.PropertyType == typeof(int) && prop.GetValue(settings) is int version)
        {
            return version;
        }

        return -1;
    }

    private static bool EvaluateShowWhenAny(object[] targets, PropertyInfo prop)
    {
        var attrs = prop.GetCustomAttributes<ShowWhenAttribute>(inherit: true);
        var attrList = new List<ShowWhenAttribute>();
        foreach (var a in attrs)
        {
            attrList.Add(a);
        }

        if (attrList.Count == 0)
        {
            return true;
        }

        for (var t = 0; t < targets.Length; t++)
        {
            var target = targets[t];
            var type = target.GetType();
            var matchesAllForTarget = true;

            for (var i = 0; i < attrList.Count; i++)
            {
                var attr = attrList[i];
                object? depValue = null;
                var found = false;
                var depProp = type.GetProperty(attr.PropertyName, BindingFlags.Instance | BindingFlags.Public);
                if (depProp != null)
                {
                    depValue = depProp.GetValue(target);
                    found = true;
                }
                else
                {
                    var depField = type.GetField(attr.PropertyName, BindingFlags.Instance | BindingFlags.Public);
                    if (depField != null)
                    {
                        depValue = depField.GetValue(target);
                        found = true;
                    }
                }

                if (found && !InspectorPropertyMetadata.ValuesMatch(depValue, attr.Value))
                {
                    matchesAllForTarget = false;
                    break;
                }
            }

            if (matchesAllForTarget)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsNestedSettingsObject(Type type)
    {
        if (type.IsPrimitive || type.IsEnum || type.IsArray || type == typeof(string) || type == typeof(decimal))
        {
            return false;
        }

        if (typeof(IEnumerable).IsAssignableFrom(type))
        {
            return false;
        }

        if (type == typeof(float2) || type == typeof(float3) || type == typeof(float4) || type == typeof(int4)
            || type == typeof(Vector2) || type == typeof(Vector3) || type == typeof(Vector4)
            || type == typeof(Color32) || type == typeof(Color128))
        {
            return false;
        }

        return type.IsClass;
    }

    private static string FormatDisplayName(string name) => StudioInspectorWidgets.HumanizeIdentifier(name);
}
