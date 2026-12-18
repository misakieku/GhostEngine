using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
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
using System.IO;
using System.Linq;
using System.Text.Json;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;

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
    private readonly ArcButton _revertBtn;
    private readonly ArcButton _saveBtn;
    private readonly TextBlock _statusText;

    private readonly Dictionary<string, bool> _sectionExpandedStates = new Dictionary<string, bool>(StringComparer.Ordinal);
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

        _headerTitle = new TextBlock { FontSize = 14, FontWeight = FontWeight.SemiBold };
        _headerPath = new TextBlock { FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis };
        _headerSubtitle = new TextBlock { FontSize = 11, FontFamily = new FontFamily("JetBrainsMono NFM, Consolas, Monospace") };
        ArcTokens.Bind(_headerPath, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);
        ArcTokens.Bind(_headerSubtitle, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);

        _errorBanner = new TextBlock { FontSize = 12, IsVisible = false, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        ArcTokens.Bind(_errorBanner, TextBlock.ForegroundProperty, ArcDesignTokenKind.Danger);

        var headerStack = new StackPanel { Spacing = 2, Margin = new Thickness(12, 10, 12, 8) };
        headerStack.Children.Add(_headerTitle);
        headerStack.Children.Add(_headerPath);
        headerStack.Children.Add(_headerSubtitle);
        headerStack.Children.Add(_errorBanner);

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
        resetBtn.Click += (_, _) =>
        {
            _document.Properties.Clear();
            _document.Textures.Clear();
            _statusMessage = "Reset properties and textures to shader defaults.";
            UpdateDirtyState();
            RebuildBody();
        };

        _revertBtn = new ArcButton { Content = "Revert", Variant = ButtonVariant.Secondary, Size = ControlSize.Small };
        _revertBtn.Click += (_, _) => Revert();

        _saveBtn = new ArcButton { Content = "Save", Variant = ButtonVariant.Secondary, Size = ControlSize.Small };
        _saveBtn.Click += (_, _) => Save();

        var saveReimportBtn = new ArcButton { Content = "Save & Reimport", Variant = ButtonVariant.Primary, Size = ControlSize.Small };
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

        LoadFromDisk();
        RebuildBody();
    }

    public bool Save()
    {
        try
        {
            var json = SerializeDocument(_document);
            _workspace.FileWatcher?.SuppressPath(_assetPath);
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
                Margin = new Thickness(12, 10),
                TextWrapping = TextWrapping.Wrap,
            };
            ArcTokens.Bind(warn, TextBlock.ForegroundProperty, ArcDesignTokenKind.Warning);
            _bodyContent.Children.Add(warn);
            return;
        }

        var scalarProps = new List<(PropertySemantic Prop, InspectorPropertyMetadata Meta)>();
        var textureProps = new List<(PropertySemantic Prop, InspectorPropertyMetadata Meta)>();
        var samplerProps = new List<(PropertySemantic Prop, InspectorPropertyMetadata Meta)>();

        for (var i = 0; i < _cachedProperties.Count; i++)
        {
            var prop = _cachedProperties[i];
            var meta = InspectorPropertyMetadata.FromShaderProperty(prop);
            if (meta.HideInInspector)
            {
                continue;
            }

            if (MaterialPropertyPacker.IsTextureType(prop.type))
            {
                textureProps.Add((prop, meta));
            }
            else if (MaterialPropertyPacker.IsSamplerType(prop.type))
            {
                samplerProps.Add((prop, meta));
            }
            else
            {
                scalarProps.Add((prop, meta));
            }
        }

        var showWhenRefreshers = new List<Action>();
        void RefreshShowWhen()
        {
            for (var r = 0; r < showWhenRefreshers.Count; r++)
            {
                showWhenRefreshers[r]();
            }
        }

        Control WrapWithShowWhen(Control row, InspectorPropertyMetadata meta)
        {
            if (meta.ShowWhenConditions is not { Count: > 0 } conditions)
            {
                return row;
            }

            bool Eval() => InspectorPropertyMetadata.EvaluateShowWhen(conditions, depName =>
            {
                for (var k = 0; k < _cachedProperties.Count; k++)
                {
                    if (string.Equals(_cachedProperties[k].name, depName, StringComparison.OrdinalIgnoreCase))
                    {
                        return ResolveCurrentValue(_cachedProperties[k]);
                    }
                }

                return null;
            });

            row.IsVisible = Eval();
            showWhenRefreshers.Add(() => row.IsVisible = Eval());
            return row;
        }

        if (scalarProps.Count > 0)
        {
            var stack = new StackPanel { Spacing = 6, Margin = new Thickness(12, 8, 12, 10) };
            string? currentGroup = null;
            for (var i = 0; i < scalarProps.Count; i++)
            {
                var (prop, meta) = scalarProps[i];
                if (!string.IsNullOrEmpty(meta.GroupName) && !string.Equals(meta.GroupName, currentGroup, StringComparison.Ordinal))
                {
                    currentGroup = meta.GroupName;
                    stack.Children.Add(StudioInspectorWidgets.CreateGroupHeader(currentGroup, new Thickness(0, i == 0 ? 0 : 4, 0, 1)));
                }

                if (meta.SpaceHeight > 0.0)
                {
                    stack.Children.Add(new Border { Height = meta.SpaceHeight });
                }

                var row = BuildRow(prop.name, meta, BuildScalarPropertyEditor(prop, meta, RefreshShowWhen));
                stack.Children.Add(WrapWithShowWhen(row, meta));
            }

            _bodyContent.Children.Add(CreateSection("Properties", stack, ArcIcons.SlidersHorizontal, ArcDesignTokenKind.Accent));
        }

        if (textureProps.Count > 0)
        {
            var stack = new StackPanel { Spacing = 6, Margin = new Thickness(12, 8, 12, 10) };
            for (var i = 0; i < textureProps.Count; i++)
            {
                var (prop, meta) = textureProps[i];
                if (meta.SpaceHeight > 0.0)
                {
                    stack.Children.Add(new Border { Height = meta.SpaceHeight });
                }

                var row = BuildRow(prop.name, meta, BuildTexturePropertyEditor(prop, meta));
                stack.Children.Add(WrapWithShowWhen(row, meta));
            }

            _bodyContent.Children.Add(CreateSection("Textures", stack, ArcIcons.Image, ArcDesignTokenKind.Success));
        }

        if (samplerProps.Count > 0)
        {
            var stack = new StackPanel { Spacing = 6, Margin = new Thickness(12, 8, 12, 10) };
            for (var i = 0; i < samplerProps.Count; i++)
            {
                var (prop, meta) = samplerProps[i];
                var row = BuildRow(prop.name, meta, BuildSamplerPropertyEditor(prop, meta));
                stack.Children.Add(WrapWithShowWhen(row, meta));
            }

            _bodyContent.Children.Add(CreateSection("Samplers", stack, ArcIcons.Layers, ArcDesignTokenKind.TextSecondary));
        }
    }

    private Control BuildShaderSection()
    {
        var effectiveShader = _document.Shader == Guid.Empty ? MaterialPropertyPacker.STANDARD_LIT_SHADER_GUID : _document.Shader;
        var stack = new StackPanel { Spacing = 6, Margin = new Thickness(12, 8, 12, 10) };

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

        stack.Children.Add(BuildRow("Shader", InspectorPropertyMetadata.Empty, picker));

        if (!string.IsNullOrEmpty(_cachedShaderName))
        {
            var nameText = new TextBlock
            {
                Text = _cachedShaderName,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
            };
            ArcTokens.Bind(nameText, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);
            stack.Children.Add(BuildRow("Shader Name", InspectorPropertyMetadata.Empty, nameText));
        }

        return CreateSection("Shader", stack, ArcIcons.Sparkles, ArcDesignTokenKind.Warning);
    }

    private Control BuildScalarPropertyEditor(PropertySemantic prop, InspectorPropertyMetadata meta, Action onMutated)
    {
        var val = ResolveCurrentValue(prop);
        var typeSpan = prop.type.AsSpan().Trim();

        if (meta.IsReadOnly)
        {
            var roText = new TextBlock
            {
                Text = val?.ToString() ?? string.Empty,
                FontSize = 11.5,
                FontFamily = new FontFamily("JetBrainsMono NFM, Consolas, Monospace"),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            ArcTokens.Bind(roText, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);
            return roText;
        }

        if (typeSpan.Equals("float", StringComparison.OrdinalIgnoreCase))
        {
            var cur = val is float f ? f : (val is IConvertible c ? c.ToSingle(null) : 0.0f);
            if (meta.HasSlider && meta.Min.HasValue && meta.Max.HasValue)
            {
                return StudioInspectorWidgets.CreateBoundedSliderControl(cur, meta.Min.Value, meta.Max.Value, isInteger: false, meta.IsDelayed, null,
                    next =>
                    {
                        _document.Properties[prop.name] = JsonSerializer.SerializeToElement((float)next, MaterialAssetDocumentContext.Default.Single);
                        UpdateDirtyState();
                        onMutated();
                    },
                    (_, endVal) =>
                    {
                        _document.Properties[prop.name] = JsonSerializer.SerializeToElement((float)endVal, MaterialAssetDocumentContext.Default.Single);
                        UpdateDirtyState();
                        onMutated();
                    });
            }

            return BuildSingleFloatBox(cur, meta.Min, meta.Max, meta.IsDelayed, next =>
            {
                _document.Properties[prop.name] = JsonSerializer.SerializeToElement(next, MaterialAssetDocumentContext.Default.Single);
                UpdateDirtyState();
                onMutated();
            });
        }

        if (typeSpan.Equals("float2", StringComparison.OrdinalIgnoreCase))
        {
            var f2 = val is float2 v ? v : float2.zero;
            return BuildVectorBox(new[] { f2.x, f2.y }, new[] { "X", "Y" }, isColor: false, hasAlpha: false, arr =>
            {
                _document.Properties[prop.name] = JsonSerializer.SerializeToElement(new[] { arr[0], arr[1] }, MaterialAssetDocumentContext.Default.SingleArray);
                UpdateDirtyState();
                onMutated();
            }, isDelayed: meta.IsDelayed);
        }

        if (typeSpan.Equals("float3", StringComparison.OrdinalIgnoreCase))
        {
            var f3 = val is float3 v ? v : float3.zero;
            return BuildVectorBox(new[] { f3.x, f3.y, f3.z }, new[] { "X", "Y", "Z" }, meta.IsColor, hasAlpha: false, arr =>
            {
                _document.Properties[prop.name] = JsonSerializer.SerializeToElement(new[] { arr[0], arr[1], arr[2] }, MaterialAssetDocumentContext.Default.SingleArray);
                UpdateDirtyState();
                onMutated();
            }, meta.IsHdr, meta.ShowAlpha, meta.IsDelayed);
        }

        if (typeSpan.Equals("float4", StringComparison.OrdinalIgnoreCase) || typeSpan.Equals("quaternion", StringComparison.OrdinalIgnoreCase))
        {
            var f4 = val is float4 v ? v : float4.zero;
            return BuildVectorBox(new[] { f4.x, f4.y, f4.z, f4.w }, new[] { "X", "Y", "Z", "W" }, meta.IsColor, hasAlpha: true, arr =>
            {
                _document.Properties[prop.name] = JsonSerializer.SerializeToElement(new[] { arr[0], arr[1], arr[2], arr[3] }, MaterialAssetDocumentContext.Default.SingleArray);
                UpdateDirtyState();
                onMutated();
            }, meta.IsHdr, meta.ShowAlpha, meta.IsDelayed);
        }

        if (typeSpan.Equals("int", StringComparison.OrdinalIgnoreCase))
        {
            var cur = val is int iv ? iv : (val is IConvertible c ? c.ToInt32(null) : 0);
            if (meta.IsToggle)
            {
                var cb = new Checkbox { IsChecked = cur != 0, VerticalAlignment = VerticalAlignment.Center };
                cb.IsCheckedChanged += (_, _) =>
                {
                    _document.Properties[prop.name] = JsonSerializer.SerializeToElement(cb.IsChecked == true ? 1 : 0, MaterialAssetDocumentContext.Default.Int32);
                    UpdateDirtyState();
                    onMutated();
                };
                return cb;
            }

            if (meta.EnumOptions is { Length: > 0 } intOpts)
            {
                var indices = new List<int>(intOpts.Length);
                for (var k = 0; k < intOpts.Length; k++)
                {
                    indices.Add(k);
                }

                var combo = new Select
                {
                    ItemsSource = indices,
                    SelectedItem = Math.Clamp(cur, 0, intOpts.Length - 1),
                    Size = ControlSize.Small,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    TextSelector = v => v is int idx && idx >= 0 && idx < intOpts.Length ? intOpts[idx] : string.Empty,
                };
                combo.SelectionChanged += (_, _) =>
                {
                    if (combo.SelectedItem is int nextIdx)
                    {
                        _document.Properties[prop.name] = JsonSerializer.SerializeToElement(nextIdx, MaterialAssetDocumentContext.Default.Int32);
                        UpdateDirtyState();
                        onMutated();
                    }
                };
                return combo;
            }

            if (meta.HasSlider && meta.Min.HasValue && meta.Max.HasValue)
            {
                return StudioInspectorWidgets.CreateBoundedSliderControl(cur, meta.Min.Value, meta.Max.Value, isInteger: true, meta.IsDelayed, null,
                    next =>
                    {
                        _document.Properties[prop.name] = JsonSerializer.SerializeToElement((int)Math.Round(next), MaterialAssetDocumentContext.Default.Int32);
                        UpdateDirtyState();
                        onMutated();
                    },
                    (_, endVal) =>
                    {
                        _document.Properties[prop.name] = JsonSerializer.SerializeToElement((int)Math.Round(endVal), MaterialAssetDocumentContext.Default.Int32);
                        UpdateDirtyState();
                        onMutated();
                    });
            }

            var scrub = new ScrubInput
            {
                Size = ControlSize.Small,
                Minimum = meta.Min ?? double.NegativeInfinity,
                Maximum = meta.Max ?? double.PositiveInfinity,
                Step = 1,
                FineStep = 1,
                CoarseStep = 10,
                Precision = 0,
                PixelsPerStep = 4,
                Value = cur,
                Label = StudioInspectorWidgets.CreateAxisHandleContent(null, null),
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            if (meta.IsDelayed)
            {
                scrub.ValueCommitted += (_, e) =>
                {
                    _document.Properties[prop.name] = JsonSerializer.SerializeToElement((int)Math.Round(e.NewValue), MaterialAssetDocumentContext.Default.Int32);
                    UpdateDirtyState();
                    onMutated();
                };
            }
            else
            {
                scrub.ValueChanged += (_, e) =>
                {
                    if (e.ChangeSource == ScrubInputChangeSource.Programmatic)
                    {
                        return;
                    }

                    _document.Properties[prop.name] = JsonSerializer.SerializeToElement((int)Math.Round(e.NewValue), MaterialAssetDocumentContext.Default.Int32);
                    UpdateDirtyState();
                    onMutated();
                };
            }
            return scrub;
        }

        if (typeSpan.Equals("uint", StringComparison.OrdinalIgnoreCase))
        {
            var cur = val is uint uv ? uv : (val is IConvertible c ? (uint)Math.Max(0, c.ToInt64(null)) : 0u);
            if (meta.IsToggle)
            {
                var cb = new Checkbox { IsChecked = cur != 0u, VerticalAlignment = VerticalAlignment.Center };
                cb.IsCheckedChanged += (_, _) =>
                {
                    _document.Properties[prop.name] = JsonSerializer.SerializeToElement(cb.IsChecked == true ? 1u : 0u, MaterialAssetDocumentContext.Default.UInt32);
                    UpdateDirtyState();
                    onMutated();
                };
                return cb;
            }

            if (meta.EnumOptions is { Length: > 0 } uintOpts)
            {
                var indices = new List<int>(uintOpts.Length);
                for (var k = 0; k < uintOpts.Length; k++)
                {
                    indices.Add(k);
                }

                var combo = new Select
                {
                    ItemsSource = indices,
                    SelectedItem = Math.Clamp((int)Math.Min(cur, int.MaxValue), 0, uintOpts.Length - 1),
                    Size = ControlSize.Small,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    TextSelector = v => v is int idx && idx >= 0 && idx < uintOpts.Length ? uintOpts[idx] : string.Empty,
                };
                combo.SelectionChanged += (_, _) =>
                {
                    if (combo.SelectedItem is int nextIdx)
                    {
                        _document.Properties[prop.name] = JsonSerializer.SerializeToElement((uint)Math.Max(0, nextIdx), MaterialAssetDocumentContext.Default.UInt32);
                        UpdateDirtyState();
                        onMutated();
                    }
                };
                return combo;
            }

            var effMin = Math.Max(0.0, meta.Min ?? 0.0);
            if (meta.HasSlider && meta.Max.HasValue && meta.Max.Value > effMin)
            {
                return StudioInspectorWidgets.CreateBoundedSliderControl(cur, effMin, meta.Max.Value, isInteger: true, meta.IsDelayed, null,
                    next =>
                    {
                        _document.Properties[prop.name] = JsonSerializer.SerializeToElement((uint)Math.Max(0, Math.Round(next)), MaterialAssetDocumentContext.Default.UInt32);
                        UpdateDirtyState();
                        onMutated();
                    },
                    (_, endVal) =>
                    {
                        _document.Properties[prop.name] = JsonSerializer.SerializeToElement((uint)Math.Max(0, Math.Round(endVal)), MaterialAssetDocumentContext.Default.UInt32);
                        UpdateDirtyState();
                        onMutated();
                    });
            }

            var scrub = new ScrubInput
            {
                Size = ControlSize.Small,
                Minimum = effMin,
                Maximum = meta.Max ?? double.PositiveInfinity,
                Step = 1,
                FineStep = 1,
                CoarseStep = 10,
                Precision = 0,
                PixelsPerStep = 4,
                Value = cur,
                Label = StudioInspectorWidgets.CreateAxisHandleContent(null, null),
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            if (meta.IsDelayed)
            {
                scrub.ValueCommitted += (_, e) =>
                {
                    _document.Properties[prop.name] = JsonSerializer.SerializeToElement((uint)Math.Max(0, Math.Round(e.NewValue)), MaterialAssetDocumentContext.Default.UInt32);
                    UpdateDirtyState();
                    onMutated();
                };
            }
            else
            {
                scrub.ValueChanged += (_, e) =>
                {
                    if (e.ChangeSource == ScrubInputChangeSource.Programmatic)
                    {
                        return;
                    }

                    _document.Properties[prop.name] = JsonSerializer.SerializeToElement((uint)Math.Max(0, Math.Round(e.NewValue)), MaterialAssetDocumentContext.Default.UInt32);
                    UpdateDirtyState();
                    onMutated();
                };
            }
            return scrub;
        }

        if (typeSpan.Equals("bool", StringComparison.OrdinalIgnoreCase))
        {
            var cur = val is uint uVal ? uVal != 0 : (val is bool bVal && bVal);
            var cb = new Checkbox { IsChecked = cur, VerticalAlignment = VerticalAlignment.Center };
            cb.IsCheckedChanged += (_, _) =>
            {
                _document.Properties[prop.name] = JsonSerializer.SerializeToElement(cb.IsChecked == true, MaterialAssetDocumentContext.Default.Boolean);
                UpdateDirtyState();
                onMutated();
            };
            return cb;
        }

        return new TextBlock { Text = $"{prop.type} (unsupported)", FontSize = 11, Opacity = 0.55, VerticalAlignment = VerticalAlignment.Center };
    }

    private Control BuildTexturePropertyEditor(PropertySemantic prop, InspectorPropertyMetadata meta)
    {
        var currentGuid = _document.Textures.TryGetValue(prop.name, out var existing) ? existing : Guid.Empty;
        var picker = new AssetPickerControl
        {
            Workspace = _workspace,
            ExpectedAssetType = AssetType.Texture,
            SelectedGuid = currentGuid,
            IsReadOnly = meta.IsReadOnly,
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

    private Control BuildSamplerPropertyEditor(PropertySemantic prop, InspectorPropertyMetadata meta)
    {
        var currentSampler = MaterialPropertyPacker.ResolveSamplerType(prop, _document.Properties);
        var options = new List<StaticSamplerType>((int)StaticSamplerType.Count);
        for (var i = 0; i < (int)StaticSamplerType.Count; i++)
        {
            options.Add((StaticSamplerType)i);
        }

        var combo = new Select
        {
            ItemsSource = options,
            SelectedItem = currentSampler,
            Size = ControlSize.Small,
            MinWidth = 0,
            IsEnabled = !meta.IsReadOnly,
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

    private static Control BuildSingleFloatBox(float initialValue, double? minimum, double? maximum, bool isDelayed, Action<float> onChanged)
    {
        var scrub = new ScrubInput
        {
            Size = ControlSize.Small,
            Minimum = minimum ?? double.NegativeInfinity,
            Maximum = maximum ?? double.PositiveInfinity,
            Step = 0.05,
            FineStep = 0.005,
            CoarseStep = 0.5,
            Precision = 4,
            PixelsPerStep = 2,
            Value = initialValue,
            Label = StudioInspectorWidgets.CreateAxisHandleContent(null, null),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        if (isDelayed)
        {
            scrub.ValueCommitted += (_, e) => onChanged((float)e.NewValue);
        }
        else
        {
            scrub.ValueChanged += (_, e) =>
            {
                if (e.ChangeSource != ScrubInputChangeSource.Programmatic)
                {
                    onChanged((float)e.NewValue);
                }
            };
        }
        return scrub;
    }

    private static Control BuildVectorBox(float[] values, string[] labels, bool isColor, bool hasAlpha, Action<float[]> onChanged, bool isHdr = false, bool showAlphaChannel = true, bool isDelayed = false)
    {
        return StudioInspectorWidgets.CreateVectorOrColorRow(values, labels, isColor, hasAlpha, onChanged, isHdr, showAlphaChannel, isByteColor: false, isDelayed: isDelayed);
    }

    private static Grid BuildRow(string label, InspectorPropertyMetadata meta, Control editor)
    {
        var display = string.IsNullOrEmpty(meta.DisplayName) ? StudioInspectorWidgets.HumanizeIdentifier(label) : meta.DisplayName;
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("42*,58*"), ColumnSpacing = 10 };
        var labelText = new TextBlock
        {
            Text = display,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ArcTokens.Bind(labelText, TextBlock.ForegroundProperty, meta.IsReadOnly ? ArcDesignTokenKind.TextMuted : ArcDesignTokenKind.TextSecondary);
        var defaultTip = string.Equals(display, label, StringComparison.Ordinal) ? label : $"{display} ({label})";
        ToolTip.SetTip(labelText, string.IsNullOrEmpty(meta.Tooltip) ? defaultTip : $"{meta.Tooltip}\n[{label}]");
        Grid.SetColumn(labelText, 0);
        Grid.SetColumn(editor, 1);
        row.Children.Add(labelText);
        row.Children.Add(editor);
        return row;
    }

    private Control CreateSection(string header, Control content, Geometry icon, ArcDesignTokenKind iconToken)
    {
        var expanded = !_sectionExpandedStates.TryGetValue(header, out var stored) || stored;
        return StudioInspectorWidgets.CreateFlatCollapsibleSection(header, content, icon, iconToken, expanded, next => _sectionExpandedStates[header] = next);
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

    private static string SerializeDocument(MaterialAssetDocument doc)
    {
        return JsonSerializer.Serialize(doc, MaterialAssetDocumentContext.Default.MaterialAssetDocument);
    }
}
