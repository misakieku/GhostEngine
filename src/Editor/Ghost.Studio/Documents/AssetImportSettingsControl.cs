using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Ghost.AssetForge.Core.Bakers;
using Ghost.AssetForge.Core.Models;
using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Studio.Controls;
using Ghost.Studio.Services;
using Misaki.HighPerformance.Mathematics;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using ArcButton = TKCode.Arc.Button;
using ArcSlider = TKCode.Arc.Slider;

namespace Ghost.Studio.Documents;

/// <summary>
/// Reflection-driven document editor for inspecting and editing an asset's <see cref="IBakeSettings"/>
/// stored in its <c>.meta</c> file, then applying and queueing async reimport bakes.
/// </summary>
public sealed class AssetImportSettingsControl : UserControl, IAssetDocumentTab
{
    private readonly StudioWorkspaceContext _workspace;
    private readonly TextBlock _headerTitle;
    private readonly TextBlock _headerPath;
    private readonly TextBlock _headerMetaInfo;
    private readonly StackPanel _bodyContent;
    private readonly ArcButton _revertBtn;
    private readonly ArcButton _applyBtn;
    private readonly TextBlock _statusText;

    private readonly Dictionary<string, bool> _sectionExpandedStates = new Dictionary<string, bool>(StringComparer.Ordinal);
    private string _assetFilePath = string.Empty;
    private string _displayRelativePath = string.Empty;
    private AssetMetadata? _editingMetadata;
    private string _baselineJson = string.Empty;
    private string _statusMessage = string.Empty;
    private string _newRemapSlotName = string.Empty;

    public string AssetPath => _assetFilePath;

    public string DisplayTitle => string.IsNullOrEmpty(_assetFilePath) ? "Import Settings" : $"{Path.GetFileName(_assetFilePath)} (Import)";

    public bool IsDirty => _editingMetadata != null
        && !string.Equals(_workspace.ProjectService.SerializeMetadata(_editingMetadata), _baselineJson, StringComparison.Ordinal);

    public event Action? DirtyStateChanged;

    public AssetImportSettingsControl(StudioWorkspaceContext workspace)
    {
        _workspace = workspace;

        _headerTitle = new TextBlock { FontSize = 14, FontWeight = FontWeight.SemiBold };
        _headerPath = new TextBlock { FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis };
        _headerMetaInfo = new TextBlock { FontSize = 11, FontFamily = new FontFamily("JetBrainsMono NFM, Consolas, Monospace") };
        ArcTokens.Bind(_headerPath, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);
        ArcTokens.Bind(_headerMetaInfo, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);

        var headerStack = new StackPanel { Spacing = 2, Margin = new Thickness(12, 10, 12, 8) };
        headerStack.Children.Add(_headerTitle);
        headerStack.Children.Add(_headerPath);
        headerStack.Children.Add(_headerMetaInfo);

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

        var resetBtn = new ArcButton { Content = "Reset Defaults", Variant = ButtonVariant.Ghost, Size = ControlSize.Small };
        resetBtn.Click += (_, _) => HandleResetDefaults();

        _revertBtn = new ArcButton { Content = "Revert", Variant = ButtonVariant.Secondary, Size = ControlSize.Small };
        _revertBtn.Click += (_, _) => Revert();

        _applyBtn = new ArcButton { Content = "Apply", Variant = ButtonVariant.Secondary, Size = ControlSize.Small };
        _applyBtn.Click += (_, _) => Save();

        var applyReimportBtn = new ArcButton { Content = "Apply & Reimport", Variant = ButtonVariant.Primary, Size = ControlSize.Small };
        applyReimportBtn.Click += (_, _) => HandleApplyAndReimport();

        var footerButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        footerButtons.Children.Add(resetBtn);
        footerButtons.Children.Add(_revertBtn);
        footerButtons.Children.Add(_applyBtn);
        footerButtons.Children.Add(applyReimportBtn);

        _statusText = new TextBlock { FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
        ArcTokens.Bind(_statusText, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);

        var footerStack = new StackPanel { Spacing = 4, Margin = new Thickness(12, 8) };
        footerStack.Children.Add(footerButtons);
        footerStack.Children.Add(_statusText);

        var footerBorder = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = footerStack };
        ArcTokens.Bind(footerBorder, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        ArcTokens.Bind(footerBorder, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);

        var dock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(headerBorder, global::Avalonia.Controls.Dock.Top);
        DockPanel.SetDock(footerBorder, global::Avalonia.Controls.Dock.Bottom);
        dock.Children.Add(headerBorder);
        dock.Children.Add(footerBorder);
        dock.Children.Add(bodyScroll);

        Content = dock;
        ArcTokens.Bind(this, BackgroundProperty, ArcDesignTokenKind.Surface);
    }

    public AssetImportSettingsControl(string assetPath, StudioWorkspaceContext workspace)
        : this(workspace)
    {
        OpenForAsset(assetPath);
    }

    public bool OpenForAsset(string assetFilePath)
    {
        if (string.IsNullOrWhiteSpace(assetFilePath) || !File.Exists(assetFilePath))
        {
            return false;
        }

        var fullPath = Path.GetFullPath(assetFilePath);
        var loaded = _workspace.ProjectService.GetOrCreateMetadata(fullPath);
        if (loaded == null || loaded.Settings == null)
        {
            return false;
        }

        var json = _workspace.ProjectService.SerializeMetadata(loaded);
        var workingCopy = _workspace.ProjectService.DeserializeMetadata(json);
        if (workingCopy == null)
        {
            return false;
        }

        _assetFilePath = fullPath;
        _displayRelativePath = ComputeDisplayPath(fullPath);
        _editingMetadata = workingCopy;
        _baselineJson = json;
        _statusMessage = string.Empty;
        _newRemapSlotName = string.Empty;

        RebuildUI();
        return true;
    }

    public void Clear()
    {
        _assetFilePath = string.Empty;
        _displayRelativePath = string.Empty;
        _editingMetadata = null;
        _baselineJson = string.Empty;
        _statusMessage = string.Empty;
        _newRemapSlotName = string.Empty;
        _bodyContent.Children.Clear();
        UpdateHeaderAndFooter();
    }

    public bool Save()
    {
        if (_editingMetadata == null || string.IsNullOrEmpty(_assetFilePath))
        {
            return false;
        }

        try
        {
            SaveMetadataToDisk();
            _statusMessage = "Saved .meta settings.";
            UpdateHeaderAndFooter();
            DirtyStateChanged?.Invoke();
            return true;
        }
        catch (Exception ex)
        {
            _statusMessage = $"Save failed: {ex.Message}";
            Logger.Error($"Failed to save import settings '{_assetFilePath}': {ex.Message}");
            UpdateHeaderAndFooter();
            return false;
        }
    }

    public void Revert()
    {
        if (string.IsNullOrEmpty(_baselineJson))
        {
            return;
        }

        var reverted = _workspace.ProjectService.DeserializeMetadata(_baselineJson);
        if (reverted != null)
        {
            _editingMetadata = reverted;
            _statusMessage = "Reverted unsaved changes.";
            RebuildUI();
            DirtyStateChanged?.Invoke();
        }
    }

    private void HandleResetDefaults()
    {
        if (_editingMetadata == null || string.IsNullOrEmpty(_assetFilePath))
        {
            return;
        }

        var ext = Path.GetExtension(_assetFilePath);
        var defaults = _workspace.ProjectService.BakerRegistry.CreateDefaultSettings(ext);
        if (defaults != null)
        {
            _editingMetadata = _editingMetadata with { Settings = defaults };
            _statusMessage = "Reset to baker defaults (not yet applied).";
            RebuildUI();
            DirtyStateChanged?.Invoke();
        }
    }

    private void HandleApplyAndReimport()
    {
        if (_editingMetadata == null || string.IsNullOrEmpty(_assetFilePath))
        {
            return;
        }

        if (IsDirty || !File.Exists(_assetFilePath + ".meta"))
        {
            SaveMetadataToDisk();
        }

        _workspace.AssetImportService?.EnqueueReimport(_assetFilePath, forceRebake: true);
        _statusMessage = "Queued async reimport...";
        UpdateHeaderAndFooter();
        DirtyStateChanged?.Invoke();
    }

    private void SaveMetadataToDisk()
    {
        if (_editingMetadata == null)
        {
            return;
        }

        var metaPath = _assetFilePath + ".meta";
        _workspace.ProjectService.SaveMetadata(metaPath, _editingMetadata);
        _baselineJson = _workspace.ProjectService.SerializeMetadata(_editingMetadata);
    }

    private void NotifySettingMutated(bool rebuildTree = false)
    {
        UpdateHeaderAndFooter();
        DirtyStateChanged?.Invoke();
        if (rebuildTree)
        {
            RebuildUI();
        }
    }

    private void UpdateHeaderAndFooter()
    {
        var dirty = IsDirty;
        if (_editingMetadata == null)
        {
            _headerTitle.Text = "Import Settings";
            _headerPath.Text = string.Empty;
            _headerMetaInfo.Text = string.Empty;
            _revertBtn.IsEnabled = false;
            _applyBtn.IsEnabled = false;
            _statusText.Text = _statusMessage;
            return;
        }

        var fileName = Path.GetFileName(_assetFilePath);
        _headerTitle.Text = dirty ? $"{fileName} *" : fileName;
        _headerPath.Text = _displayRelativePath;
        var version = GetSettingsVersion(_editingMetadata.Settings);
        _headerMetaInfo.Text = version >= 0
            ? $"Type: {_editingMetadata.Type}  |  v{version}  |  {_editingMetadata.Id:D}"
            : $"Type: {_editingMetadata.Type}  |  {_editingMetadata.Id:D}";

        _revertBtn.IsEnabled = dirty;
        _applyBtn.IsEnabled = dirty;
        _statusText.Text = _statusMessage;
    }

    private void RebuildUI()
    {
        _bodyContent.Children.Clear();
        UpdateHeaderAndFooter();

        if (_editingMetadata?.Settings == null)
        {
            _bodyContent.Children.Add(new EmptyState
            {
                Margin = new Thickness(16, 32),
                Icon = new ArcGlyph { Data = ArcIcons.SlidersHorizontal, Size = 22 },
                Title = "No Import Settings",
                Description = "This asset has no configurable bake settings.",
            });
            return;
        }

        if (_editingMetadata.Settings is MeshBakeSettings meshSettings)
        {
            _bodyContent.Children.Add(BuildMeshExtractionSection(meshSettings));
        }

        var drawnAny = AppendSettingsObject(_bodyContent, _editingMetadata.Settings, isRoot: true);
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

    private Control BuildMeshExtractionSection(MeshBakeSettings meshSettings)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(12, 8, 12, 10) };
        var extractMatBtn = new ArcButton { Content = "Extract Materials", Variant = ButtonVariant.Secondary, Size = ControlSize.Small };
        extractMatBtn.Click += (_, _) =>
        {
            meshSettings.ExtractMaterials = true;
            SaveMetadataToDisk();
            _workspace.AssetImportService?.EnqueueReimport(_assetFilePath, forceRebake: true);
            _statusMessage = "Queued material (.gmat) extraction and reimport...";
            RebuildUI();
            DirtyStateChanged?.Invoke();
        };

        var extractTexBtn = new ArcButton { Content = "Extract Embedded Textures", Variant = ButtonVariant.Secondary, Size = ControlSize.Small };
        extractTexBtn.Click += (_, _) =>
        {
            meshSettings.ExtractEmbeddedTextures = true;
            SaveMetadataToDisk();
            _workspace.AssetImportService?.EnqueueReimport(_assetFilePath, forceRebake: true);
            _statusMessage = "Queued embedded texture extraction and reimport...";
            RebuildUI();
            DirtyStateChanged?.Invoke();
        };

        row.Children.Add(extractMatBtn);
        row.Children.Add(extractTexBtn);

        const string key = "__MeshExtraction";
        var expanded = !_sectionExpandedStates.TryGetValue(key, out var stored) || stored;
        return StudioInspectorWidgets.CreateFlatCollapsibleSection("Sub-Asset Extraction", row, ArcIcons.Package, ArcDesignTokenKind.Accent, expanded, next => _sectionExpandedStates[key] = next);
    }

    private bool AppendSettingsObject(StackPanel parent, object target, bool isRoot)
    {
        var type = target.GetType();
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

            if (!EvaluateShowWhen(target, prop))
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

                propStack.Children.Add(BuildPropertyRow(target, prop, meta));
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
            var nestedObj = nestedProp.GetValue(target);
            if (nestedObj == null)
            {
                continue;
            }

            var headerLabel = nestedProp.GetCustomAttribute<InspectorNameAttribute>()?.Name ?? FormatDisplayName(nestedProp.Name);
            var nestedStack = new StackPanel { Spacing = 6, Margin = new Thickness(12, 8, 12, 10) };
            AppendSettingsObject(nestedStack, nestedObj, isRoot: false);

            var key = nestedProp.Name;
            var expanded = !_sectionExpandedStates.TryGetValue(key, out var stored) || stored;
            parent.Children.Add(StudioInspectorWidgets.CreateFlatCollapsibleSection(headerLabel, nestedStack, ArcIcons.SlidersHorizontal, ArcDesignTokenKind.TextSecondary, expanded, next => _sectionExpandedStates[key] = next));
            drawnAny = true;
        }

        return drawnAny;
    }

    private Control BuildPropertyRow(object target, PropertyInfo prop, InspectorPropertyMetadata meta)
    {
        var isReadOnly = !prop.CanWrite || meta.IsReadOnly;
        var label = string.IsNullOrEmpty(meta.DisplayName) ? FormatDisplayName(prop.Name) : meta.DisplayName;
        var val = prop.GetValue(target);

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

        var editor = isReadOnly ? BuildReadOnlyControl(val) : BuildEditableControl(target, prop, val, meta);
        Grid.SetColumn(editor, 1);
        row.Children.Add(editor);
        return row;
    }

    private Control BuildEditableControl(object target, PropertyInfo prop, object? val, InspectorPropertyMetadata meta)
    {
        var type = prop.PropertyType;

        if (type == typeof(Color32) && val is Color32 c32)
        {
            return StudioInspectorWidgets.CreateVectorOrColorRow(
                new float[] { c32.r, c32.g, c32.b, c32.a },
                new[] { "R", "G", "B", "A" },
                isColor: true,
                hasAlpha: true,
                arr =>
                {
                    prop.SetValue(target, new Color32((byte)Math.Clamp(MathF.Round(arr[0]), 0.0f, 255.0f), (byte)Math.Clamp(MathF.Round(arr[1]), 0.0f, 255.0f), (byte)Math.Clamp(MathF.Round(arr[2]), 0.0f, 255.0f), (byte)Math.Clamp(MathF.Round(arr[3]), 0.0f, 255.0f)));
                    NotifySettingMutated();
                },
                isHdr: false,
                showAlphaChannel: meta.ShowAlpha,
                isByteColor: true,
                isDelayed: meta.IsDelayed);
        }

        if (type == typeof(Color128) && val is Color128 c128)
        {
            return StudioInspectorWidgets.CreateVectorOrColorRow(
                new[] { c128.r, c128.g, c128.b, c128.a },
                new[] { "R", "G", "B", "A" },
                isColor: true,
                hasAlpha: true,
                arr =>
                {
                    prop.SetValue(target, new Color128(arr[0], arr[1], arr[2], arr[3]));
                    NotifySettingMutated();
                },
                isHdr: meta.IsHdr,
                showAlphaChannel: meta.ShowAlpha,
                isByteColor: false,
                isDelayed: meta.IsDelayed);
        }

        if (type == typeof(bool) && val is bool bVal)
        {
            var cb = new Checkbox { IsChecked = bVal, VerticalAlignment = VerticalAlignment.Center };
            cb.IsCheckedChanged += (_, _) =>
            {
                prop.SetValue(target, cb.IsChecked == true);
                NotifySettingMutated(rebuildTree: true);
            };
            return cb;
        }

        if ((type == typeof(int) || type == typeof(uint)) && meta.IsToggle)
        {
            var isUnsigned = type == typeof(uint);
            var cur = isUnsigned ? (val is uint uv && uv != 0) : (val is int iv && iv != 0);
            var cb = new Checkbox { IsChecked = cur, VerticalAlignment = VerticalAlignment.Center };
            cb.IsCheckedChanged += (_, _) =>
            {
                var next = cb.IsChecked == true;
                prop.SetValue(target, isUnsigned ? (next ? 1u : 0u) : (next ? 1 : 0));
                NotifySettingMutated(rebuildTree: true);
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
                SelectedItem = curIdx,
                Size = ControlSize.Small,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                TextSelector = v => v is int idx && idx >= 0 && idx < enumOpts.Length ? enumOpts[idx] : string.Empty,
            };
            select.SelectionChanged += (_, _) =>
            {
                if (select.SelectedItem is int nextIdx)
                {
                    prop.SetValue(target, isUnsigned ? (uint)Math.Max(0, nextIdx) : nextIdx);
                    NotifySettingMutated(rebuildTree: true);
                }
            };
            return select;
        }

        if (type == typeof(byte) && val is byte byteVal)
        {
            var minB = meta.Min.HasValue ? Math.Clamp(meta.Min.Value, 0.0, 255.0) : (meta.HasSlider ? 0.0 : (double?)null);
            var maxB = meta.Max.HasValue ? Math.Clamp(meta.Max.Value, 0.0, 255.0) : (meta.HasSlider ? 255.0 : (double?)null);
            return BuildNumericEditor(byteVal, minB, maxB, meta.HasSlider, meta.IsDelayed, isInteger: true,
                v => { prop.SetValue(target, (byte)Math.Clamp(Math.Round(v), 0, 255)); NotifySettingMutated(); });
        }

        if (type == typeof(int) && val is int iVal)
        {
            return BuildNumericEditor(iVal, meta.Min, meta.Max, meta.HasSlider, meta.IsDelayed, isInteger: true,
                v => { prop.SetValue(target, (int)Math.Round(v)); NotifySettingMutated(rebuildTree: true); });
        }

        if (type == typeof(uint) && val is uint uVal)
        {
            return BuildNumericEditor(uVal, Math.Max(0.0, meta.Min ?? 0.0), meta.Max, meta.HasSlider, meta.IsDelayed, isInteger: true,
                v => { prop.SetValue(target, (uint)Math.Max(0.0, Math.Round(v))); NotifySettingMutated(rebuildTree: true); });
        }

        if (type == typeof(float) && val is float fVal)
        {
            return BuildNumericEditor(fVal, meta.Min, meta.Max, meta.HasSlider, meta.IsDelayed, isInteger: false,
                v => { prop.SetValue(target, (float)v); NotifySettingMutated(); });
        }

        if (type == typeof(double) && val is double dVal)
        {
            return BuildNumericEditor(dVal, meta.Min, meta.Max, meta.HasSlider, meta.IsDelayed, isInteger: false,
                v => { prop.SetValue(target, v); NotifySettingMutated(); });
        }

        if (type == typeof(float2) && val is float2 f2Val)
        {
            var cur = f2Val;
            return BuildVectorFloatEditor(new[] { cur.x, cur.y }, new[] { "X", "Y" }, isColor: false, hasAlpha: false, arr =>
            {
                prop.SetValue(target, new float2(arr[0], arr[1]));
                NotifySettingMutated();
            }, isDelayed: meta.IsDelayed);
        }

        if (type == typeof(float3) && val is float3 f3Val)
        {
            var cur = f3Val;
            return BuildVectorFloatEditor(new[] { cur.x, cur.y, cur.z }, new[] { "X", "Y", "Z" }, meta.IsColor, hasAlpha: false, arr =>
            {
                prop.SetValue(target, new float3(arr[0], arr[1], arr[2]));
                NotifySettingMutated();
            }, meta.IsHdr, meta.ShowAlpha, meta.IsDelayed);
        }

        if (type == typeof(float4) && val is float4 f4Val)
        {
            var cur = f4Val;
            return BuildVectorFloatEditor(new[] { cur.x, cur.y, cur.z, cur.w }, new[] { "X", "Y", "Z", "W" }, meta.IsColor, hasAlpha: true, arr =>
            {
                prop.SetValue(target, new float4(arr[0], arr[1], arr[2], arr[3]));
                NotifySettingMutated();
            }, meta.IsHdr, meta.ShowAlpha, meta.IsDelayed);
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
                    prop.SetValue(target, new int4(arr[0], arr[1], arr[2], arr[3]));
                    NotifySettingMutated();
                };
                Grid.SetColumn(scrub, idx);
                grid.Children.Add(scrub);
            }

            return grid;
        }

        if (type.IsEnum && val != null)
        {
            return BuildEnumEditor(target, prop, type, val);
        }

        if (type == typeof(string))
        {
            if (meta.MultilineLines > 0)
            {
                var textarea = new Textarea
                {
                    IsLabelVisible = false,
                    Size = ControlSize.Small,
                    FrameMinHeight = meta.MultilineLines * 20 + 16,
                    Text = val as string ?? string.Empty,
                };
                if (meta.IsDelayed)
                {
                    textarea.LostFocus += (_, _) =>
                    {
                        prop.SetValue(target, textarea.Text ?? string.Empty);
                        NotifySettingMutated();
                    };
                }
                else
                {
                    textarea.TextChanged += (_, _) =>
                    {
                        prop.SetValue(target, textarea.Text ?? string.Empty);
                        NotifySettingMutated();
                    };
                }
                return textarea;
            }

            var box = new Input { IsLabelVisible = false, Size = ControlSize.Small, Text = val as string ?? string.Empty };
            if (meta.IsDelayed)
            {
                box.KeyDown += (_, e) =>
                {
                    if (e.Key == Key.Enter)
                    {
                        prop.SetValue(target, box.Text ?? string.Empty);
                        NotifySettingMutated();
                        e.Handled = true;
                    }
                };
                box.LostFocus += (_, _) =>
                {
                    prop.SetValue(target, box.Text ?? string.Empty);
                    NotifySettingMutated();
                };
            }
            else
            {
                box.TextChanged += (_, _) =>
                {
                    prop.SetValue(target, box.Text ?? string.Empty);
                    NotifySettingMutated();
                };
            }
            return box;
        }

        if (type == typeof(string[]))
        {
            return BuildStringArrayEditor(target, prop, val as string[]);
        }

        if (val is IDictionary<string, Guid> guidDict)
        {
            return BuildGuidDictionaryEditor(guidDict);
        }

        return BuildReadOnlyControl(val);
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

    private Control BuildVectorFloatEditor(float[] values, string[] labels, bool isColor, bool hasAlpha, Action<float[]> onChanged, bool isHdr = false, bool showAlphaChannel = true, bool isDelayed = false)
    {
        return StudioInspectorWidgets.CreateVectorOrColorRow(values, labels, isColor, hasAlpha, onChanged, isHdr, showAlphaChannel, isByteColor: false, isDelayed: isDelayed);
    }

    private Control BuildEnumEditor(object target, PropertyInfo prop, Type enumType, object val)
    {
        if (enumType.GetCustomAttribute<FlagsAttribute>() != null)
        {
            var raw = Convert.ToUInt64(val);
            var labelText = new TextBlock
            {
                Text = raw == 0 ? "None" : val.ToString() ?? string.Empty,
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
                    prop.SetValue(target, boxed);
                    labelText.Text = raw == 0 ? "None" : boxed.ToString() ?? string.Empty;
                    NotifySettingMutated();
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
            SelectedItem = val,
            Size = ControlSize.Small,
            MinWidth = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            TextSelector = v => v == null ? string.Empty : FormatDisplayName(v.ToString() ?? string.Empty),
        };
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem != null)
            {
                prop.SetValue(target, combo.SelectedItem);
                NotifySettingMutated(rebuildTree: true);
            }
        };
        return combo;
    }

    private Control BuildStringArrayEditor(object target, PropertyInfo prop, string[]? array)
    {
        var items = array ?? Array.Empty<string>();
        var stack = new StackPanel { Spacing = 4 };

        var addBtn = new ArcButton { Content = $"+ Add ({items.Length})", Variant = ButtonVariant.Secondary, Size = ControlSize.Small, HorizontalAlignment = HorizontalAlignment.Left };
        addBtn.Click += (_, _) =>
        {
            var expanded = new string[items.Length + 1];
            Array.Copy(items, expanded, items.Length);
            expanded[items.Length] = string.Empty;
            prop.SetValue(target, expanded);
            NotifySettingMutated(rebuildTree: true);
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
                prop.SetValue(target, updated);
                items = updated;
                NotifySettingMutated();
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
                    prop.SetValue(target, list.ToArray());
                    NotifySettingMutated(rebuildTree: true);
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
                NotifySettingMutated(rebuildTree: true);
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
                NotifySettingMutated();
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
                NotifySettingMutated(rebuildTree: true);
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

    private static Control BuildReadOnlyControl(object? val)
    {
        string text;
        if (val == null)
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

    private string ComputeDisplayPath(string fullPath)
    {
        var primaryDir = _workspace.ProjectService.AssetDirectories.LastOrDefault();
        if (!string.IsNullOrEmpty(primaryDir))
        {
            try
            {
                return Path.GetRelativePath(Path.GetFullPath(primaryDir), fullPath).Replace('\\', '/');
            }
            catch
            {
            }
        }

        return fullPath;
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

    private static bool EvaluateShowWhen(object target, PropertyInfo prop)
    {
        var attrs = prop.GetCustomAttributes<ShowWhenAttribute>(inherit: true);
        var type = target.GetType();

        foreach (var attr in attrs)
        {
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
                return false;
            }
        }

        return true;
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
