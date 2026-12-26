using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Ghost.AssetForge.Core.Bakers;
using Ghost.AssetForge.Core.Models;
using Ghost.Core;
using Ghost.Core.Animation;
using Ghost.Studio.Controls;
using Ghost.Studio.Services;
using System.Text.Json;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;

namespace Ghost.Studio.Documents;

/// <summary>
/// Multi-tab document editor for rigged <c>.fbx</c> animation assets:
/// provides a searchable Skeleton &amp; Socket hierarchy editor and a Clips &amp; Notify Timeline editor
/// backed directly by the model's <c>.meta</c> (<see cref="MeshBakeSettings"/>).
/// </summary>
public sealed class AnimationAssetEditorControl : UserControl, IAssetDocumentTab
{
    private sealed class BoneTreeNode
    {
        public required ModelBoneInspectionInfo Info { get; init; }
        public List<BoneTreeNode> Children { get; } = new();
        public string DisplayLabel => $"[{Info.Index}] {Info.Name}";
    }

    private readonly string _assetPath;
    private readonly StudioWorkspaceContext _workspace;
    private readonly TextBlock _headerTitle;
    private readonly TextBlock _headerPath;
    private readonly TextBlock _headerSubtitle;
    private readonly TextBlock _errorBanner;
    private readonly ArcButton _tabSkeletonBtn;
    private readonly ArcButton _tabClipsBtn;
    private readonly ContentControl _activeTabHost;
    private readonly ArcButton _revertBtn;
    private readonly ArcButton _saveBtn;
    private readonly TextBlock _statusText;

    private AssetMetadata _metadata = new();
    private MeshBakeSettings _settings = new();
    private ModelAnimationInspectionResult _inspection = new();
    private string _baselineSettingsJson = string.Empty;
    private bool _isDirty;
    private string _statusMessage = string.Empty;

    private int _activeTabIndex; // 0 = Skeleton & Sockets, 1 = Clips & Notifies
    private string _boneFilter = string.Empty;
    private ModelBoneInspectionInfo? _selectedBone;
    private int _selectedSocketIndex = -1;
    private int _selectedClipIndex = -1;
    private int _selectedNotifyIndex = -1;
    private float _playheadTime;
    private bool _isPlaying;
    private DispatcherTimer? _playbackTimer;
    private AnimationTimelineCanvas? _timelineCanvas;
    private TextBlock? _playheadLabel;

    public string AssetPath => _assetPath;
    public string DisplayTitle => $"{Path.GetFileName(_assetPath)} (Anim)";
    public bool IsDirty => _isDirty;

    public event Action? DirtyStateChanged;

    public AnimationAssetEditorControl(string assetPath, StudioWorkspaceContext workspace)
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

        _tabSkeletonBtn = new ArcButton { Content = "Skeleton & Sockets", Variant = ButtonVariant.Primary, Size = ControlSize.Small };
        _tabSkeletonBtn.Click += (_, _) => SwitchTab(0);
        _tabClipsBtn = new ArcButton { Content = "Clips & Notify Timeline", Variant = ButtonVariant.Secondary, Size = ControlSize.Small };
        _tabClipsBtn.Click += (_, _) => SwitchTab(1);

        var tabBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 6, 0, 0) };
        tabBar.Children.Add(_tabSkeletonBtn);
        tabBar.Children.Add(_tabClipsBtn);

        var headerStack = new StackPanel { Spacing = 2, Margin = new Thickness(12, 10, 12, 8) };
        headerStack.Children.Add(_headerTitle);
        headerStack.Children.Add(_headerPath);
        headerStack.Children.Add(_headerSubtitle);
        headerStack.Children.Add(_errorBanner);
        headerStack.Children.Add(tabBar);

        var headerBorder = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = headerStack };
        ArcTokens.Bind(headerBorder, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        ArcTokens.Bind(headerBorder, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);

        _activeTabHost = new ContentControl();

        _revertBtn = new ArcButton { Content = "Revert", Variant = ButtonVariant.Secondary, Size = ControlSize.Small };
        _revertBtn.Click += (_, _) => Revert();

        _saveBtn = new ArcButton { Content = "Save", Variant = ButtonVariant.Secondary, Size = ControlSize.Small };
        _saveBtn.Click += (_, _) => Save();

        var saveReimportBtn = new ArcButton { Content = "Save & Reimport", Variant = ButtonVariant.Primary, Size = ControlSize.Small };
        saveReimportBtn.Click += (_, _) =>
        {
            if (Save())
            {
                _workspace.AssetImportService?.EnqueueReimport(_assetPath, forceRebake: true);
                _statusMessage = "Saved metadata and queued reimport.";
                UpdateHeaderAndFooter();
            }
        };

        var footerButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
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
        dock.Children.Add(_activeTabHost);

        Content = dock;
        ArcTokens.Bind(this, BackgroundProperty, ArcDesignTokenKind.Surface);

        LoadFromDisk();
        RebuildActiveTab();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        StopPlaybackTimer();
        base.OnDetachedFromVisualTree(e);
    }

    public bool Save()
    {
        try
        {
            var metaPath = _assetPath + ".meta";
            _metadata = _metadata with { Settings = _settings };
            _workspace.FileWatcher?.SuppressPath(metaPath);
            _workspace.ProjectService.SaveMetadata(metaPath, _metadata);
            _baselineSettingsJson = JsonSerializer.Serialize(_settings);
            _statusMessage = $"Saved '{Path.GetFileName(metaPath)}'.";
            UpdateDirtyState();
            return true;
        }
        catch (Exception ex)
        {
            Logger.Error($"Failed to save animation metadata for '{_assetPath}': {ex.Message}");
            _statusMessage = $"Save failed: {ex.Message}";
            UpdateHeaderAndFooter();
            return false;
        }
    }

    public void Revert()
    {
        LoadFromDisk();
        _statusMessage = "Reverted unsaved changes.";
        RebuildActiveTab();
    }

    private void LoadFromDisk()
    {
        var meta = _workspace.ProjectService.GetOrCreateMetadata(_assetPath);
        _metadata = meta ?? new AssetMetadata { Id = Guid.NewGuid(), Type = AssetType.EntityPrefab };
        _settings = _metadata.Settings as MeshBakeSettings ?? new MeshBakeSettings();
        _settings.Sockets ??= new List<SocketAuthoringEntry>();
        _settings.ClipNotifies ??= new List<ClipNotifyAuthoringEntry>();
        _metadata = _metadata with { Settings = _settings };
        _baselineSettingsJson = JsonSerializer.Serialize(_settings);

        _inspection = MeshBaker.InspectModelAnimation(_assetPath, _settings);
        if (_inspection.Bones.Count > 0 && _selectedBone == null)
        {
            _selectedBone = _inspection.Bones[0];
        }
        if (_inspection.Clips.Count > 0 && (_selectedClipIndex < 0 || _selectedClipIndex >= _inspection.Clips.Count))
        {
            _selectedClipIndex = 0;
        }
        if (_settings.Sockets.Count > 0 && _selectedSocketIndex < 0)
        {
            _selectedSocketIndex = 0;
        }

        UpdateDirtyState();
    }

    private void SwitchTab(int tabIndex)
    {
        if (_activeTabIndex == tabIndex)
        {
            return;
        }

        StopPlaybackTimer();
        _activeTabIndex = tabIndex;
        _tabSkeletonBtn.Variant = _activeTabIndex == 0 ? ButtonVariant.Primary : ButtonVariant.Secondary;
        _tabClipsBtn.Variant = _activeTabIndex == 1 ? ButtonVariant.Primary : ButtonVariant.Secondary;
        RebuildActiveTab();
    }

    private void UpdateDirtyState()
    {
        var curJson = JsonSerializer.Serialize(_settings);
        var nextDirty = !string.Equals(curJson, _baselineSettingsJson, StringComparison.Ordinal);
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
        _headerTitle.Text = Path.GetFileNameWithoutExtension(_assetPath);
        _headerPath.Text = _assetPath;
        _headerSubtitle.Text = _inspection.HasSkeleton
            ? $"Bones: {_inspection.Bones.Count}  |  Pelvis: #{_inspection.PelvisBoneIndex} (H={_inspection.PelvisRestHeight:F2}m)  |  Clips: {_inspection.Clips.Count}  |  Sockets: {_settings.Sockets.Count}  |  Notifies: {_settings.ClipNotifies.Count}"
            : $"No skeleton found  |  Clips: {_inspection.Clips.Count}";

        _errorBanner.IsVisible = !_inspection.IsSuccess;
        _errorBanner.Text = _inspection.ErrorMessage;

        _revertBtn.IsEnabled = _isDirty;
        _saveBtn.IsEnabled = _isDirty;
        _statusText.Text = string.IsNullOrEmpty(_statusMessage) ? (_isDirty ? "Unsaved changes." : "Up to date.") : _statusMessage;
    }

    private void RebuildActiveTab()
    {
        UpdateHeaderAndFooter();
        _activeTabHost.Content = _activeTabIndex == 0 ? BuildSkeletonAndSocketsTab() : BuildClipsAndTimelineTab();
    }

    private Control BuildSkeletonAndSocketsTab()
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("44*,56*"),
            ColumnSpacing = 12,
            Margin = new Thickness(12),
        };

        // Left: searchable bone hierarchy tree.
        var searchBox = new ArcInput
        {
            IsLabelVisible = false,
            Size = ControlSize.Small,
            PlaceholderText = "Filter bones...",
            Text = _boneFilter,
        };

        var boneTree = new global::Avalonia.Controls.TreeView
        {
            SelectionMode = SelectionMode.Single,
            ItemTemplate = new FuncTreeDataTemplate<BoneTreeNode>(
                (node, _) =>
                {
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                    var nameText = new TextBlock { Text = node.DisplayLabel, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
                    var modeBadge = new TextBlock
                    {
                        Text = node.Info.Index == _inspection.PelvisBoneIndex ? $"{node.Info.RetargetMode} (Pelvis)" : node.Info.RetargetMode.ToString(),
                        FontSize = 10.5,
                        FontFamily = new FontFamily("JetBrainsMono NFM, Consolas, Monospace"),
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    ArcTokens.Bind(modeBadge, TextBlock.ForegroundProperty, node.Info.Index == _inspection.PelvisBoneIndex ? ArcDesignTokenKind.Accent : ArcDesignTokenKind.TextMuted);
                    row.Children.Add(nameText);
                    row.Children.Add(modeBadge);
                    return row;
                },
                node => node.Children),
        };

        void PopulateBoneTree()
        {
            boneTree.ItemsSource = BuildBoneTreeRoots(_boneFilter);
        }
        PopulateBoneTree();

        searchBox.TextChanged += (_, _) =>
        {
            _boneFilter = searchBox.Text ?? string.Empty;
            PopulateBoneTree();
        };

        var rightScroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };

        void RebuildRightPanel()
        {
            rightScroll.Content = BuildBoneAndSocketsInspector(RebuildRightPanel);
        }

        boneTree.SelectionChanged += (_, _) =>
        {
            if (boneTree.SelectedItem is BoneTreeNode node)
            {
                _selectedBone = node.Info;
                RebuildRightPanel();
            }
        };

        var leftDock = new DockPanel { LastChildFill = true };
        var leftTitle = new TextBlock { Text = "Bone Hierarchy", FontSize = 12.5, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(leftTitle, global::Avalonia.Controls.Dock.Top);
        DockPanel.SetDock(searchBox, global::Avalonia.Controls.Dock.Top);
        searchBox.Margin = new Thickness(0, 0, 0, 6);
        leftDock.Children.Add(leftTitle);
        leftDock.Children.Add(searchBox);

        var treeBorder = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(4), Child = boneTree };
        ArcTokens.Bind(treeBorder, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        ArcTokens.Bind(treeBorder, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);
        leftDock.Children.Add(treeBorder);

        RebuildRightPanel();

        Grid.SetColumn(leftDock, 0);
        Grid.SetColumn(rightScroll, 1);
        grid.Children.Add(leftDock);
        grid.Children.Add(rightScroll);
        return grid;
    }

    private List<BoneTreeNode> BuildBoneTreeRoots(string filter)
    {
        var bones = _inspection.Bones;
        if (bones.Count == 0)
        {
            return new List<BoneTreeNode>();
        }

        if (!string.IsNullOrWhiteSpace(filter))
        {
            var flat = new List<BoneTreeNode>();
            for (var i = 0; i < bones.Count; i++)
            {
                if (bones[i].Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                {
                    flat.Add(new BoneTreeNode { Info = bones[i] });
                }
            }
            return flat;
        }

        var nodes = new BoneTreeNode[bones.Count];
        var roots = new List<BoneTreeNode>();
        for (var i = 0; i < bones.Count; i++)
        {
            nodes[i] = new BoneTreeNode { Info = bones[i] };
        }
        for (var i = 0; i < bones.Count; i++)
        {
            var p = bones[i].ParentIndex;
            if (p >= 0 && p < bones.Count && p != i)
            {
                nodes[p].Children.Add(nodes[i]);
            }
            else
            {
                roots.Add(nodes[i]);
            }
        }
        return roots;
    }

    private Control BuildBoneAndSocketsInspector(Action refreshRight)
    {
        var stack = new StackPanel { Spacing = 12 };

        // Selected Bone info card.
        var boneCard = new StackPanel { Spacing = 4 };
        boneCard.Children.Add(new TextBlock { Text = "Selected Bone", FontSize = 12.5, FontWeight = FontWeight.SemiBold });
        if (_selectedBone != null)
        {
            var b = _selectedBone;
            var parentName = b.ParentIndex >= 0 && b.ParentIndex < _inspection.Bones.Count ? _inspection.Bones[b.ParentIndex].Name : "(Root)";
            boneCard.Children.Add(CreateMonoRow("Name", b.Name));
            boneCard.Children.Add(CreateMonoRow("Index / Parent", $"#{b.Index}  <-  #{b.ParentIndex} ({parentName})"));
            boneCard.Children.Add(CreateMonoRow("Name Hash", $"0x{b.NameHash:X16}"));
            boneCard.Children.Add(CreateMonoRow("Retarget Mode", b.RetargetMode.ToString()));
            boneCard.Children.Add(CreateMonoRow("Rest Translation", $"({b.RefTranslation.x:F3}, {b.RefTranslation.y:F3}, {b.RefTranslation.z:F3})"));
            boneCard.Children.Add(CreateMonoRow("Rest Scale", $"({b.RefScale.x:F3}, {b.RefScale.y:F3}, {b.RefScale.z:F3})"));

            var addSocketOnBoneBtn = new ArcButton { Content = $"Add Socket on '{b.Name}'", Variant = ButtonVariant.Secondary, Size = ControlSize.Small, Margin = new Thickness(0, 6, 0, 0) };
            addSocketOnBoneBtn.Click += (_, _) =>
            {
                _settings.Sockets.Add(new SocketAuthoringEntry
                {
                    Name = $"{b.Name}_Socket",
                    BoneName = b.Name,
                    LocalPosition = [0.0f, 0.0f, 0.0f],
                    LocalRotationEulerDeg = [0.0f, 0.0f, 0.0f],
                    LocalScale = [1.0f, 1.0f, 1.0f],
                });
                _selectedSocketIndex = _settings.Sockets.Count - 1;
                UpdateDirtyState();
                refreshRight();
            };
            boneCard.Children.Add(addSocketOnBoneBtn);
        }
        else
        {
            var emptyText = new TextBlock { Text = "Select a bone from the hierarchy.", FontSize = 12 };
            ArcTokens.Bind(emptyText, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);
            boneCard.Children.Add(emptyText);
        }

        stack.Children.Add(WrapCard(boneCard));

        // Authored Sockets section.
        var socketsCard = new StackPanel { Spacing = 8 };
        var socketsHeader = new DockPanel();
        var socketsTitle = new TextBlock { Text = $"Authored Sockets ({_settings.Sockets.Count})", FontSize = 12.5, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var addSocketBtn = new ArcButton { Content = "+ Add Socket", Variant = ButtonVariant.Secondary, Size = ControlSize.Small };
        addSocketBtn.Click += (_, _) =>
        {
            var defaultBone = _selectedBone?.Name ?? (_inspection.Bones.Count > 0 ? _inspection.Bones[0].Name : string.Empty);
            _settings.Sockets.Add(new SocketAuthoringEntry { Name = $"Socket_{_settings.Sockets.Count + 1}", BoneName = defaultBone });
            _selectedSocketIndex = _settings.Sockets.Count - 1;
            UpdateDirtyState();
            refreshRight();
        };
        DockPanel.SetDock(addSocketBtn, global::Avalonia.Controls.Dock.Right);
        socketsHeader.Children.Add(addSocketBtn);
        socketsHeader.Children.Add(socketsTitle);
        socketsCard.Children.Add(socketsHeader);

        for (var i = 0; i < _settings.Sockets.Count; i++)
        {
            var idx = i;
            var sock = _settings.Sockets[idx];
            var isSelected = idx == _selectedSocketIndex;
            var itemRow = new DockPanel();
            var selectBtn = new ArcButton
            {
                Content = $"{sock.Name}  ->  {sock.BoneName}",
                Variant = isSelected ? ButtonVariant.Primary : ButtonVariant.Ghost,
                Size = ControlSize.Small,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
            };
            selectBtn.Click += (_, _) =>
            {
                _selectedSocketIndex = idx;
                refreshRight();
            };

            var delBtn = new ArcButton { Content = "X", Variant = ButtonVariant.Ghost, Size = ControlSize.Small, Width = 28 };
            delBtn.Click += (_, _) =>
            {
                _settings.Sockets.RemoveAt(idx);
                _selectedSocketIndex = Math.Min(_selectedSocketIndex, _settings.Sockets.Count - 1);
                UpdateDirtyState();
                refreshRight();
            };

            DockPanel.SetDock(delBtn, global::Avalonia.Controls.Dock.Right);
            itemRow.Children.Add(delBtn);
            itemRow.Children.Add(selectBtn);
            socketsCard.Children.Add(itemRow);
        }

        if (_selectedSocketIndex >= 0 && _selectedSocketIndex < _settings.Sockets.Count)
        {
            var sock = _settings.Sockets[_selectedSocketIndex];
            sock.LocalPosition = EnsureVec3(sock.LocalPosition, 0.0f);
            sock.LocalRotationEulerDeg = EnsureVec3(sock.LocalRotationEulerDeg, 0.0f);
            sock.LocalScale = EnsureVec3(sock.LocalScale, 1.0f);

            socketsCard.Children.Add(new Separator());
            socketsCard.Children.Add(CreateTextInputRow("Socket Name", sock.Name, val => { sock.Name = val; UpdateDirtyState(); refreshRight(); }));
            socketsCard.Children.Add(CreateTextInputRow("Bone Name", sock.BoneName, val => { sock.BoneName = val; UpdateDirtyState(); refreshRight(); }));
            socketsCard.Children.Add(CreateMonoRow("Socket Hash", $"0x{AnimationNameHash.Hash(sock.Name):X16}"));
            socketsCard.Children.Add(CreateLabeledControl("Local Position", StudioInspectorWidgets.CreateVectorOrColorRow(sock.LocalPosition, ["X", "Y", "Z"], false, false, _ => UpdateDirtyState())));
            socketsCard.Children.Add(CreateLabeledControl("Local Rotation (deg)", StudioInspectorWidgets.CreateVectorOrColorRow(sock.LocalRotationEulerDeg, ["X", "Y", "Z"], false, false, _ => UpdateDirtyState())));
            socketsCard.Children.Add(CreateLabeledControl("Local Scale", StudioInspectorWidgets.CreateVectorOrColorRow(sock.LocalScale, ["X", "Y", "Z"], false, false, _ => UpdateDirtyState())));
        }

        stack.Children.Add(WrapCard(socketsCard));
        return stack;
    }

    private Control BuildClipsAndTimelineTab()
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("30*,70*"),
            ColumnSpacing = 12,
            Margin = new Thickness(12),
        };

        // Left: Clip list.
        var clipListPanel = new StackPanel { Spacing = 4 };
        clipListPanel.Children.Add(new TextBlock { Text = $"Animation Clips ({_inspection.Clips.Count})", FontSize = 12.5, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 4) });

        for (var i = 0; i < _inspection.Clips.Count; i++)
        {
            var idx = i;
            var c = _inspection.Clips[idx];
            var btn = new ArcButton
            {
                Content = $"{c.Name}  ({c.Duration:F2}s, {c.FrameCount}f)",
                Variant = idx == _selectedClipIndex ? ButtonVariant.Primary : ButtonVariant.Ghost,
                Size = ControlSize.Small,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
            };
            btn.Click += (_, _) =>
            {
                StopPlaybackTimer();
                _selectedClipIndex = idx;
                _playheadTime = 0.0f;
                _selectedNotifyIndex = -1;
                RebuildActiveTab();
            };
            clipListPanel.Children.Add(btn);
        }

        var leftScroll = new ScrollViewer { Content = clipListPanel };
        var leftBorder = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(8), Child = leftScroll };
        ArcTokens.Bind(leftBorder, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        ArcTokens.Bind(leftBorder, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);

        // Right: Selected Clip Timeline + Notifies editor.
        var rightStack = new StackPanel { Spacing = 10 };
        if (_selectedClipIndex >= 0 && _selectedClipIndex < _inspection.Clips.Count)
        {
            var clip = _inspection.Clips[_selectedClipIndex];
            var clipNotifies = GetNotifiesForClip(clip.Name);
            if (_selectedNotifyIndex >= clipNotifies.Count)
            {
                _selectedNotifyIndex = clipNotifies.Count - 1;
            }

            rightStack.Children.Add(WrapCard(new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    new TextBlock { Text = clip.Name, FontSize = 13, FontWeight = FontWeight.SemiBold },
                    CreateMonoRow("Duration / Rate", $"{clip.Duration:F3}s  |  {clip.SampleRate:F1} fps  |  {clip.FrameCount} frames  |  {clip.TrackCount} tracks"),
                    CreateMonoRow("Flags", clip.Flags.ToString()),
                },
            }));

            // Transport bar.
            var transport = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            var playBtn = new ArcButton { Content = _isPlaying ? "Pause" : "Play", Variant = ButtonVariant.Primary, Size = ControlSize.Small };
            var stepBackBtn = new ArcButton { Content = "-1f", Variant = ButtonVariant.Secondary, Size = ControlSize.Small };
            var stepFwdBtn = new ArcButton { Content = "+1f", Variant = ButtonVariant.Secondary, Size = ControlSize.Small };
            var addNotifyBtn = new ArcButton { Content = "+ Add Notify at Playhead", Variant = ButtonVariant.Secondary, Size = ControlSize.Small };

            _playheadLabel = new TextBlock
            {
                FontSize = 11.5,
                FontFamily = new FontFamily("JetBrainsMono NFM, Consolas, Monospace"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0),
            };
            ArcTokens.Bind(_playheadLabel, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);

            void UpdatePlayheadReadout()
            {
                var frame = clip.SampleRate > 0.0f ? (int)MathF.Round(_playheadTime * clip.SampleRate) : 0;
                if (_playheadLabel != null)
                {
                    _playheadLabel.Text = $"t = {_playheadTime:F3}s / {clip.Duration:F3}s  (Frame {frame})";
                }
            }
            UpdatePlayheadReadout();

            var frameStep = clip.SampleRate > 1e-3f ? (1.0f / clip.SampleRate) : (1.0f / 30.0f);

            playBtn.Click += (_, _) =>
            {
                if (_isPlaying)
                {
                    StopPlaybackTimer();
                    playBtn.Content = "Play";
                }
                else
                {
                    StartPlaybackTimer(clip.Duration, () =>
                    {
                        _timelineCanvas?.PlayheadTime = _playheadTime;
                        UpdatePlayheadReadout();
                    });
                    playBtn.Content = "Pause";
                }
            };
            stepBackBtn.Click += (_, _) =>
            {
                _playheadTime = Math.Clamp(_playheadTime - frameStep, 0.0f, MathF.Max(0.001f, clip.Duration));
                if (_timelineCanvas != null) _timelineCanvas.PlayheadTime = _playheadTime;
                UpdatePlayheadReadout();
            };
            stepFwdBtn.Click += (_, _) =>
            {
                _playheadTime = Math.Clamp(_playheadTime + frameStep, 0.0f, MathF.Max(0.001f, clip.Duration));
                if (_timelineCanvas != null) _timelineCanvas.PlayheadTime = _playheadTime;
                UpdatePlayheadReadout();
            };
            addNotifyBtn.Click += (_, _) =>
            {
                var entry = new ClipNotifyAuthoringEntry
                {
                    ClipName = clip.Name,
                    Name = $"Notify_{clipNotifies.Count + 1}",
                    Time = MathF.Round(_playheadTime, 3),
                    Duration = 0.0f,
                    UserData = 0u,
                };
                _settings.ClipNotifies.Add(entry);
                _selectedNotifyIndex = clipNotifies.Count;
                UpdateDirtyState();
                RebuildActiveTab();
            };

            transport.Children.Add(playBtn);
            transport.Children.Add(stepBackBtn);
            transport.Children.Add(stepFwdBtn);
            transport.Children.Add(addNotifyBtn);
            transport.Children.Add(_playheadLabel);
            rightStack.Children.Add(transport);

            // Scrubbable Notify Timeline canvas.
            _timelineCanvas = new AnimationTimelineCanvas
            {
                Duration = MathF.Max(0.001f, clip.Duration),
                PlayheadTime = _playheadTime,
            };
            _timelineCanvas.SetNotifies(clipNotifies, _selectedNotifyIndex);
            _timelineCanvas.PlayheadScrubbed += t =>
            {
                _playheadTime = t;
                UpdatePlayheadReadout();
            };
            _timelineCanvas.NotifySelected += idx =>
            {
                _selectedNotifyIndex = idx;
                RebuildActiveTab();
            };
            _timelineCanvas.NotifyTimeDragged += (idx, newTime) =>
            {
                if (idx >= 0 && idx < clipNotifies.Count)
                {
                    clipNotifies[idx].Time = newTime;
                    UpdateDirtyState();
                }
            };
            rightStack.Children.Add(_timelineCanvas);

            // Notify list & selected notify inspector.
            var notifyCard = new StackPanel { Spacing = 6 };
            notifyCard.Children.Add(new TextBlock { Text = $"Clip Notifies ({clipNotifies.Count})", FontSize = 12.5, FontWeight = FontWeight.SemiBold });

            for (var i = 0; i < clipNotifies.Count; i++)
            {
                var idx = i;
                var n = clipNotifies[idx];
                var kind = n.Duration > 1e-4f ? $"Window ({n.Duration:F2}s)" : "Instant";
                var row = new DockPanel();
                var selBtn = new ArcButton
                {
                    Content = $"{n.Name}  @ {n.Time:F3}s  [{kind}]  (payload={n.UserData})",
                    Variant = idx == _selectedNotifyIndex ? ButtonVariant.Primary : ButtonVariant.Ghost,
                    Size = ControlSize.Small,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                };
                selBtn.Click += (_, _) =>
                {
                    _selectedNotifyIndex = idx;
                    RebuildActiveTab();
                };

                var delBtn = new ArcButton { Content = "X", Variant = ButtonVariant.Ghost, Size = ControlSize.Small, Width = 28 };
                delBtn.Click += (_, _) =>
                {
                    _settings.ClipNotifies.Remove(n);
                    _selectedNotifyIndex = Math.Min(_selectedNotifyIndex, clipNotifies.Count - 2);
                    UpdateDirtyState();
                    RebuildActiveTab();
                };
                DockPanel.SetDock(delBtn, global::Avalonia.Controls.Dock.Right);
                row.Children.Add(delBtn);
                row.Children.Add(selBtn);
                notifyCard.Children.Add(row);
            }

            if (_selectedNotifyIndex >= 0 && _selectedNotifyIndex < clipNotifies.Count)
            {
                var n = clipNotifies[_selectedNotifyIndex];
                notifyCard.Children.Add(new Separator());
                notifyCard.Children.Add(CreateTextInputRow("Notify Name", n.Name, val => { n.Name = val; UpdateDirtyState(); RebuildActiveTab(); }));
                notifyCard.Children.Add(CreateMonoRow("Name Hash", $"0x{AnimationNameHash.Hash(n.Name):X16}"));
                notifyCard.Children.Add(CreateFloatScrubRow("Time (s)", n.Time, 0.0, Math.Max(0.001, clip.Duration), 0.01, v =>
                {
                    n.Time = v;
                    _timelineCanvas?.InvalidateVisual();
                    UpdateDirtyState();
                }));
                notifyCard.Children.Add(CreateFloatScrubRow("Duration (s, 0=Instant)", n.Duration, 0.0, Math.Max(0.001, clip.Duration), 0.01, v =>
                {
                    n.Duration = v;
                    _timelineCanvas?.InvalidateVisual();
                    UpdateDirtyState();
                }));
                notifyCard.Children.Add(CreateFloatScrubRow("User Data (uint)", n.UserData, 0.0, uint.MaxValue, 1.0, v =>
                {
                    n.UserData = (uint)Math.Max(0.0, Math.Round(v));
                    UpdateDirtyState();
                }));
            }

            rightStack.Children.Add(WrapCard(notifyCard));
        }
        else
        {
            var emptyText = new TextBlock { Text = "No animation clips found in this model.", FontSize = 12 };
            ArcTokens.Bind(emptyText, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);
            rightStack.Children.Add(emptyText);
        }

        var rightScroll = new ScrollViewer { Content = rightStack };
        Grid.SetColumn(leftBorder, 0);
        Grid.SetColumn(rightScroll, 1);
        grid.Children.Add(leftBorder);
        grid.Children.Add(rightScroll);
        return grid;
    }

    private List<ClipNotifyAuthoringEntry> GetNotifiesForClip(string clipName)
    {
        var list = new List<ClipNotifyAuthoringEntry>();
        for (var i = 0; i < _settings.ClipNotifies.Count; i++)
        {
            var n = _settings.ClipNotifies[i];
            if (string.IsNullOrEmpty(n.ClipName) || string.Equals(n.ClipName, clipName, StringComparison.OrdinalIgnoreCase))
            {
                list.Add(n);
            }
        }
        return list;
    }

    private void StartPlaybackTimer(float duration, Action onTick)
    {
        StopPlaybackTimer();
        _isPlaying = true;
        var lastTick = DateTime.UtcNow;
        _playbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _playbackTimer.Tick += (_, _) =>
        {
            var now = DateTime.UtcNow;
            var dt = (float)(now - lastTick).TotalSeconds;
            lastTick = now;
            if (duration > 1e-4f)
            {
                _playheadTime = (_playheadTime + dt) % duration;
            }
            onTick();
        };
        _playbackTimer.Start();
    }

    private void StopPlaybackTimer()
    {
        _isPlaying = false;
        if (_playbackTimer != null)
        {
            _playbackTimer.Stop();
            _playbackTimer = null;
        }
    }

    private static float[] EnsureVec3(float[]? arr, float fill)
    {
        if (arr != null && arr.Length >= 3)
        {
            return arr;
        }
        return [fill, fill, fill];
    }

    private static Border WrapCard(Control child)
    {
        var border = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(10), Child = child };
        ArcTokens.Bind(border, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        ArcTokens.Bind(border, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);
        return border;
    }

    private static Control CreateMonoRow(string label, string value)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("38*,62*"), ColumnSpacing = 8 };
        var lbl = new TextBlock { Text = label, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        var val = new TextBlock { Text = value, FontSize = 11.5, FontFamily = new FontFamily("JetBrainsMono NFM, Consolas, Monospace"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        ArcTokens.Bind(lbl, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);
        Grid.SetColumn(lbl, 0);
        Grid.SetColumn(val, 1);
        row.Children.Add(lbl);
        row.Children.Add(val);
        return row;
    }

    private static Control CreateLabeledControl(string label, Control editor)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("38*,62*"), ColumnSpacing = 8 };
        var lbl = new TextBlock { Text = label, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        ArcTokens.Bind(lbl, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);
        Grid.SetColumn(lbl, 0);
        Grid.SetColumn(editor, 1);
        row.Children.Add(lbl);
        row.Children.Add(editor);
        return row;
    }

    private static Control CreateTextInputRow(string label, string initialValue, Action<string> onCommitted)
    {
        var input = new ArcInput { IsLabelVisible = false, Size = ControlSize.Small, Text = initialValue };
        input.LostFocus += (_, _) =>
        {
            var next = input.Text ?? string.Empty;
            if (!string.Equals(next, initialValue, StringComparison.Ordinal))
            {
                onCommitted(next);
            }
        };
        return CreateLabeledControl(label, input);
    }

    private static Control CreateFloatScrubRow(string label, float value, double min, double max, double step, Action<float> onChanged)
    {
        var scrub = new ScrubInput
        {
            Size = ControlSize.Small,
            Minimum = min,
            Maximum = max,
            Step = step,
            FineStep = step * 0.1,
            CoarseStep = step * 10.0,
            Precision = step >= 1.0 ? 0 : 3,
            Value = value,
        };
        scrub.ValueChanged += (_, e) =>
        {
            if (e.ChangeSource != ScrubInputChangeSource.Programmatic)
            {
                onChanged((float)e.NewValue);
            }
        };
        return CreateLabeledControl(label, scrub);
    }
}
