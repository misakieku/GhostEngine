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
public sealed class RetargetProfileEditorControl : AssetDocumentEditorBase
{
    private readonly StackPanel _bodyContent;

    private RetargetProfile _profile = new();
    private Guid _sourceModelGuid;
    private Guid _targetModelGuid;
    private string[] _sourceBones = Array.Empty<string>();
    private string[] _targetBones = Array.Empty<string>();

    public RetargetProfileEditorControl(string assetPath, StudioWorkspaceContext workspace)
        : base(assetPath, workspace)
    {
        _bodyContent = new StackPanel { Spacing = 10, Margin = new Thickness(12) };
        var bodyScroll = new ScrollViewer
        {
            Content = _bodyContent,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };

        var dock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(HeaderChrome, global::Avalonia.Controls.Dock.Top);
        DockPanel.SetDock(FooterChrome, global::Avalonia.Controls.Dock.Bottom);
        dock.Children.Add(HeaderChrome);
        dock.Children.Add(FooterChrome);
        dock.Children.Add(bodyScroll);

        Content = dock;

        LoadFromDisk();
        RebuildBody();
    }

    public override bool Save()
    {
        try
        {
            var json = _profile.ToJson();
            _workspace.FileWatcher?.SuppressPath(_assetPath);
            File.WriteAllText(_assetPath, json);
            ClearDirty($"Saved '{Path.GetFileName(_assetPath)}'.");
            return true;
        }
        catch (Exception ex)
        {
            Logger.Error($"Failed to save RetargetProfile '{_assetPath}': {ex.Message}");
            StatusMessage = $"Save failed: {ex.Message}";
            return false;
        }
    }

    public override void Revert()
    {
        LoadFromDisk();
        StatusMessage = "Reverted unsaved changes.";
        RebuildBody();
    }

    protected override string GetDefaultStatusText()
    {
        return "Pick Source & Target FBX rigs to run Auto-Match Humanoid, or edit mappings manually.";
    }

    protected override void UpdateHeaderAndFooter()
    {
        HeaderTitle.Text = $"{_profile.Name}  ({_profile.BoneMappings.Count} mappings)";
        base.UpdateHeaderAndFooter();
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
        ClearDirty();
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

        var names = new string[inspection.Bones.Count];
        for (var i = 0; i < inspection.Bones.Count; i++)
        {
            names[i] = inspection.Bones[i].Name;
        }
        return names;
    }

    private void RebuildBody()
    {
        _bodyContent.Children.Clear();

        var setupStack = new StackPanel { Spacing = 6 };
        setupStack.Children.Add(new TextBlock { Text = "Profile & Auto-Match", FontSize = 12.5, FontWeight = FontWeight.SemiBold });

        setupStack.Children.Add(CreateRow("Profile Name", CreateInput(_profile.Name, v => { _profile.Name = v; MarkDirty(); })));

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
            MarkDirty();
        };
        setupStack.Children.Add(CreateRow("Scale Pelvis Translation", scalePelvisCheck));

        var srcPicker = new AssetPickerControl { Workspace = _workspace, ExpectedAssetType = AssetType.EntityPrefab, SelectedGuid = _sourceModelGuid };
        srcPicker.AssetChanged += guid =>
        {
            _sourceModelGuid = guid;
            _sourceBones = LoadBonesFromModelGuid(guid);
            StatusMessage = $"Loaded {_sourceBones.Length} source bones.";
            RebuildBody();
        };

        var tgtPicker = new AssetPickerControl { Workspace = _workspace, ExpectedAssetType = AssetType.EntityPrefab, SelectedGuid = _targetModelGuid };
        tgtPicker.AssetChanged += guid =>
        {
            _targetModelGuid = guid;
            _targetBones = LoadBonesFromModelGuid(guid);
            StatusMessage = $"Loaded {_targetBones.Length} target bones.";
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
            MarkDirty($"Auto-matched {_profile.BoneMappings.Count} humanoid bone pairs ({_sourceBones.Length} src -> {_targetBones.Length} tgt).");
            RebuildBody();
        };
        setupStack.Children.Add(autoMatchBtn);

        _bodyContent.Children.Add(WrapCard(setupStack));

        var mapStack = new StackPanel { Spacing = 6 };
        var mapHeader = new DockPanel();
        var mapTitle = new TextBlock { Text = $"Bone Mappings ({_profile.BoneMappings.Count})", FontSize = 12.5, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var addMapBtn = new ArcButton { Content = "+ Add Mapping", Variant = ButtonVariant.Secondary, Size = ControlSize.Small };
        addMapBtn.Click += (_, _) =>
        {
            _profile.BoneMappings.Add(new RetargetBoneMapping { SourceBone = string.Empty, TargetBone = string.Empty });
            MarkDirty();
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

            var srcIn = CreateInput(m.SourceBone, v => { m.SourceBone = v; MarkDirty(); }, "Source bone");
            var tgtIn = CreateInput(m.TargetBone, v => { m.TargetBone = v; MarkDirty(); }, "Target bone");

            var detectedSlot = RetargetProfile.ClassifyHumanoidBone(m.SourceBone);
            var slotLbl = new TextBlock
            {
                Text = detectedSlot == HumanoidBoneSlot.None ? "Custom" : detectedSlot.ToString(),
                FontSize = 11,
                FontFamily = MonoFont,
                VerticalAlignment = VerticalAlignment.Center,
            };
            ArcTokens.Bind(slotLbl, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);

            var delBtn = new ArcButton { Content = "X", Variant = ButtonVariant.Ghost, Size = ControlSize.Small, Width = 28 };
            delBtn.Click += (_, _) =>
            {
                _profile.BoneMappings.RemoveAt(idx);
                MarkDirty();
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
}
