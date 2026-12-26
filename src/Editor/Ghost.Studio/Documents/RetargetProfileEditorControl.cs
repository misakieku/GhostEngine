using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Ghost.AssetForge.Core.Bakers;
using Ghost.Core;
using Ghost.Core.Animation;
using Ghost.Studio.Controls;
using Ghost.Studio.Services;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;

namespace Ghost.Studio.Documents;

/// <summary>
/// Multi-tab document editor for <c>.gretarget</c> cross-rig <see cref="RetargetProfile"/> files,
/// supporting source/target FBX skeleton inspection, one-click humanoid auto-matching, and manual bone-pair overrides.
/// </summary>
public sealed class RetargetProfileEditorControl : UserControl, IAssetDocumentTab
{
    public const string EXTENSION = ".gretarget";

    private readonly string _assetPath;
    private readonly StudioWorkspaceContext _workspace;
    private readonly TextBlock _headerTitle;
    private readonly TextBlock _headerPath;
    private readonly StackPanel _bodyContent;
    private readonly ArcButton _revertBtn;
    private readonly ArcButton _saveBtn;
    private readonly TextBlock _statusText;

    private RetargetProfile _profile = new();
    private string _baselineJson = string.Empty;
    private Guid _sourceModelGuid;
    private Guid _targetModelGuid;
    private string[] _sourceBones = Array.Empty<string>();
    private string[] _targetBones = Array.Empty<string>();
    private bool _isDirty;
    private string _statusMessage = string.Empty;

    public string AssetPath => _assetPath;
    public string DisplayTitle => Path.GetFileName(_assetPath);
    public bool IsDirty => _isDirty;

    public event Action? DirtyStateChanged;

    public RetargetProfileEditorControl(string assetPath, StudioWorkspaceContext workspace)
    {
        _assetPath = Path.GetFullPath(assetPath);
        _workspace = workspace;

        _headerTitle = new TextBlock { FontSize = 14, FontWeight = FontWeight.SemiBold };
        _headerPath = new TextBlock { FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis };
        ArcTokens.Bind(_headerPath, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);

        var headerStack = new StackPanel { Spacing = 2, Margin = new Thickness(12, 10, 12, 8) };
        headerStack.Children.Add(_headerTitle);
        headerStack.Children.Add(_headerPath);

        var headerBorder = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = headerStack };
        ArcTokens.Bind(headerBorder, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        ArcTokens.Bind(headerBorder, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);

        _bodyContent = new StackPanel { Spacing = 10, Margin = new Thickness(12) };
        var bodyScroll = new ScrollViewer
        {
            Content = _bodyContent,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };

        _revertBtn = new ArcButton { Content = "Revert", Variant = ButtonVariant.Secondary, Size = ControlSize.Small };
        _revertBtn.Click += (_, _) => Revert();

        _saveBtn = new ArcButton { Content = "Save", Variant = ButtonVariant.Primary, Size = ControlSize.Small };
        _saveBtn.Click += (_, _) => Save();

        var footerButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        footerButtons.Children.Add(_revertBtn);
        footerButtons.Children.Add(_saveBtn);

        _statusText = new TextBlock { FontSize = 11 };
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
            var json = _profile.ToJson();
            _workspace.FileWatcher?.SuppressPath(_assetPath);
            File.WriteAllText(_assetPath, json);
            _baselineJson = json;
            _statusMessage = $"Saved '{Path.GetFileName(_assetPath)}'.";
            UpdateDirtyState();
            return true;
        }
        catch (Exception ex)
        {
            Logger.Error($"Failed to save RetargetProfile '{_assetPath}': {ex.Message}");
            _statusMessage = $"Save failed: {ex.Message}";
            UpdateHeaderAndFooter();
            return false;
        }
    }

    public void Revert()
    {
        LoadFromDisk();
        _statusMessage = "Reverted unsaved changes.";
        RebuildBody();
    }

    private void LoadFromDisk()
    {
        if (File.Exists(_assetPath))
        {
            try
            {
                _profile = RetargetProfile.FromJson(File.ReadAllText(_assetPath)) ?? new RetargetProfile { Name = Path.GetFileNameWithoutExtension(_assetPath) };
            }
            catch (Exception ex)
            {
                Logger.Warning($"Failed to parse RetargetProfile '{_assetPath}': {ex.Message}");
                _profile = new RetargetProfile { Name = Path.GetFileNameWithoutExtension(_assetPath) };
            }
        }
        else
        {
            _profile = new RetargetProfile { Name = Path.GetFileNameWithoutExtension(_assetPath) };
        }

        _profile.BoneMappings ??= new List<RetargetBoneMapping>();
        _baselineJson = _profile.ToJson();
        UpdateDirtyState();
    }

    private void UpdateDirtyState()
    {
        var cur = _profile.ToJson();
        var nextDirty = !string.Equals(cur, _baselineJson, StringComparison.Ordinal);
        var changed = nextDirty != _isDirty;
        _isDirty = nextDirty;
        UpdateHeaderAndFooter();
        if (changed)
        {
            DirtyStateChanged?.Invoke();
        }
    }

    private void UpdateHeaderAndFooter()
    {
        _headerTitle.Text = $"{_profile.Name}  ({_profile.BoneMappings.Count} mappings)";
        _headerPath.Text = _assetPath;
        _revertBtn.IsEnabled = _isDirty;
        _saveBtn.IsEnabled = _isDirty;
        _statusText.Text = string.IsNullOrEmpty(_statusMessage) ? "Pick Source & Target FBX rigs to run Auto-Match Humanoid, or edit mappings manually." : _statusMessage;
    }

    private string[] LoadBonesFromModelGuid(Guid guid)
    {
        if (guid == Guid.Empty || _workspace.AssetCatalog == null || !_workspace.AssetCatalog.TryGetByGuid(guid, out var entry))
        {
            return Array.Empty<string>();
        }

        if (string.IsNullOrWhiteSpace(entry.FullSourcePath) || !File.Exists(entry.FullSourcePath))
        {
            return Array.Empty<string>();
        }

        var inspection = MeshBaker.InspectModelAnimation(entry.FullSourcePath);
        if (!inspection.IsSuccess || !inspection.HasSkeleton)
        {
            return Array.Empty<string>();
        }

        return inspection.Bones.Select(b => b.Name).ToArray();
    }

    private void RebuildBody()
    {
        _bodyContent.Children.Clear();

        // Profile settings & Auto-Match card.
        var setupStack = new StackPanel { Spacing = 6 };
        setupStack.Children.Add(new TextBlock { Text = "Profile & Auto-Match", FontSize = 12.5, FontWeight = FontWeight.SemiBold });

        var nameInput = new ArcInput { IsLabelVisible = false, Size = ControlSize.Small, Text = _profile.Name };
        nameInput.LostFocus += (_, _) => { _profile.Name = nameInput.Text ?? string.Empty; UpdateDirtyState(); };
        setupStack.Children.Add(CreateRow("Profile Name", nameInput));

        var scalePelvisCheck = new Checkbox
        {
            IsChecked = _profile.ScalePelvisTranslation,
            MinHeight = 24,
            Height = 24,
            VerticalAlignment = VerticalAlignment.Center,
        };
        scalePelvisCheck.IsCheckedChanged += (_, _) =>
        {
            _profile.ScalePelvisTranslation = scalePelvisCheck.IsChecked == true;
            UpdateDirtyState();
        };
        setupStack.Children.Add(CreateRow("Scale Pelvis Translation", scalePelvisCheck));

        var srcPicker = new AssetPickerControl { Workspace = _workspace, ExpectedAssetType = AssetType.EntityPrefab, SelectedGuid = _sourceModelGuid };
        srcPicker.AssetChanged += guid =>
        {
            _sourceModelGuid = guid;
            _sourceBones = LoadBonesFromModelGuid(guid);
            _statusMessage = $"Loaded {_sourceBones.Length} source bones.";
            RebuildBody();
        };

        var tgtPicker = new AssetPickerControl { Workspace = _workspace, ExpectedAssetType = AssetType.EntityPrefab, SelectedGuid = _targetModelGuid };
        tgtPicker.AssetChanged += guid =>
        {
            _targetModelGuid = guid;
            _targetBones = LoadBonesFromModelGuid(guid);
            _statusMessage = $"Loaded {_targetBones.Length} target bones.";
            RebuildBody();
        };

        setupStack.Children.Add(CreateRow($"Source Rig ({_sourceBones.Length} bones)", srcPicker));
        setupStack.Children.Add(CreateRow($"Target Rig ({_targetBones.Length} bones)", tgtPicker));

        var autoMatchBtn = new ArcButton
        {
            Content = "Auto-Match Humanoid Skeletons",
            Variant = ButtonVariant.Primary,
            Size = ControlSize.Small,
            IsEnabled = _sourceBones.Length > 0 && _targetBones.Length > 0,
        };
        autoMatchBtn.Click += (_, _) =>
        {
            var matched = RetargetProfile.AutoMatchHumanoid(_sourceBones, _targetBones, _profile.Name);
            _profile.BoneMappings.Clear();
            _profile.BoneMappings.AddRange(matched.BoneMappings);
            _statusMessage = $"Auto-matched {_profile.BoneMappings.Count} humanoid bone pairs ({_sourceBones.Length} src -> {_targetBones.Length} tgt).";
            UpdateDirtyState();
            RebuildBody();
        };
        setupStack.Children.Add(autoMatchBtn);

        _bodyContent.Children.Add(WrapCard(setupStack));

        // Bone Mappings Table card.
        var mapStack = new StackPanel { Spacing = 6 };
        var mapHeader = new DockPanel();
        var mapTitle = new TextBlock { Text = $"Bone Mappings ({_profile.BoneMappings.Count})", FontSize = 12.5, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var addMapBtn = new ArcButton { Content = "+ Add Mapping", Variant = ButtonVariant.Secondary, Size = ControlSize.Small };
        addMapBtn.Click += (_, _) =>
        {
            _profile.BoneMappings.Add(new RetargetBoneMapping { SourceBone = string.Empty, TargetBone = string.Empty });
            UpdateDirtyState();
            RebuildBody();
        };
        DockPanel.SetDock(addMapBtn, global::Avalonia.Controls.Dock.Right);
        mapHeader.Children.Add(addMapBtn);
        mapHeader.Children.Add(mapTitle);
        mapStack.Children.Add(mapHeader);

        for (var i = 0; i < _profile.BoneMappings.Count; i++)
        {
            var idx = i;
            var m = _profile.BoneMappings[idx];
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("36*,36*,20*,Auto"), ColumnSpacing = 6 };

            var srcIn = new ArcInput { IsLabelVisible = false, Size = ControlSize.Small, PlaceholderText = "Source bone", Text = m.SourceBone };
            srcIn.LostFocus += (_, _) => { m.SourceBone = srcIn.Text ?? string.Empty; UpdateDirtyState(); };

            var tgtIn = new ArcInput { IsLabelVisible = false, Size = ControlSize.Small, PlaceholderText = "Target bone", Text = m.TargetBone };
            tgtIn.LostFocus += (_, _) => { m.TargetBone = tgtIn.Text ?? string.Empty; UpdateDirtyState(); };

            var detectedSlot = RetargetProfile.ClassifyHumanoidBone(m.SourceBone);
            var slotLbl = new TextBlock
            {
                Text = detectedSlot == HumanoidBoneSlot.None ? "Custom" : detectedSlot.ToString(),
                FontSize = 11,
                FontFamily = new FontFamily("JetBrainsMono NFM, Consolas, Monospace"),
                VerticalAlignment = VerticalAlignment.Center,
            };
            ArcTokens.Bind(slotLbl, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);

            var delBtn = new ArcButton { Content = "X", Variant = ButtonVariant.Ghost, Size = ControlSize.Small, Width = 28 };
            delBtn.Click += (_, _) =>
            {
                _profile.BoneMappings.RemoveAt(idx);
                UpdateDirtyState();
                RebuildBody();
            };

            Grid.SetColumn(srcIn, 0);
            Grid.SetColumn(tgtIn, 1);
            Grid.SetColumn(slotLbl, 2);
            Grid.SetColumn(delBtn, 3);
            row.Children.Add(srcIn);
            row.Children.Add(tgtIn);
            row.Children.Add(slotLbl);
            row.Children.Add(delBtn);
            mapStack.Children.Add(row);
        }

        _bodyContent.Children.Add(WrapCard(mapStack));
        UpdateHeaderAndFooter();
    }

    private static Border WrapCard(Control child)
    {
        var border = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(10), Child = child };
        ArcTokens.Bind(border, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        ArcTokens.Bind(border, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);
        return border;
    }

    private static Control CreateRow(string label, Control editor)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("35*,65*"), ColumnSpacing = 8 };
        var lbl = new TextBlock { Text = label, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        ArcTokens.Bind(lbl, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);
        Grid.SetColumn(lbl, 0);
        Grid.SetColumn(editor, 1);
        row.Children.Add(lbl);
        row.Children.Add(editor);
        return row;
    }
}
