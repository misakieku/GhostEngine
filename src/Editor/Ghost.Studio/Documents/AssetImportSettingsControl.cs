using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Ghost.AssetForge.Core.Bakers;
using Ghost.AssetForge.Core.Models;
using Ghost.Core;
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
using System.Text;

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
    private readonly Button _revertBtn;
    private readonly Button _applyBtn;
    private readonly TextBlock _statusText;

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

        _headerTitle = new TextBlock { FontSize = 15, FontWeight = FontWeight.SemiBold };
        _headerPath = new TextBlock { FontSize = 11, Opacity = 0.72, TextTrimming = TextTrimming.CharacterEllipsis };
        _headerMetaInfo = new TextBlock { FontSize = 11, Opacity = 0.58, FontFamily = new FontFamily("JetBrainsMono NFM, Consolas, Monospace") };

        var headerStack = new StackPanel { Spacing = 2, Margin = new Thickness(12, 10, 12, 8) };
        headerStack.Children.Add(_headerTitle);
        headerStack.Children.Add(_headerPath);
        headerStack.Children.Add(_headerMetaInfo);

        var headerBorder = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = headerStack };
        headerBorder[!Border.BackgroundProperty] = new DynamicResourceExtension("StudioHeaderBarBrush");
        headerBorder[!Border.BorderBrushProperty] = new DynamicResourceExtension("StudioBorderBrush");

        _bodyContent = new StackPanel { Spacing = 8, Margin = new Thickness(12, 10) };
        var bodyScroll = new ScrollViewer
        {
            Content = _bodyContent,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };

        var resetBtn = new Button { Content = "Reset Defaults" };
        resetBtn.Click += (_, _) => HandleResetDefaults();

        _revertBtn = new Button { Content = "Revert" };
        _revertBtn.Click += (_, _) => Revert();

        _applyBtn = new Button { Content = "Apply" };
        _applyBtn.Click += (_, _) => Save();

        var applyReimportBtn = new Button { Content = "Apply & Reimport" };
        applyReimportBtn.Click += (_, _) => HandleApplyAndReimport();

        var footerButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        footerButtons.Children.Add(resetBtn);
        footerButtons.Children.Add(_revertBtn);
        footerButtons.Children.Add(_applyBtn);
        footerButtons.Children.Add(applyReimportBtn);

        _statusText = new TextBlock { FontSize = 11, Opacity = 0.75, TextTrimming = TextTrimming.CharacterEllipsis };

        var footerStack = new StackPanel { Spacing = 4, Margin = new Thickness(12, 8) };
        footerStack.Children.Add(footerButtons);
        footerStack.Children.Add(_statusText);

        var footerBorder = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = footerStack };
        footerBorder[!Border.BackgroundProperty] = new DynamicResourceExtension("StudioHeaderBarBrush");
        footerBorder[!Border.BorderBrushProperty] = new DynamicResourceExtension("StudioBorderBrush");

        var dock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(headerBorder, global::Avalonia.Controls.Dock.Top);
        DockPanel.SetDock(footerBorder, global::Avalonia.Controls.Dock.Bottom);
        dock.Children.Add(headerBorder);
        dock.Children.Add(footerBorder);
        dock.Children.Add(bodyScroll);

        Content = dock;
        this[!BackgroundProperty] = new DynamicResourceExtension("StudioPanelBrush");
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
            _bodyContent.Children.Add(new TextBlock
            {
                Text = "This asset has no configurable bake settings.",
                Opacity = 0.6,
                FontSize = 12,
            });
            return;
        }

        if (_editingMetadata.Settings is MeshBakeSettings meshSettings)
        {
            _bodyContent.Children.Add(BuildMeshExtractionSection(meshSettings));
            _bodyContent.Children.Add(new Separator());
        }

        var drawnAny = AppendSettingsObject(_bodyContent, _editingMetadata.Settings, isRoot: true);
        if (!drawnAny)
        {
            _bodyContent.Children.Add(new TextBlock
            {
                Text = "No configurable import settings for this asset type.",
                Opacity = 0.6,
                FontSize = 12,
            });
        }
    }

    private Control BuildMeshExtractionSection(MeshBakeSettings meshSettings)
    {
        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(new TextBlock { Text = "Sub-Asset Extraction", FontSize = 12, FontWeight = FontWeight.SemiBold, Opacity = 0.8 });

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var extractMatBtn = new Button { Content = "Extract Materials" };
        extractMatBtn.Click += (_, _) =>
        {
            meshSettings.ExtractMaterials = true;
            SaveMetadataToDisk();
            _workspace.AssetImportService?.EnqueueReimport(_assetFilePath, forceRebake: true);
            _statusMessage = "Queued material (.gmat) extraction and reimport...";
            RebuildUI();
            DirtyStateChanged?.Invoke();
        };

        var extractTexBtn = new Button { Content = "Extract Embedded Textures" };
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
        stack.Children.Add(row);
        return stack;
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
            var propStack = new StackPanel { Spacing = 5 };
            string? lastGroup = null;

            for (var i = 0; i < scalarProps.Count; i++)
            {
                var prop = scalarProps[i];
                var groupName = prop.GetCustomAttribute<InspectorGroupAttribute>()?.GroupName;
                if (!string.IsNullOrEmpty(groupName) && !string.Equals(groupName, lastGroup, StringComparison.Ordinal))
                {
                    lastGroup = groupName;
                    propStack.Children.Add(new TextBlock
                    {
                        Text = groupName,
                        FontSize = 11,
                        FontWeight = FontWeight.SemiBold,
                        Opacity = 0.72,
                        Margin = new Thickness(0, 6, 0, 2),
                    });
                }

                propStack.Children.Add(BuildPropertyRow(target, prop));
            }

            parent.Children.Add(propStack);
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
            var nestedStack = new StackPanel { Spacing = 6, Margin = new Thickness(4, 4) };
            AppendSettingsObject(nestedStack, nestedObj, isRoot: false);

            var expander = new Expander
            {
                Header = new TextBlock { Text = headerLabel, FontWeight = FontWeight.SemiBold, FontSize = 12 },
                Content = nestedStack,
                IsExpanded = true,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            expander[!Expander.BackgroundProperty] = new DynamicResourceExtension("StudioPanelElevatedBrush");
            parent.Children.Add(expander);
            drawnAny = true;
        }

        return drawnAny;
    }

    private Control BuildPropertyRow(object target, PropertyInfo prop)
    {
        var isReadOnly = !prop.CanWrite || prop.GetCustomAttribute<ReadOnlyInInspectorAttribute>() != null;
        var label = prop.GetCustomAttribute<InspectorNameAttribute>()?.Name ?? FormatDisplayName(prop.Name);
        var val = prop.GetValue(target);

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("180,*"), ColumnSpacing = 10 };
        var labelText = new TextBlock
        {
            Text = label,
            FontSize = 12,
            Opacity = isReadOnly ? 0.58 : 0.92,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ToolTip.SetTip(labelText, prop.Name);
        Grid.SetColumn(labelText, 0);
        row.Children.Add(labelText);

        var editor = isReadOnly ? BuildReadOnlyControl(val) : BuildEditableControl(target, prop, val);
        Grid.SetColumn(editor, 1);
        row.Children.Add(editor);
        return row;
    }

    private Control BuildEditableControl(object target, PropertyInfo prop, object? val)
    {
        var type = prop.PropertyType;
        var slider = prop.GetCustomAttribute<SliderAttribute>();

        if (type == typeof(bool) && val is bool bVal)
        {
            var cb = new CheckBox { IsChecked = bVal, MinHeight = 22 };
            cb.IsCheckedChanged += (_, _) =>
            {
                prop.SetValue(target, cb.IsChecked == true);
                NotifySettingMutated(rebuildTree: true);
            };
            return cb;
        }

        if (type == typeof(byte) && val is byte byteVal)
        {
            return BuildNumericEditor(byteVal, slider != null ? Math.Clamp(slider.Min, 0.0, 255.0) : null, slider != null ? Math.Clamp(slider.Max, 0.0, 255.0) : null, isInteger: true,
                v => { prop.SetValue(target, (byte)Math.Clamp(Math.Round(v), 0, 255)); NotifySettingMutated(); });
        }

        if (type == typeof(int) && val is int iVal)
        {
            return BuildNumericEditor(iVal, slider?.Min, slider?.Max, isInteger: true,
                v => { prop.SetValue(target, (int)Math.Round(v)); NotifySettingMutated(); });
        }

        if (type == typeof(uint) && val is uint uVal)
        {
            return BuildNumericEditor(uVal, slider != null ? Math.Max(0.0, slider.Min) : null, slider?.Max, isInteger: true,
                v => { prop.SetValue(target, (uint)Math.Max(0.0, Math.Round(v))); NotifySettingMutated(); });
        }

        if (type == typeof(float) && val is float fVal)
        {
            return BuildNumericEditor(fVal, slider?.Min, slider?.Max, isInteger: false,
                v => { prop.SetValue(target, (float)v); NotifySettingMutated(); });
        }

        if (type == typeof(double) && val is double dVal)
        {
            return BuildNumericEditor(dVal, slider?.Min, slider?.Max, isInteger: false,
                v => { prop.SetValue(target, v); NotifySettingMutated(); });
        }

        if (type == typeof(float2) && val is float2 f2Val)
        {
            var cur = f2Val;
            return BuildVectorFloatEditor(new[] { cur.x, cur.y }, new[] { "X", "Y" }, isColor: false, hasAlpha: false, arr =>
            {
                prop.SetValue(target, new float2(arr[0], arr[1]));
                NotifySettingMutated();
            });
        }

        if (type == typeof(float3) && val is float3 f3Val)
        {
            var cur = f3Val;
            return BuildVectorFloatEditor(new[] { cur.x, cur.y, cur.z }, new[] { "X", "Y", "Z" }, IsColorProperty(prop.Name), hasAlpha: false, arr =>
            {
                prop.SetValue(target, new float3(arr[0], arr[1], arr[2]));
                NotifySettingMutated();
            });
        }

        if (type == typeof(float4) && val is float4 f4Val)
        {
            var cur = f4Val;
            return BuildVectorFloatEditor(new[] { cur.x, cur.y, cur.z, cur.w }, new[] { "X", "Y", "Z", "W" }, IsColorProperty(prop.Name), hasAlpha: true, arr =>
            {
                prop.SetValue(target, new float4(arr[0], arr[1], arr[2], arr[3]));
                NotifySettingMutated();
            });
        }

        if (type == typeof(int4) && val is int4 i4Val)
        {
            var arr = new[] { i4Val.x, i4Val.y, i4Val.z, i4Val.w };
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*,*"), ColumnSpacing = 4 };
            for (var c = 0; c < 4; c++)
            {
                var idx = c;
                var box = new TextBox { Text = arr[idx].ToString(CultureInfo.InvariantCulture) };
                void Commit()
                {
                    if (int.TryParse(box.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                    {
                        arr[idx] = parsed;
                        prop.SetValue(target, new int4(arr[0], arr[1], arr[2], arr[3]));
                        NotifySettingMutated();
                    }
                    else
                    {
                        box.Text = arr[idx].ToString(CultureInfo.InvariantCulture);
                    }
                }

                box.LostFocus += (_, _) => Commit();
                box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); e.Handled = true; } };
                Grid.SetColumn(box, idx);
                grid.Children.Add(box);
            }

            return grid;
        }

        if (type.IsEnum && val != null)
        {
            return BuildEnumEditor(target, prop, type, val);
        }

        if (type == typeof(string))
        {
            var box = new TextBox { Text = val as string ?? string.Empty };
            box.TextChanged += (_, _) =>
            {
                prop.SetValue(target, box.Text ?? string.Empty);
                NotifySettingMutated();
            };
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

    private Control BuildNumericEditor(double initialValue, double? min, double? max, bool isInteger, Action<double> onChanged)
    {
        string FormatVal(double v) => isInteger
            ? Math.Round(v).ToString(CultureInfo.InvariantCulture)
            : v.ToString("0.####", CultureInfo.InvariantCulture);

        var box = new TextBox { Text = FormatVal(initialValue), MinWidth = 68 };
        var current = initialValue;

        if (min.HasValue && max.HasValue && max.Value > min.Value)
        {
            var slider = new Slider
            {
                Minimum = min.Value,
                Maximum = max.Value,
                Value = Math.Clamp(initialValue, min.Value, max.Value),
                VerticalAlignment = VerticalAlignment.Center,
            };

            var updating = false;
            slider.PropertyChanged += (_, a) =>
            {
                if (updating || a.Property != RangeBase.ValueProperty)
                {
                    return;
                }

                updating = true;
                current = isInteger ? Math.Round(slider.Value) : slider.Value;
                box.Text = FormatVal(current);
                onChanged(current);
                updating = false;
            };

            void CommitBox()
            {
                if (updating)
                {
                    return;
                }

                if (double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && double.IsFinite(parsed))
                {
                    updating = true;
                    current = Math.Clamp(isInteger ? Math.Round(parsed) : parsed, min.Value, max.Value);
                    slider.Value = current;
                    box.Text = FormatVal(current);
                    onChanged(current);
                    updating = false;
                }
                else
                {
                    box.Text = FormatVal(current);
                }
            }

            box.LostFocus += (_, _) => CommitBox();
            box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { CommitBox(); e.Handled = true; } };

            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,76"), ColumnSpacing = 8 };
            Grid.SetColumn(slider, 0);
            Grid.SetColumn(box, 1);
            grid.Children.Add(slider);
            grid.Children.Add(box);
            return grid;
        }

        void CommitPlain()
        {
            if (double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && double.IsFinite(parsed))
            {
                current = isInteger ? Math.Round(parsed) : parsed;
                box.Text = FormatVal(current);
                onChanged(current);
            }
            else
            {
                box.Text = FormatVal(current);
            }
        }

        box.LostFocus += (_, _) => CommitPlain();
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { CommitPlain(); e.Handled = true; } };
        return box;
    }

    private Control BuildVectorFloatEditor(float[] values, string[] labels, bool isColor, bool hasAlpha, Action<float[]> onChanged)
    {
        var grid = new Grid { ColumnSpacing = 4 };
        for (var i = 0; i < labels.Length; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
        }

        if (isColor)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        }

        var boxes = new TextBox[labels.Length];
        for (var i = 0; i < labels.Length; i++)
        {
            var idx = i;
            var box = new TextBox { Text = values[idx].ToString("0.###", CultureInfo.InvariantCulture), PlaceholderText = labels[idx] };
            boxes[idx] = box;

            void Commit()
            {
                if (float.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && float.IsFinite(parsed))
                {
                    values[idx] = parsed;
                    box.Text = parsed.ToString("0.###", CultureInfo.InvariantCulture);
                    onChanged(values);
                }
                else
                {
                    box.Text = values[idx].ToString("0.###", CultureInfo.InvariantCulture);
                }
            }

            box.LostFocus += (_, _) => Commit();
            box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); e.Handled = true; } };
            Grid.SetColumn(box, idx);
            grid.Children.Add(box);
        }

        if (isColor)
        {
            Color ReadColor() => Color.FromArgb(
                hasAlpha ? (byte)Math.Clamp(MathF.Round(values[3] * 255.0f), 0.0f, 255.0f) : (byte)255,
                (byte)Math.Clamp(MathF.Round(values[0] * 255.0f), 0.0f, 255.0f),
                (byte)Math.Clamp(MathF.Round(values[1] * 255.0f), 0.0f, 255.0f),
                (byte)Math.Clamp(MathF.Round(values[2] * 255.0f), 0.0f, 255.0f));

            var swatch = new Border
            {
                Width = 24,
                Height = 22,
                CornerRadius = new CornerRadius(3),
                BorderThickness = new Thickness(1),
                Background = new SolidColorBrush(ReadColor()),
                Cursor = new Cursor(StandardCursorType.Hand),
            };
            swatch[!Border.BorderBrushProperty] = new DynamicResourceExtension("StudioBorderSubtleBrush");

            swatch.PointerPressed += (_, _) =>
            {
                var c = ReadColor();
                var rSlider = new Slider { Minimum = 0, Maximum = 255, Value = c.R };
                var gSlider = new Slider { Minimum = 0, Maximum = 255, Value = c.G };
                var bSlider = new Slider { Minimum = 0, Maximum = 255, Value = c.B };
                var aSlider = new Slider { Minimum = 0, Maximum = 255, Value = c.A };

                void Sync()
                {
                    values[0] = (float)(rSlider.Value / 255.0);
                    values[1] = (float)(gSlider.Value / 255.0);
                    values[2] = (float)(bSlider.Value / 255.0);
                    if (hasAlpha)
                    {
                        values[3] = (float)(aSlider.Value / 255.0);
                    }

                    for (var k = 0; k < boxes.Length; k++)
                    {
                        boxes[k].Text = values[k].ToString("0.###", CultureInfo.InvariantCulture);
                    }

                    swatch.Background = new SolidColorBrush(ReadColor());
                    onChanged(values);
                }

                rSlider.PropertyChanged += (_, a) => { if (a.Property == RangeBase.ValueProperty) { Sync(); } };
                gSlider.PropertyChanged += (_, a) => { if (a.Property == RangeBase.ValueProperty) { Sync(); } };
                bSlider.PropertyChanged += (_, a) => { if (a.Property == RangeBase.ValueProperty) { Sync(); } };
                aSlider.PropertyChanged += (_, a) => { if (a.Property == RangeBase.ValueProperty) { Sync(); } };

                var stack = new StackPanel { Width = 200, Spacing = 4 };
                stack.Children.Add(new TextBlock { Text = "Red", FontSize = 11 });
                stack.Children.Add(rSlider);
                stack.Children.Add(new TextBlock { Text = "Green", FontSize = 11 });
                stack.Children.Add(gSlider);
                stack.Children.Add(new TextBlock { Text = "Blue", FontSize = 11 });
                stack.Children.Add(bSlider);
                if (hasAlpha)
                {
                    stack.Children.Add(new TextBlock { Text = "Alpha", FontSize = 11 });
                    stack.Children.Add(aSlider);
                }

                var flyout = new Flyout { Content = stack, Placement = PlacementMode.BottomEdgeAlignedRight };
                flyout.ShowAt(swatch);
            };

            Grid.SetColumn(swatch, labels.Length);
            grid.Children.Add(swatch);
        }

        return grid;
    }

    private Control BuildEnumEditor(object target, PropertyInfo prop, Type enumType, object val)
    {
        if (enumType.GetCustomAttribute<FlagsAttribute>() != null)
        {
            var raw = Convert.ToUInt64(val);
            var previewBtn = new Button
            {
                Content = raw == 0 ? "None" : val.ToString() ?? string.Empty,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
            };

            previewBtn.Click += (_, _) =>
            {
                var panel = new StackPanel { Spacing = 4, Width = 220 };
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
                    var cb = new CheckBox { Content = flagName, IsChecked = (raw & flagVal) == flagVal };
                    cb.IsCheckedChanged += (_, _) =>
                    {
                        raw = cb.IsChecked == true ? (raw | flagVal) : (raw & ~flagVal);
                        var boxed = Enum.ToObject(enumType, raw);
                        prop.SetValue(target, boxed);
                        previewBtn.Content = raw == 0 ? "None" : boxed.ToString() ?? string.Empty;
                        NotifySettingMutated();
                    };
                    panel.Children.Add(cb);
                }

                var flyout = new Flyout { Content = panel, Placement = PlacementMode.BottomEdgeAlignedLeft };
                flyout.ShowAt(previewBtn);
            };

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

        var combo = new ComboBox
        {
            ItemsSource = items,
            SelectedItem = val,
            HorizontalAlignment = HorizontalAlignment.Stretch,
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

        var addBtn = new Button { Content = $"+ Add ({items.Length})", HorizontalAlignment = HorizontalAlignment.Left };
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
            var tb = new TextBox { Text = items[idx] ?? string.Empty };
            tb.TextChanged += (_, _) =>
            {
                var updated = (string[])items.Clone();
                updated[idx] = tb.Text ?? string.Empty;
                prop.SetValue(target, updated);
                items = updated;
                NotifySettingMutated();
            };

            var delBtn = new Button { Content = "X", Padding = new Thickness(6, 2) };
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
        var slotBox = new TextBox { Text = _newRemapSlotName, PlaceholderText = "Material slot name" };
        var addBtn = new Button { Content = "+ Add" };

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

            var delBtn = new Button { Content = "X", Padding = new Thickness(6, 2) };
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
            var depProp = type.GetProperty(attr.PropertyName, BindingFlags.Instance | BindingFlags.Public);
            if (depProp != null)
            {
                if (!Equals(depProp.GetValue(target), attr.Value))
                {
                    return false;
                }

                continue;
            }

            var depField = type.GetField(attr.PropertyName, BindingFlags.Instance | BindingFlags.Public);
            if (depField != null && !Equals(depField.GetValue(target), attr.Value))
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
            || type == typeof(Vector2) || type == typeof(Vector3) || type == typeof(Vector4))
        {
            return false;
        }

        return type.IsClass;
    }

    private static bool IsColorProperty(string propertyName)
    {
        return propertyName.Contains("color", StringComparison.OrdinalIgnoreCase)
            || propertyName.Contains("tint", StringComparison.OrdinalIgnoreCase)
            || propertyName.Contains("albedo", StringComparison.OrdinalIgnoreCase);
    }

    private static string FormatDisplayName(string name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(name.Length + 4);
        sb.Append(name[0]);
        for (var i = 1; i < name.Length; i++)
        {
            var c = name[i];
            var prev = name[i - 1];
            var nextLower = i + 1 < name.Length && char.IsLower(name[i + 1]);
            if (char.IsUpper(c) && (char.IsLower(prev) || (char.IsUpper(prev) && nextLower)))
            {
                sb.Append(' ');
            }

            sb.Append(c);
        }

        return sb.ToString();
    }
}
