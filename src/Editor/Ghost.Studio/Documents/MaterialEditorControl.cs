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
using Ghost.DSL.ShaderCompiler;
using Ghost.Studio.Controls;
using Ghost.Studio.Services;
using Misaki.HighPerformance.Mathematics;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Ghost.Studio.Documents;

/// <summary>
/// Multi-tab document editor for <c>.gmat</c> material documents, driving shader selection,
/// dynamic shader scalar/vector/color properties, <c>Texture2D</c> slots, and static samplers.
/// </summary>
public sealed class MaterialEditorControl : UserControl, IAssetDocumentTab
{
    private readonly string _assetPath;
    private readonly StudioWorkspaceContext _workspace;
    private readonly TextBlock _headerTitle;
    private readonly TextBlock _headerPath;
    private readonly TextBlock _headerSubtitle;
    private readonly TextBlock _errorBanner;
    private readonly StackPanel _bodyContent;
    private readonly Button _revertBtn;
    private readonly Button _saveBtn;
    private readonly TextBlock _statusText;

    private MaterialAssetDocument _document = new MaterialAssetDocument();
    private string _baselineJson = string.Empty;
    private bool _isDirty;
    private string _loadError = string.Empty;
    private string _statusMessage = string.Empty;

    private Guid _cachedSemanticsShader = Guid.Empty;
    private bool _semanticsLoaded;
    private List<PropertySemantic> _cachedProperties = new List<PropertySemantic>();
    private string _cachedShaderName = string.Empty;

    public string AssetPath => _assetPath;

    public string DisplayTitle => Path.GetFileName(_assetPath);

    public bool IsDirty => _isDirty;

    public event Action? DirtyStateChanged;

    public MaterialEditorControl(string assetPath, StudioWorkspaceContext workspace)
    {
        _assetPath = Path.GetFullPath(assetPath);
        _workspace = workspace;

        _headerTitle = new TextBlock { FontSize = 15, FontWeight = FontWeight.SemiBold };
        _headerPath = new TextBlock { FontSize = 11, Opacity = 0.72, TextTrimming = TextTrimming.CharacterEllipsis };
        _headerSubtitle = new TextBlock { FontSize = 11, Opacity = 0.58, FontFamily = new FontFamily("JetBrainsMono NFM, Consolas, Monospace") };

        _errorBanner = new TextBlock { FontSize = 12, IsVisible = false, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        _errorBanner[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("StudioErrorBrush");

        var headerStack = new StackPanel { Spacing = 2, Margin = new Thickness(12, 10, 12, 8) };
        headerStack.Children.Add(_headerTitle);
        headerStack.Children.Add(_headerPath);
        headerStack.Children.Add(_headerSubtitle);
        headerStack.Children.Add(_errorBanner);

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
        resetBtn.Click += (_, _) =>
        {
            _document.Properties.Clear();
            _document.Textures.Clear();
            _statusMessage = "Reset properties and textures to shader defaults.";
            UpdateDirtyState();
            RebuildBody();
        };

        _revertBtn = new Button { Content = "Revert" };
        _revertBtn.Click += (_, _) => Revert();

        _saveBtn = new Button { Content = "Save" };
        _saveBtn.Click += (_, _) => Save();

        var saveReimportBtn = new Button { Content = "Save & Reimport" };
        saveReimportBtn.Click += (_, _) =>
        {
            if (_isDirty)
            {
                if (Save())
                {
                    _statusMessage = "Saved and queued async reimport...";
                    UpdateHeaderAndFooter();
                }
            }
            else
            {
                _workspace.AssetImportService?.EnqueueReimport(_assetPath, forceRebake: true);
                _statusMessage = "Queued async reimport...";
                UpdateHeaderAndFooter();
            }
        };

        var footerButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        footerButtons.Children.Add(resetBtn);
        footerButtons.Children.Add(_revertBtn);
        footerButtons.Children.Add(_saveBtn);
        footerButtons.Children.Add(saveReimportBtn);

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

        LoadFromDisk();
        RebuildBody();
    }

    public bool Save()
    {
        try
        {
            var json = SerializeDocument(_document);
            File.WriteAllText(_assetPath, json);
            _baselineJson = json;
            _isDirty = false;
            _workspace.AssetImportService?.EnqueueReimport(_assetPath, forceRebake: true);
            _statusMessage = "Saved and queued live reimport.";
            UpdateHeaderAndFooter();
            DirtyStateChanged?.Invoke();
            return true;
        }
        catch (Exception ex)
        {
            _statusMessage = $"Save failed: {ex.Message}";
            Logger.Error($"Failed to save material '{_assetPath}': {ex.Message}");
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

        try
        {
            _document = JsonSerializer.Deserialize(_baselineJson, MaterialAssetDocumentContext.Default.MaterialAssetDocument) ?? new MaterialAssetDocument();
            _semanticsLoaded = false;
            _isDirty = false;
            _statusMessage = "Reverted unsaved changes.";
            RebuildBody();
            DirtyStateChanged?.Invoke();
        }
        catch (Exception ex)
        {
            _statusMessage = $"Revert failed: {ex.Message}";
            UpdateHeaderAndFooter();
        }
    }

    private void LoadFromDisk()
    {
        try
        {
            var rawJson = File.ReadAllText(_assetPath);
            _document = JsonSerializer.Deserialize(rawJson, MaterialAssetDocumentContext.Default.MaterialAssetDocument) ?? new MaterialAssetDocument();
            _baselineJson = SerializeDocument(_document);
            _isDirty = false;
            _loadError = string.Empty;
        }
        catch (Exception ex)
        {
            _document = new MaterialAssetDocument();
            _baselineJson = SerializeDocument(_document);
            _isDirty = false;
            _loadError = $"Failed to parse .gmat: {ex.Message}";
        }

        _semanticsLoaded = false;
    }

    private void EnsureSemanticsLoaded()
    {
        var effectiveShader = _document.Shader == Guid.Empty ? MaterialPropertyPacker.STANDARD_LIT_SHADER_GUID : _document.Shader;
        if (_semanticsLoaded && _cachedSemanticsShader == effectiveShader)
        {
            return;
        }

        _cachedSemanticsShader = effectiveShader;
        _semanticsLoaded = true;
        _cachedProperties.Clear();
        _cachedShaderName = string.Empty;

        var semantics = MaterialPropertyPacker.GetShaderSemantics(effectiveShader, _workspace.ProjectService.AssetDirectories);
        if (semantics != null)
        {
            _cachedShaderName = semantics.name ?? string.Empty;
            _cachedProperties = MaterialPropertyPacker.CollectAllProperties(semantics);
        }
    }

    private void UpdateDirtyState()
    {
        var nextDirty = !string.Equals(SerializeDocument(_document), _baselineJson, StringComparison.Ordinal);
        if (nextDirty != _isDirty)
        {
            _isDirty = nextDirty;
            DirtyStateChanged?.Invoke();
        }

        UpdateHeaderAndFooter();
    }

    private void UpdateHeaderAndFooter()
    {
        _headerTitle.Text = _isDirty ? $"{DisplayTitle} *" : DisplayTitle;
        _headerPath.Text = ComputeRelativePath();
        var meta = _workspace.ProjectService.GetOrCreateMetadata(_assetPath);
        _headerSubtitle.Text = meta != null ? $"Material  |  {meta.Id:D}" : "Material";

        _errorBanner.Text = _loadError;
        _errorBanner.IsVisible = !string.IsNullOrEmpty(_loadError);

        _revertBtn.IsEnabled = _isDirty;
        _saveBtn.IsEnabled = _isDirty;
        _statusText.Text = _statusMessage;
    }

    private void RebuildBody()
    {
        EnsureSemanticsLoaded();
        UpdateHeaderAndFooter();
        _bodyContent.Children.Clear();

        _bodyContent.Children.Add(BuildShaderSection());

        if (_cachedProperties.Count == 0)
        {
            var warn = new TextBlock
            {
                Text = "Unable to resolve shader properties for the selected shader GUID.",
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
            };
            warn[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("StudioWarningBrush");
            _bodyContent.Children.Add(warn);
            return;
        }

        var scalarProps = new List<PropertySemantic>();
        var textureProps = new List<PropertySemantic>();
        var samplerProps = new List<PropertySemantic>();

        for (var i = 0; i < _cachedProperties.Count; i++)
        {
            var prop = _cachedProperties[i];
            if (MaterialPropertyPacker.IsTextureType(prop.type))
            {
                textureProps.Add(prop);
            }
            else if (MaterialPropertyPacker.IsSamplerType(prop.type))
            {
                samplerProps.Add(prop);
            }
            else
            {
                scalarProps.Add(prop);
            }
        }

        if (scalarProps.Count > 0)
        {
            var stack = new StackPanel { Spacing = 6, Margin = new Thickness(4, 4) };
            for (var i = 0; i < scalarProps.Count; i++)
            {
                stack.Children.Add(BuildRow(scalarProps[i].name, BuildScalarPropertyEditor(scalarProps[i])));
            }

            _bodyContent.Children.Add(CreateSectionExpander("Properties", stack));
        }

        if (textureProps.Count > 0)
        {
            var stack = new StackPanel { Spacing = 6, Margin = new Thickness(4, 4) };
            for (var i = 0; i < textureProps.Count; i++)
            {
                stack.Children.Add(BuildRow(textureProps[i].name, BuildTexturePropertyEditor(textureProps[i])));
            }

            _bodyContent.Children.Add(CreateSectionExpander("Textures", stack));
        }

        if (samplerProps.Count > 0)
        {
            var stack = new StackPanel { Spacing = 6, Margin = new Thickness(4, 4) };
            for (var i = 0; i < samplerProps.Count; i++)
            {
                stack.Children.Add(BuildRow(samplerProps[i].name, BuildSamplerPropertyEditor(samplerProps[i])));
            }

            _bodyContent.Children.Add(CreateSectionExpander("Samplers", stack));
        }
    }

    private Control BuildShaderSection()
    {
        var effectiveShader = _document.Shader == Guid.Empty ? MaterialPropertyPacker.STANDARD_LIT_SHADER_GUID : _document.Shader;
        var stack = new StackPanel { Spacing = 6, Margin = new Thickness(4, 4) };

        var picker = new AssetPickerControl
        {
            Workspace = _workspace,
            ExpectedAssetType = AssetType.Shader,
            SelectedGuid = effectiveShader,
        };
        picker.AssetChanged += nextShader =>
        {
            _document.Shader = nextShader == MaterialPropertyPacker.STANDARD_LIT_SHADER_GUID ? Guid.Empty : nextShader;
            _semanticsLoaded = false;
            UpdateDirtyState();
            RebuildBody();
        };

        stack.Children.Add(BuildRow("Shader", picker));

        if (!string.IsNullOrEmpty(_cachedShaderName))
        {
            stack.Children.Add(BuildRow("Shader Name", new TextBlock
            {
                Text = _cachedShaderName,
                FontSize = 12,
                Opacity = 0.72,
                VerticalAlignment = VerticalAlignment.Center,
            }));
        }

        return CreateSectionExpander("Shader", stack);
    }

    private Control BuildScalarPropertyEditor(PropertySemantic prop)
    {
        var val = ResolveCurrentValue(prop);
        var typeSpan = prop.type.AsSpan().Trim();

        if (typeSpan.Equals("float", StringComparison.OrdinalIgnoreCase))
        {
            var cur = val is float f ? f : (val is IConvertible c ? c.ToSingle(null) : 0.0f);
            return BuildSingleFloatBox(cur, next =>
            {
                _document.Properties[prop.name] = JsonSerializer.SerializeToElement(next, MaterialAssetDocumentContext.Default.Single);
                UpdateDirtyState();
            });
        }

        if (typeSpan.Equals("float2", StringComparison.OrdinalIgnoreCase))
        {
            var f2 = val is float2 v ? v : float2.zero;
            return BuildVectorBox(new[] { f2.x, f2.y }, new[] { "X", "Y" }, isColor: false, hasAlpha: false, arr =>
            {
                _document.Properties[prop.name] = JsonSerializer.SerializeToElement(new[] { arr[0], arr[1] }, MaterialAssetDocumentContext.Default.SingleArray);
                UpdateDirtyState();
            });
        }

        if (typeSpan.Equals("float3", StringComparison.OrdinalIgnoreCase))
        {
            var f3 = val is float3 v ? v : float3.zero;
            return BuildVectorBox(new[] { f3.x, f3.y, f3.z }, new[] { "X", "Y", "Z" }, IsColorProperty(prop.name), hasAlpha: false, arr =>
            {
                _document.Properties[prop.name] = JsonSerializer.SerializeToElement(new[] { arr[0], arr[1], arr[2] }, MaterialAssetDocumentContext.Default.SingleArray);
                UpdateDirtyState();
            });
        }

        if (typeSpan.Equals("float4", StringComparison.OrdinalIgnoreCase) || typeSpan.Equals("quaternion", StringComparison.OrdinalIgnoreCase))
        {
            var f4 = val is float4 v ? v : float4.zero;
            return BuildVectorBox(new[] { f4.x, f4.y, f4.z, f4.w }, new[] { "X", "Y", "Z", "W" }, IsColorProperty(prop.name), hasAlpha: true, arr =>
            {
                _document.Properties[prop.name] = JsonSerializer.SerializeToElement(new[] { arr[0], arr[1], arr[2], arr[3] }, MaterialAssetDocumentContext.Default.SingleArray);
                UpdateDirtyState();
            });
        }

        if (typeSpan.Equals("int", StringComparison.OrdinalIgnoreCase))
        {
            var cur = val is int iv ? iv : (val is IConvertible c ? c.ToInt32(null) : 0);
            var box = new TextBox { Text = cur.ToString(CultureInfo.InvariantCulture) };
            void Commit()
            {
                if (int.TryParse(box.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                {
                    cur = parsed;
                    _document.Properties[prop.name] = JsonSerializer.SerializeToElement(parsed, MaterialAssetDocumentContext.Default.Int32);
                    UpdateDirtyState();
                }
                else
                {
                    box.Text = cur.ToString(CultureInfo.InvariantCulture);
                }
            }

            box.LostFocus += (_, _) => Commit();
            box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); e.Handled = true; } };
            return box;
        }

        if (typeSpan.Equals("uint", StringComparison.OrdinalIgnoreCase))
        {
            var cur = val is uint uv ? uv : (val is IConvertible c ? (uint)Math.Max(0, c.ToInt64(null)) : 0u);
            var box = new TextBox { Text = cur.ToString(CultureInfo.InvariantCulture) };
            void Commit()
            {
                if (uint.TryParse(box.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                {
                    cur = parsed;
                    _document.Properties[prop.name] = JsonSerializer.SerializeToElement(parsed, MaterialAssetDocumentContext.Default.UInt32);
                    UpdateDirtyState();
                }
                else
                {
                    box.Text = cur.ToString(CultureInfo.InvariantCulture);
                }
            }

            box.LostFocus += (_, _) => Commit();
            box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); e.Handled = true; } };
            return box;
        }

        if (typeSpan.Equals("bool", StringComparison.OrdinalIgnoreCase))
        {
            var cur = val is uint uVal ? uVal != 0 : (val is bool bVal && bVal);
            var cb = new CheckBox { IsChecked = cur, MinHeight = 22 };
            cb.IsCheckedChanged += (_, _) =>
            {
                _document.Properties[prop.name] = JsonSerializer.SerializeToElement(cb.IsChecked == true, MaterialAssetDocumentContext.Default.Boolean);
                UpdateDirtyState();
            };
            return cb;
        }

        return new TextBlock { Text = $"{prop.type} (unsupported)", FontSize = 11, Opacity = 0.55, VerticalAlignment = VerticalAlignment.Center };
    }

    private Control BuildTexturePropertyEditor(PropertySemantic prop)
    {
        var currentGuid = _document.Textures.TryGetValue(prop.name, out var existing) ? existing : Guid.Empty;
        var picker = new AssetPickerControl
        {
            Workspace = _workspace,
            ExpectedAssetType = AssetType.Texture,
            SelectedGuid = currentGuid,
        };
        picker.AssetChanged += nextGuid =>
        {
            if (nextGuid == Guid.Empty)
            {
                _document.Textures.Remove(prop.name);
            }
            else
            {
                _document.Textures[prop.name] = nextGuid;
            }

            UpdateDirtyState();
        };
        return picker;
    }

    private Control BuildSamplerPropertyEditor(PropertySemantic prop)
    {
        var currentSampler = MaterialPropertyPacker.ResolveSamplerType(prop, _document.Properties);
        var options = new List<StaticSamplerType>((int)StaticSamplerType.Count);
        for (var i = 0; i < (int)StaticSamplerType.Count; i++)
        {
            options.Add((StaticSamplerType)i);
        }

        var combo = new ComboBox
        {
            ItemsSource = options,
            SelectedItem = currentSampler,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is StaticSamplerType chosen)
            {
                _document.Properties[prop.name] = JsonSerializer.SerializeToElement(chosen.ToString(), MaterialAssetDocumentContext.Default.String);
                UpdateDirtyState();
            }
        };
        return combo;
    }

    private static Control BuildSingleFloatBox(float initialValue, Action<float> onChanged)
    {
        var current = initialValue;
        var box = new TextBox { Text = current.ToString("0.####", CultureInfo.InvariantCulture) };

        void Commit()
        {
            if (float.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && float.IsFinite(parsed))
            {
                current = parsed;
                box.Text = parsed.ToString("0.####", CultureInfo.InvariantCulture);
                onChanged(parsed);
            }
            else
            {
                box.Text = current.ToString("0.####", CultureInfo.InvariantCulture);
            }
        }

        box.LostFocus += (_, _) => Commit();
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); e.Handled = true; } };
        return box;
    }

    private static Control BuildVectorBox(float[] values, string[] labels, bool isColor, bool hasAlpha, Action<float[]> onChanged)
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
                var preview = new Border { Height = 22, CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(c) };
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

                    var nextCol = ReadColor();
                    preview.Background = new SolidColorBrush(nextCol);
                    swatch.Background = new SolidColorBrush(nextCol);
                    onChanged(values);
                }

                rSlider.PropertyChanged += (_, a) => { if (a.Property == RangeBase.ValueProperty) { Sync(); } };
                gSlider.PropertyChanged += (_, a) => { if (a.Property == RangeBase.ValueProperty) { Sync(); } };
                bSlider.PropertyChanged += (_, a) => { if (a.Property == RangeBase.ValueProperty) { Sync(); } };
                aSlider.PropertyChanged += (_, a) => { if (a.Property == RangeBase.ValueProperty) { Sync(); } };

                var stack = new StackPanel { Width = 210, Spacing = 4 };
                stack.Children.Add(preview);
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

    private static Grid BuildRow(string label, Control editor)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("150,*"), ColumnSpacing = 10 };
        var labelText = new TextBlock
        {
            Text = label,
            FontSize = 12,
            Opacity = 0.9,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetColumn(labelText, 0);
        Grid.SetColumn(editor, 1);
        row.Children.Add(labelText);
        row.Children.Add(editor);
        return row;
    }

    private static Expander CreateSectionExpander(string header, Control content)
    {
        var expander = new Expander
        {
            Header = new TextBlock { Text = header, FontSize = 12, FontWeight = FontWeight.SemiBold },
            Content = content,
            IsExpanded = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(4),
        };
        expander[!Expander.BackgroundProperty] = new DynamicResourceExtension("StudioPanelElevatedBrush");
        return expander;
    }

    private object? ResolveCurrentValue(PropertySemantic prop)
    {
        if (_document.Properties.TryGetValue(prop.name, out var elem))
        {
            try
            {
                var parsed = MaterialPropertyPacker.ParseJsonElement(prop.type, elem);
                if (parsed != null)
                {
                    return parsed;
                }
            }
            catch
            {
            }
        }

        if (!string.IsNullOrWhiteSpace(prop.defaultValue))
        {
            return MaterialPropertyPacker.ParseDefaultValueString(prop.type, prop.defaultValue);
        }

        return null;
    }

    private string ComputeRelativePath()
    {
        var primaryDir = _workspace.ProjectService.AssetDirectories.LastOrDefault();
        if (!string.IsNullOrEmpty(primaryDir))
        {
            try
            {
                return Path.GetRelativePath(Path.GetFullPath(primaryDir), _assetPath).Replace('\\', '/');
            }
            catch
            {
            }
        }

        return _assetPath;
    }

    private static bool IsColorProperty(string name)
    {
        return name.Contains("color", StringComparison.OrdinalIgnoreCase)
            || name.Contains("tint", StringComparison.OrdinalIgnoreCase)
            || name.Contains("albedo", StringComparison.OrdinalIgnoreCase)
            || name.Contains("emissive", StringComparison.OrdinalIgnoreCase);
    }

    private static string SerializeDocument(MaterialAssetDocument doc)
    {
        return JsonSerializer.Serialize(doc, MaterialAssetDocumentContext.Default.MaterialAssetDocument);
    }
}
