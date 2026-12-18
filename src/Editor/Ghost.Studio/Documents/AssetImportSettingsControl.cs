using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Ghost.AssetForge.Core.Bakers;
using Ghost.AssetForge.Core.Models;
using Ghost.AssetForge.Core.Services;
using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Editor.Core.Services;
using Ghost.Studio.Controls;
using Ghost.Studio.Services;
using Misaki.HighPerformance.Mathematics;
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Reflection;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;

namespace Ghost.Studio.Documents;

/// <summary>
/// Reflection-driven multi-object editor for inspecting and editing <see cref="IBakeSettings"/>
/// across one or more <see cref="PendingImportItem"/> entries with mixed-value indicators and presets.
/// </summary>
public sealed class AssetImportSettingsControl : UserControl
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

    private Control BuildPropertyRow(object[] targets, PropertyInfo prop, InspectorPropertyMetadata meta)
    {
        var isReadOnly = !prop.CanWrite || meta.IsReadOnly;
        var label = string.IsNullOrEmpty(meta.DisplayName) ? FormatDisplayName(prop.Name) : meta.DisplayName;
        MultiAssetSettingsSession.TryGetSharedValue(targets, prop, out var val, out var isMixed);

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("42*,58*"), ColumnSpacing = 10 };
        var labelText = new TextBlock
        {
            Text = label,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ArcTokens.Bind(labelText, TextBlock.ForegroundProperty, isReadOnly ? ArcDesignTokenKind.TextMuted : ArcDesignTokenKind.TextSecondary);
        ToolTip.SetTip(labelText, string.IsNullOrEmpty(meta.Tooltip) ? prop.Name : $"{meta.Tooltip}\n[{prop.Name}]");
        Grid.SetColumn(labelText, 0);
        row.Children.Add(labelText);

        var editor = isReadOnly ? BuildReadOnlyControl(val, isMixed) : BuildEditableControl(targets, prop, val, isMixed, meta);
        Grid.SetColumn(editor, 1);
        row.Children.Add(editor);
        return row;
    }

    private Control BuildEditableControl(object[] targets, PropertyInfo prop, object? val, bool isMixed, InspectorPropertyMetadata meta)
    {
        var type = prop.PropertyType;

        if (type == typeof(bool))
        {
            var bVal = val is bool b && b;
            var cb = new Checkbox
            {
                IsChecked = isMixed ? null : bVal,
                VerticalAlignment = VerticalAlignment.Center,
            };
            cb.IsCheckedChanged += (_, _) =>
            {
                if (cb.IsChecked.HasValue)
                {
                    MultiAssetSettingsSession.SetValueOnTargets(targets, prop, cb.IsChecked.Value);
                    NotifyMutated(rebuildTree: true);
                }
            };
            return cb;
        }

        if ((type == typeof(int) || type == typeof(uint)) && meta.IsToggle)
        {
            var isUnsigned = type == typeof(uint);
            var cur = isUnsigned ? (val is uint uv && uv != 0) : (val is int iv && iv != 0);
            var cb = new Checkbox
            {
                IsChecked = isMixed ? null : cur,
                VerticalAlignment = VerticalAlignment.Center,
            };
            cb.IsCheckedChanged += (_, _) =>
            {
                if (cb.IsChecked.HasValue)
                {
                    var next = cb.IsChecked.Value;
                    MultiAssetSettingsSession.SetValueOnTargets(targets, prop, isUnsigned ? (next ? 1u : 0u) : (next ? 1 : 0));
                    NotifyMutated(rebuildTree: true);
                }
            };
            return cb;
        }

        if ((type == typeof(int) || type == typeof(uint)) && meta.EnumOptions is { Length: > 0 } enumOpts)
        {
            var isUnsigned = type == typeof(uint);
            var indices = new List<int>(enumOpts.Length);
            for (var i = 0; i < enumOpts.Length; i++)
            {
                indices.Add(i);
            }

            var curIdx = Math.Clamp(isUnsigned ? (val is uint uv ? (int)Math.Min(uv, int.MaxValue) : 0) : (val is int iv ? iv : 0), 0, enumOpts.Length - 1);
            var select = new Select
            {
                ItemsSource = indices,
                SelectedItem = isMixed ? null : curIdx,
                Placeholder = "— (Mixed)",
                Size = ControlSize.Small,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                TextSelector = v => v is int idx && idx >= 0 && idx < enumOpts.Length ? enumOpts[idx] : string.Empty,
            };
            select.SelectionChanged += (_, _) =>
            {
                if (select.SelectedItem is int nextIdx)
                {
                    MultiAssetSettingsSession.SetValueOnTargets(targets, prop, isUnsigned ? (uint)Math.Max(0, nextIdx) : nextIdx);
                    NotifyMutated(rebuildTree: true);
                }
            };
            return select;
        }

        if (type.IsEnum && val != null)
        {
            return WrapWithMixedBadgeIfNeeded(BuildEnumEditor(targets, prop, type, val, isMixed), isMixed && type.GetCustomAttribute<FlagsAttribute>() != null);
        }

        if (type == typeof(Color32) && val is Color32 c32)
        {
            var ctrl = StudioInspectorWidgets.CreateVectorOrColorRow(
                new float[] { c32.r, c32.g, c32.b, c32.a },
                new[] { "R", "G", "B", "A" },
                isColor: true,
                hasAlpha: true,
                arr =>
                {
                    MultiAssetSettingsSession.SetValueOnTargets(targets, prop, new Color32((byte)Math.Clamp(MathF.Round(arr[0]), 0.0f, 255.0f), (byte)Math.Clamp(MathF.Round(arr[1]), 0.0f, 255.0f), (byte)Math.Clamp(MathF.Round(arr[2]), 0.0f, 255.0f), (byte)Math.Clamp(MathF.Round(arr[3]), 0.0f, 255.0f)));
                    NotifyMutated();
                },
                isHdr: false,
                showAlphaChannel: meta.ShowAlpha,
                isByteColor: true,
                isDelayed: meta.IsDelayed);
            return WrapWithMixedBadgeIfNeeded(ctrl, isMixed);
        }

        if (type == typeof(Color128) && val is Color128 c128)
        {
            var ctrl = StudioInspectorWidgets.CreateVectorOrColorRow(
                new[] { c128.r, c128.g, c128.b, c128.a },
                new[] { "R", "G", "B", "A" },
                isColor: true,
                hasAlpha: true,
                arr =>
                {
                    MultiAssetSettingsSession.SetValueOnTargets(targets, prop, new Color128(arr[0], arr[1], arr[2], arr[3]));
                    NotifyMutated();
                },
                isHdr: meta.IsHdr,
                showAlphaChannel: meta.ShowAlpha,
                isByteColor: false,
                isDelayed: meta.IsDelayed);
            return WrapWithMixedBadgeIfNeeded(ctrl, isMixed);
        }

        if (type == typeof(byte) && val is byte byteVal)
        {
            var minB = meta.Min.HasValue ? Math.Clamp(meta.Min.Value, 0.0, 255.0) : (meta.HasSlider ? 0.0 : (double?)null);
            var maxB = meta.Max.HasValue ? Math.Clamp(meta.Max.Value, 0.0, 255.0) : (meta.HasSlider ? 255.0 : (double?)null);
            return WrapWithMixedBadgeIfNeeded(BuildNumericEditor(byteVal, minB, maxB, meta.HasSlider, meta.IsDelayed, isInteger: true,
                v => { MultiAssetSettingsSession.SetValueOnTargets(targets, prop, (byte)Math.Clamp(Math.Round(v), 0, 255)); NotifyMutated(); }), isMixed);
        }

        if (type == typeof(int) && val is int iVal)
        {
            return WrapWithMixedBadgeIfNeeded(BuildNumericEditor(iVal, meta.Min, meta.Max, meta.HasSlider, meta.IsDelayed, isInteger: true,
                v => { MultiAssetSettingsSession.SetValueOnTargets(targets, prop, (int)Math.Round(v)); NotifyMutated(rebuildTree: true); }), isMixed);
        }

        if (type == typeof(uint) && val is uint uVal)
        {
            return WrapWithMixedBadgeIfNeeded(BuildNumericEditor(uVal, Math.Max(0.0, meta.Min ?? 0.0), meta.Max, meta.HasSlider, meta.IsDelayed, isInteger: true,
                v => { MultiAssetSettingsSession.SetValueOnTargets(targets, prop, (uint)Math.Max(0.0, Math.Round(v))); NotifyMutated(rebuildTree: true); }), isMixed);
        }

        if (type == typeof(float) && val is float fVal)
        {
            return WrapWithMixedBadgeIfNeeded(BuildNumericEditor(fVal, meta.Min, meta.Max, meta.HasSlider, meta.IsDelayed, isInteger: false,
                v => { MultiAssetSettingsSession.SetValueOnTargets(targets, prop, (float)v); NotifyMutated(); }), isMixed);
        }

        if (type == typeof(double) && val is double dVal)
        {
            return WrapWithMixedBadgeIfNeeded(BuildNumericEditor(dVal, meta.Min, meta.Max, meta.HasSlider, meta.IsDelayed, isInteger: false,
                v => { MultiAssetSettingsSession.SetValueOnTargets(targets, prop, v); NotifyMutated(); }), isMixed);
        }

        if (type == typeof(float2) && val is float2 f2Val)
        {
            var cur = f2Val;
            var ctrl = StudioInspectorWidgets.CreateVectorOrColorRow(new[] { cur.x, cur.y }, new[] { "X", "Y" }, isColor: false, hasAlpha: false, arr =>
            {
                MultiAssetSettingsSession.SetValueOnTargets(targets, prop, new float2(arr[0], arr[1]));
                NotifyMutated();
            }, isDelayed: meta.IsDelayed);
            return WrapWithMixedBadgeIfNeeded(ctrl, isMixed);
        }

        if (type == typeof(float3) && val is float3 f3Val)
        {
            var cur = f3Val;
            var ctrl = StudioInspectorWidgets.CreateVectorOrColorRow(new[] { cur.x, cur.y, cur.z }, new[] { "X", "Y", "Z" }, meta.IsColor, hasAlpha: false, arr =>
            {
                MultiAssetSettingsSession.SetValueOnTargets(targets, prop, new float3(arr[0], arr[1], arr[2]));
                NotifyMutated();
            }, meta.IsHdr, meta.ShowAlpha, isByteColor: false, isDelayed: meta.IsDelayed);
            return WrapWithMixedBadgeIfNeeded(ctrl, isMixed);
        }

        if (type == typeof(float4) && val is float4 f4Val)
        {
            var cur = f4Val;
            var ctrl = StudioInspectorWidgets.CreateVectorOrColorRow(new[] { cur.x, cur.y, cur.z, cur.w }, new[] { "X", "Y", "Z", "W" }, meta.IsColor, hasAlpha: true, arr =>
            {
                MultiAssetSettingsSession.SetValueOnTargets(targets, prop, new float4(arr[0], arr[1], arr[2], arr[3]));
                NotifyMutated();
            }, meta.IsHdr, meta.ShowAlpha, isByteColor: false, isDelayed: meta.IsDelayed);
            return WrapWithMixedBadgeIfNeeded(ctrl, isMixed);
        }

        if (type == typeof(int4) && val is int4 i4Val)
        {
            var arr = new[] { i4Val.x, i4Val.y, i4Val.z, i4Val.w };
            var axisLabels = new[] { "X", "Y", "Z", "W" };
            var axisColors = new[] { StudioInspectorWidgets.AxisXColor, StudioInspectorWidgets.AxisYColor, StudioInspectorWidgets.AxisZColor, StudioInspectorWidgets.AxisWColor };
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*,*"), ColumnSpacing = 4 };
            for (var c = 0; c < 4; c++)
            {
                var idx = c;
                var scrub = new ScrubInput
                {
                    Size = ControlSize.Small,
                    Step = 1,
                    FineStep = 1,
                    CoarseStep = 10,
                    Precision = 0,
                    PixelsPerStep = 4,
                    Value = arr[idx],
                    Label = StudioInspectorWidgets.CreateAxisHandleContent(axisLabels[idx], axisColors[idx]),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                };
                scrub.ValueChanged += (_, e) =>
                {
                    if (e.ChangeSource == ScrubInputChangeSource.Programmatic)
                    {
                        return;
                    }

                    arr[idx] = (int)Math.Round(e.NewValue);
                    MultiAssetSettingsSession.SetValueOnTargets(targets, prop, new int4(arr[0], arr[1], arr[2], arr[3]));
                    NotifyMutated();
                };
                Grid.SetColumn(scrub, idx);
                grid.Children.Add(scrub);
            }

            return WrapWithMixedBadgeIfNeeded(grid, isMixed);
        }

        if (type == typeof(string))
        {
            var textVal = isMixed ? string.Empty : (val as string ?? string.Empty);
            if (meta.MultilineLines > 0)
            {
                var textarea = new Textarea
                {
                    IsLabelVisible = false,
                    Size = ControlSize.Small,
                    FrameMinHeight = meta.MultilineLines * 20 + 16,
                    Text = textVal,
                    Placeholder = isMixed ? "— (Mixed)" : string.Empty,
                };
                if (meta.IsDelayed)
                {
                    textarea.LostFocus += (_, _) =>
                    {
                        MultiAssetSettingsSession.SetValueOnTargets(targets, prop, textarea.Text ?? string.Empty);
                        NotifyMutated();
                    };
                }
                else
                {
                    textarea.TextChanged += (_, _) =>
                    {
                        MultiAssetSettingsSession.SetValueOnTargets(targets, prop, textarea.Text ?? string.Empty);
                        NotifyMutated();
                    };
                }

                return textarea;
            }

            var box = new Input
            {
                IsLabelVisible = false,
                Size = ControlSize.Small,
                Text = textVal,
                Placeholder = isMixed ? "— (Mixed)" : string.Empty,
            };
            if (meta.IsDelayed)
            {
                box.KeyDown += (_, e) =>
                {
                    if (e.Key == Key.Enter)
                    {
                        MultiAssetSettingsSession.SetValueOnTargets(targets, prop, box.Text ?? string.Empty);
                        NotifyMutated();
                        e.Handled = true;
                    }
                };
                box.LostFocus += (_, _) =>
                {
                    MultiAssetSettingsSession.SetValueOnTargets(targets, prop, box.Text ?? string.Empty);
                    NotifyMutated();
                };
            }
            else
            {
                box.TextChanged += (_, _) =>
                {
                    MultiAssetSettingsSession.SetValueOnTargets(targets, prop, box.Text ?? string.Empty);
                    NotifyMutated();
                };
            }

            return box;
        }

        if (type == typeof(string[]))
        {
            if (isMixed)
            {
                return BuildReadOnlyControl(null, isMixed: true);
            }

            return BuildStringArrayEditor(targets, prop, val as string[]);
        }

        if (val is IDictionary<string, Guid> guidDict)
        {
            if (targets.Length > 1 && isMixed)
            {
                return new TextBlock
                {
                    Text = "— (Mixed; select 1 mesh to edit)",
                    FontSize = 11,
                    Opacity = 0.65,
                    VerticalAlignment = VerticalAlignment.Center,
                };
            }

            return BuildGuidDictionaryEditor(guidDict);
        }

        return BuildReadOnlyControl(val, isMixed);
    }

    private static Control WrapWithMixedBadgeIfNeeded(Control editor, bool isMixed)
    {
        if (!isMixed)
        {
            return editor;
        }

        var badgeText = new TextBlock
        {
            Text = "Mixed",
            FontSize = 10,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(badgeText, TextBlock.ForegroundProperty, ArcDesignTokenKind.Warning);

        var badge = new Border
        {
            Padding = new Thickness(5, 1),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = badgeText,
        };
        ArcTokens.Bind(badge, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        ArcTokens.Bind(badge, Border.BorderBrushProperty, ArcDesignTokenKind.Warning);
        ArcTokens.Bind(badge, Border.CornerRadiusProperty, ArcDesignTokenKind.RadiusControl);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 6 };
        Grid.SetColumn(badge, 0);
        Grid.SetColumn(editor, 1);
        grid.Children.Add(badge);
        grid.Children.Add(editor);
        return grid;
    }

    private Control BuildNumericEditor(double initialValue, double? min, double? max, bool hasSlider, bool isDelayed, bool isInteger, Action<double> onChanged)
    {
        var hasBoundedRange = hasSlider && min.HasValue && max.HasValue && max.Value > min.Value;
        if (hasBoundedRange)
        {
            return StudioInspectorWidgets.CreateBoundedSliderControl(
                initialValue, min!.Value, max!.Value, isInteger, isDelayed, null,
                v => onChanged(v),
                (_, endVal) => onChanged(endVal));
        }

        var step = isInteger ? 1.0 : 0.05;
        var scrub = new ScrubInput
        {
            Size = ControlSize.Small,
            Minimum = min ?? double.NegativeInfinity,
            Maximum = max ?? double.PositiveInfinity,
            Step = step,
            FineStep = isInteger ? 1.0 : step * 0.1,
            CoarseStep = step * 10.0,
            Precision = isInteger ? 0 : 4,
            PixelsPerStep = isInteger ? 4 : 2,
            Value = initialValue,
            Label = StudioInspectorWidgets.CreateAxisHandleContent(null, null),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        if (isDelayed)
        {
            scrub.ValueCommitted += (_, e) => onChanged(isInteger ? Math.Round(e.NewValue) : e.NewValue);
        }
        else
        {
            scrub.ValueChanged += (_, e) =>
            {
                if (e.ChangeSource == ScrubInputChangeSource.Programmatic)
                {
                    return;
                }

                onChanged(isInteger ? Math.Round(e.NewValue) : e.NewValue);
            };
        }

        return scrub;
    }

    private Control BuildEnumEditor(object[] targets, PropertyInfo prop, Type enumType, object val, bool isMixed)
    {
        if (enumType.GetCustomAttribute<FlagsAttribute>() != null)
        {
            var raw = Convert.ToUInt64(val);
            var labelText = new TextBlock
            {
                Text = isMixed ? "— (Mixed)" : (raw == 0 ? "None" : val.ToString() ?? string.Empty),
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var chevronGlyph = new ArcGlyph { Data = ArcIcons.ChevronDown, Size = 11, VerticalAlignment = VerticalAlignment.Center };
            ArcTokens.Bind(chevronGlyph, ArcGlyph.ForegroundProperty, ArcDesignTokenKind.TextMuted);

            var contentGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
            Grid.SetColumn(labelText, 0);
            Grid.SetColumn(chevronGlyph, 1);
            contentGrid.Children.Add(labelText);
            contentGrid.Children.Add(chevronGlyph);

            var previewBtn = new ArcButton
            {
                Content = contentGrid,
                Variant = ButtonVariant.Secondary,
                Size = ControlSize.Small,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(8, 0),
            };

            var panel = new StackPanel { Spacing = 2, Width = 220, Margin = new Thickness(4) };
            var names = Enum.GetNames(enumType);
            var values = Enum.GetValues(enumType);
            for (var i = 0; i < values.Length; i++)
            {
                var flagVal = Convert.ToUInt64(values.GetValue(i)!);
                if (flagVal == 0)
                {
                    continue;
                }

                var flagName = names[i];
                var cb = new Checkbox { Content = FormatDisplayName(flagName), IsChecked = (raw & flagVal) == flagVal, MinHeight = 24 };
                cb.IsCheckedChanged += (_, _) =>
                {
                    raw = cb.IsChecked == true ? (raw | flagVal) : (raw & ~flagVal);
                    var boxed = Enum.ToObject(enumType, raw);
                    MultiAssetSettingsSession.SetValueOnTargets(targets, prop, boxed);
                    labelText.Text = raw == 0 ? "None" : boxed.ToString() ?? string.Empty;
                    NotifyMutated();
                };
                panel.Children.Add(cb);
            }

            var popover = new Popover
            {
                Placement = PopoverPlacement.Bottom,
                Alignment = PopoverAlignment.Start,
                TriggerMode = PopoverTriggerMode.Click,
                Content = panel,
            };
            Popover.SetAttach(previewBtn, popover);
            return previewBtn;
        }

        var items = new List<object>();
        foreach (var v in Enum.GetValues(enumType))
        {
            if (v != null)
            {
                items.Add(v);
            }
        }

        var combo = new Select
        {
            ItemsSource = items,
            SelectedItem = isMixed ? null : val,
            Placeholder = "— (Mixed)",
            Size = ControlSize.Small,
            MinWidth = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            TextSelector = v => v == null ? string.Empty : FormatDisplayName(v.ToString() ?? string.Empty),
        };
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem != null)
            {
                MultiAssetSettingsSession.SetValueOnTargets(targets, prop, combo.SelectedItem);
                NotifyMutated(rebuildTree: true);
            }
        };
        return combo;
    }

    private Control BuildStringArrayEditor(object[] targets, PropertyInfo prop, string[]? array)
    {
        var items = array ?? Array.Empty<string>();
        var stack = new StackPanel { Spacing = 4 };

        var addBtn = new ArcButton { Content = $"+ Add ({items.Length})", Variant = ButtonVariant.Secondary, Size = ControlSize.Small, HorizontalAlignment = HorizontalAlignment.Left };
        addBtn.Click += (_, _) =>
        {
            var expanded = new string[items.Length + 1];
            Array.Copy(items, expanded, items.Length);
            expanded[items.Length] = string.Empty;
            MultiAssetSettingsSession.SetValueOnTargets(targets, prop, expanded);
            NotifyMutated(rebuildTree: true);
        };
        stack.Children.Add(addBtn);

        for (var i = 0; i < items.Length; i++)
        {
            var idx = i;
            var itemRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 4 };
            var tb = new Input { IsLabelVisible = false, Size = ControlSize.Small, Text = items[idx] ?? string.Empty };
            tb.TextChanged += (_, _) =>
            {
                var updated = (string[])items.Clone();
                updated[idx] = tb.Text ?? string.Empty;
                MultiAssetSettingsSession.SetValueOnTargets(targets, prop, updated);
                items = updated;
                NotifyMutated();
            };

            var delBtn = new ArcButton
            {
                Variant = ButtonVariant.Ghost,
                Size = ControlSize.Small,
                Width = 24,
                Height = 24,
                Padding = new Thickness(0),
                Content = new ArcGlyph { Data = ArcIcons.X, Size = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            ToolTip.SetTip(delBtn, "Remove");
            delBtn.Click += (_, _) =>
            {
                var list = new List<string>(items);
                if (idx < list.Count)
                {
                    list.RemoveAt(idx);
                    MultiAssetSettingsSession.SetValueOnTargets(targets, prop, list.ToArray());
                    NotifyMutated(rebuildTree: true);
                }
            };

            Grid.SetColumn(tb, 0);
            Grid.SetColumn(delBtn, 1);
            itemRow.Children.Add(tb);
            itemRow.Children.Add(delBtn);
            stack.Children.Add(itemRow);
        }

        return stack;
    }

    private Control BuildGuidDictionaryEditor(IDictionary<string, Guid> dict)
    {
        var stack = new StackPanel { Spacing = 4 };

        var addRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 4 };
        var slotBox = new Input { IsLabelVisible = false, Size = ControlSize.Small, Text = _newRemapSlotName, Placeholder = "Material slot name" };
        var addBtn = new ArcButton { Content = "+ Add", Variant = ButtonVariant.Secondary, Size = ControlSize.Small };

        void UpdateAddEnabled()
        {
            var trimmed = slotBox.Text?.Trim() ?? string.Empty;
            _newRemapSlotName = slotBox.Text ?? string.Empty;
            addBtn.IsEnabled = !string.IsNullOrEmpty(trimmed) && !dict.ContainsKey(trimmed);
        }

        slotBox.TextChanged += (_, _) => UpdateAddEnabled();
        UpdateAddEnabled();

        addBtn.Click += (_, _) =>
        {
            var trimmed = slotBox.Text?.Trim() ?? string.Empty;
            if (!string.IsNullOrEmpty(trimmed) && !dict.ContainsKey(trimmed))
            {
                dict[trimmed] = Guid.Empty;
                _newRemapSlotName = string.Empty;
                NotifyMutated(rebuildTree: true);
            }
        };

        Grid.SetColumn(slotBox, 0);
        Grid.SetColumn(addBtn, 1);
        addRow.Children.Add(slotBox);
        addRow.Children.Add(addBtn);
        stack.Children.Add(addRow);

        if (dict.Count == 0)
        {
            stack.Children.Add(new TextBlock { Text = "No slot overrides", FontSize = 11, Opacity = 0.55 });
            return stack;
        }

        var keys = new List<string>(dict.Keys);
        keys.Sort(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < keys.Count; i++)
        {
            var key = keys[i];
            var entryStack = new StackPanel { Spacing = 2 };
            entryStack.Children.Add(new TextBlock { Text = key, FontSize = 11, FontWeight = FontWeight.SemiBold, Opacity = 0.85 });

            var entryRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 4 };
            var picker = new AssetPickerControl
            {
                Workspace = _workspace,
                ExpectedAssetType = AssetType.Material,
                SelectedGuid = dict[key],
            };
            picker.AssetChanged += nextGuid =>
            {
                dict[key] = nextGuid;
                NotifyMutated();
            };

            var delBtn = new ArcButton
            {
                Variant = ButtonVariant.Ghost,
                Size = ControlSize.Small,
                Width = 24,
                Height = 24,
                Padding = new Thickness(0),
                Content = new ArcGlyph { Data = ArcIcons.X, Size = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            ToolTip.SetTip(delBtn, "Remove");
            delBtn.Click += (_, _) =>
            {
                dict.Remove(key);
                NotifyMutated(rebuildTree: true);
            };

            Grid.SetColumn(picker, 0);
            Grid.SetColumn(delBtn, 1);
            entryRow.Children.Add(picker);
            entryRow.Children.Add(delBtn);

            entryStack.Children.Add(entryRow);
            stack.Children.Add(entryStack);
        }

        return stack;
    }

    private static Control BuildReadOnlyControl(object? val, bool isMixed)
    {
        string text;
        if (isMixed)
        {
            text = "— (Mixed)";
        }
        else if (val == null)
        {
            text = "<null>";
        }
        else if (val is IDictionary dict)
        {
            text = $"{dict.Count} entry/entries";
        }
        else
        {
            text = val.ToString() ?? string.Empty;
        }

        return new TextBlock
        {
            Text = text,
            FontSize = 11,
            Opacity = 0.72,
            VerticalAlignment = VerticalAlignment.Center,
            FontFamily = new FontFamily("JetBrainsMono NFM, Consolas, Monospace"),
        };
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
