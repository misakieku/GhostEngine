using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Ghost.Core;
using Ghost.Editor.Core.Commands;
using Ghost.Editor.Core.Selection;
using Ghost.Editor.Core.Sync;
using Ghost.Engine.Components;
using Ghost.Entities;
using Ghost.Studio.Controls;
using Ghost.Studio.SDK;
using Ghost.Studio.SDK.Editors;
using Ghost.Studio.Services;
using Misaki.HighPerformance.Mathematics;
using System.Numerics;
using System.Reflection;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using MenuEntry = TKCode.Arc.MenuEntry;

namespace Ghost.Studio.Panels;

/// <summary>
/// Renders Scene and Entity property inspectors with flat collapsible component sections, custom &amp; recursive property
/// drawers, <see cref="ScrubInput"/> vector/scalar editing with Undo/Redo, and Volume Overrides.
/// </summary>
public sealed partial class InspectorPanelControl : UserControl, IInspectorControlHost
{
    private readonly ScrollViewer _scrollViewer;
    private readonly StackPanel _rootContent;
    private readonly Dictionary<PropertyNode, Vector3> _eulerCache = new Dictionary<PropertyNode, Vector3>();
    private readonly Dictionary<Type, bool> _componentExpandedStates = new Dictionary<Type, bool>();
    private readonly List<Action> _liveRefreshers = new List<Action>();

    private StudioWorkspaceContext? _workspace;
    private HierarchyNode? _inspectedObject;
    private long _lastObservedRevision = -1;
    private int _lastObservedComponentCount = -1;
    private int _lastObservedSelectionCount = -1;
    private string _propertyFilter = string.Empty;
    private bool _isAttached;

    public InspectorPanelControl()
    {
        InitializeCustomDrawers();

        _rootContent = new StackPanel
        {
            Spacing = 0,
        };

        _scrollViewer = new ScrollViewer
        {
            Content = _rootContent,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };

        Content = _scrollViewer;
        ArcTokens.Bind(this, BackgroundProperty, ArcDesignTokenKind.Surface);
    }

    public InspectorPanelControl(StudioWorkspaceContext workspace)
        : this()
    {
        AttachWorkspace(workspace);
    }

    public void AttachWorkspace(StudioWorkspaceContext workspace)
    {
        if (_workspace != null)
        {
            _workspace.SyncTick -= HandleSyncTick;
            _workspace.ProjectSwitched -= HandleProjectSwitched;
        }

        _workspace = workspace;
        if (_isAttached)
        {
            _workspace.SyncTick += HandleSyncTick;
            _workspace.ProjectSwitched += HandleProjectSwitched;
        }

        RebuildInspector();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _isAttached = true;

        EditorSelection.Instance.SelectionChanged += HandleSelectionChanged;
        CommandHistory.Instance.HistoryChanged += HandleHistoryChanged;

        if (_workspace != null)
        {
            _workspace.SyncTick += HandleSyncTick;
            _workspace.ProjectSwitched += HandleProjectSwitched;
        }

        RebuildInspector();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _isAttached = false;

        EditorSelection.Instance.SelectionChanged -= HandleSelectionChanged;
        CommandHistory.Instance.HistoryChanged -= HandleHistoryChanged;

        if (_workspace != null)
        {
            _workspace.SyncTick -= HandleSyncTick;
            _workspace.ProjectSwitched -= HandleProjectSwitched;
        }

        base.OnDetachedFromVisualTree(e);
    }

    private void HandleSelectionChanged()
    {
        RebuildInspector();
    }

    private void HandleHistoryChanged()
    {
        RebuildInspector();
    }

    private void HandleProjectSwitched()
    {
        _eulerCache.Clear();
        _propertyFilter = string.Empty;
        RebuildInspector();
    }

    private void HandleSyncTick()
    {
        var selection = EditorSelection.Instance;
        var currentObj = selection.ActiveObject;
        var currentRev = EditorSyncBridge.Instance.Revision;
        var currentCompCount = (currentObj as EntityNode)?.Components.Count ?? -1;
        var currentSelCount = selection.SelectedObjects.Count;

        if (!ReferenceEquals(currentObj, _inspectedObject)
            || currentRev != _lastObservedRevision
            || currentCompCount != _lastObservedComponentCount
            || currentSelCount != _lastObservedSelectionCount)
        {
            RebuildInspector();
            return;
        }

        for (var i = 0; i < _liveRefreshers.Count; i++)
        {
            _liveRefreshers[i]();
        }
    }

    private void RebuildInspector()
    {
        var selection = EditorSelection.Instance;
        var nextObject = selection.ActiveObject as HierarchyNode;
        var sameTarget = ReferenceEquals(nextObject, _inspectedObject);
        var preservedOffset = sameTarget ? _scrollViewer.Offset : default;

        if (!sameTarget)
        {
            _propertyFilter = string.Empty;
        }

        _rootContent.Children.Clear();
        _liveRefreshers.Clear();

        _inspectedObject = nextObject;
        _lastObservedRevision = EditorSyncBridge.Instance.Revision;
        _lastObservedSelectionCount = selection.SelectedObjects.Count;

        if (_inspectedObject is SceneNode sceneNode)
        {
            _lastObservedComponentCount = -1;
            BuildSceneInspector(sceneNode);
            RestoreScrollOffsetIfSameTarget(sameTarget, preservedOffset);
            return;
        }

        if (selection.ActiveEntity is { } entity)
        {
            _lastObservedComponentCount = entity.Components.Count;
            BuildEntityInspector(entity, selection.SelectedObjects.Count);
            RestoreScrollOffsetIfSameTarget(sameTarget, preservedOffset);
            return;
        }

        _lastObservedComponentCount = -1;
        _rootContent.Children.Add(new EmptyState
        {
            Margin = new Thickness(12, 32),
            Icon = new ArcGlyph { Data = ArcIcons.Layers, Size = 22 },
            Title = "Nothing Selected",
            Description = "Select an entity or scene in the Hierarchy to inspect its components and properties.",
        });
    }

    private void RestoreScrollOffsetIfSameTarget(bool sameTarget, global::Avalonia.Vector preservedOffset)
    {
        if (!sameTarget || preservedOffset == default)
        {
            return;
        }

        global::Avalonia.Threading.Dispatcher.UIThread.Post(() => _scrollViewer.Offset = preservedOffset, global::Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private void BuildSceneInspector(SceneNode sceneNode)
    {
        var headerStack = new StackPanel { Spacing = 8, Margin = new Thickness(12, 10) };

        var titleRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 8 };
        var sceneGlyph = new ArcGlyph { Data = ArcIcons.Layers, Size = 15, VerticalAlignment = VerticalAlignment.Center };
        ArcTokens.Bind(sceneGlyph, ArcGlyph.ForegroundProperty, ArcDesignTokenKind.Warning);

        var titleText = new TextBlock
        {
            Text = sceneNode.IsDirty ? $"{sceneNode.Name}*" : sceneNode.Name,
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var idBadge = new Badge
        {
            Size = BadgeSize.Small,
            Tone = BadgeTone.Neutral,
            Content = $"Scene #{sceneNode.SceneId}",
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(sceneGlyph, 0);
        Grid.SetColumn(titleText, 1);
        Grid.SetColumn(idBadge, 2);
        titleRow.Children.Add(sceneGlyph);
        titleRow.Children.Add(titleText);
        titleRow.Children.Add(idBadge);
        headerStack.Children.Add(titleRow);

        var badges = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        badges.Children.Add(new Badge
        {
            Size = BadgeSize.Small,
            Tone = sceneNode.IsDirty ? BadgeTone.Warning : BadgeTone.Success,
            Content = sceneNode.IsDirty ? "Modified" : "Saved",
        });
        if (EditorSyncBridge.Instance.ActiveSceneId == sceneNode.SceneId)
        {
            badges.Children.Add(new Badge { Size = BadgeSize.Small, Tone = BadgeTone.Info, Content = "Active" });
        }

        badges.Children.Add(new Badge { Size = BadgeSize.Small, Tone = BadgeTone.Neutral, Content = $"{sceneNode.SceneEntityCount} Entities" });
        headerStack.Children.Add(badges);

        var headerBorder = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = headerStack };
        ArcTokens.Bind(headerBorder, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        ArcTokens.Bind(headerBorder, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);
        _rootContent.Children.Add(headerBorder);

        var body = new StackPanel { Spacing = 10, Margin = new Thickness(12, 10) };

        var hasFile = !string.IsNullOrEmpty(sceneNode.ScenePath) && File.Exists(sceneNode.ScenePath);
        var assetRow = new Grid { ColumnDefinitions = new ColumnDefinitions("76,*,Auto"), ColumnSpacing = 8 };
        var assetLbl = new TextBlock { Text = "Asset", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        ArcTokens.Bind(assetLbl, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);

        var relPath = hasFile ? MakeProjectRelativePath(sceneNode.ScenePath!) : "Unsaved Scene";
        var pathText = new TextBlock
        {
            Text = relPath,
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(pathText, TextBlock.ForegroundProperty, hasFile ? ArcDesignTokenKind.Foreground : ArcDesignTokenKind.TextMuted);
        if (hasFile)
        {
            ToolTip.SetTip(pathText, sceneNode.ScenePath);
        }

        Grid.SetColumn(assetLbl, 0);
        Grid.SetColumn(pathText, 1);
        assetRow.Children.Add(assetLbl);
        assetRow.Children.Add(pathText);

        if (hasFile)
        {
            var pingBtn = new ArcButton
            {
                Variant = ButtonVariant.Ghost,
                Size = ControlSize.Small,
                Width = 24,
                Height = 24,
                Padding = new Thickness(0),
                Content = new ArcGlyph { Data = ArcIcons.ExternalLink, Size = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            ToolTip.SetTip(pingBtn, "Reveal in Project");
            pingBtn.Click += (_, _) => _workspace?.PingAssetInProject?.Invoke(sceneNode.ScenePath!);
            Grid.SetColumn(pingBtn, 2);
            assetRow.Children.Add(pingBtn);
        }

        body.Children.Add(assetRow);

        var actions = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6 };
        var saveBtn = new ArcButton { Content = "Save Scene", Variant = ButtonVariant.Primary, Size = ControlSize.Small };
        saveBtn.Click += async (_, _) =>
        {
            if (_workspace?.SaveSceneAsync != null)
            {
                await _workspace.SaveSceneAsync(sceneNode.SceneId, false);
            }
        };

        var saveAsBtn = new ArcButton { Content = "Save As...", Variant = ButtonVariant.Secondary, Size = ControlSize.Small };
        saveAsBtn.Click += async (_, _) =>
        {
            if (_workspace?.SaveSceneAsync != null)
            {
                await _workspace.SaveSceneAsync(sceneNode.SceneId, true);
            }
        };

        var setActiveBtn = new ArcButton
        {
            Content = "Set Active",
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            IsEnabled = EditorSyncBridge.Instance.ActiveSceneId != sceneNode.SceneId,
        };
        setActiveBtn.Click += (_, _) =>
        {
            _workspace?.SceneSession?.SetActiveScene(sceneNode.SceneId);
            RebuildInspector();
        };

        var unloadBtn = new ArcButton
        {
            Content = "Unload",
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            IsEnabled = EditorSyncBridge.Instance.GetRegisteredSceneIds().Count > 1,
        };
        unloadBtn.Click += async (_, _) =>
        {
            if (_workspace?.UnloadSceneAsync != null)
            {
                await _workspace.UnloadSceneAsync(sceneNode);
            }
        };

        actions.Children.Add(saveBtn);
        actions.Children.Add(saveAsBtn);
        actions.Children.Add(setActiveBtn);
        actions.Children.Add(unloadBtn);

        if (hasFile && _workspace?.ProjectService.CurrentProject != null)
        {
            var setDefaultBtn = new ArcButton { Content = "Set as Default", Variant = ButtonVariant.Secondary, Size = ControlSize.Small };
            setDefaultBtn.Click += (_, _) =>
            {
                var proj = _workspace.ProjectService.CurrentProject;
                if (proj != null && !string.IsNullOrEmpty(sceneNode.ScenePath))
                {
                    _workspace.ProjectService.SetDefaultScene(MakeProjectRelativeAssetPath(sceneNode.ScenePath));
                    _workspace.ProjectService.SaveProject();
                }
            };
            actions.Children.Add(setDefaultBtn);
        }

        body.Children.Add(actions);
        _rootContent.Children.Add(body);
    }

    private void BuildEntityInspector(EntityNode entity, int selectedCount)
    {
        var headerStack = new StackPanel { Spacing = 6, Margin = new Thickness(10, 8) };

        if (selectedCount > 1)
        {
            headerStack.Children.Add(new Badge
            {
                Size = BadgeSize.Small,
                Tone = BadgeTone.Info,
                Content = $"Active of {selectedCount} selected",
                HorizontalAlignment = HorizontalAlignment.Left,
            });
        }

        var nameRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 6 };
        var entityGlyph = new ArcGlyph { Data = ResolveEntityIconGeometry(entity), Size = 15, VerticalAlignment = VerticalAlignment.Center };
        ArcTokens.Bind(entityGlyph, ArcGlyph.ForegroundProperty, ArcDesignTokenKind.Accent);

        var nameBox = new ArcInput
        {
            IsLabelVisible = false,
            Size = ControlSize.Small,
            Text = entity.Name,
            FontWeight = FontWeight.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        void CommitRename()
        {
            var next = nameBox.Text?.Trim() ?? string.Empty;
            if (!string.IsNullOrEmpty(next) && !string.Equals(next, entity.Name, StringComparison.Ordinal))
            {
                CommandHistory.Instance.Execute(new RenameEntityCommand(entity, next));
            }
            else
            {
                nameBox.Text = entity.Name;
            }
        }

        nameBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                CommitRename();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                nameBox.Text = entity.Name;
                e.Handled = true;
            }
        };
        nameBox.LostFocus += (_, _) => CommitRename();

        var idBadge = new Badge
        {
            Size = BadgeSize.Small,
            Tone = BadgeTone.Neutral,
            Content = entity.EcsEntity.IsValid ? $"#{entity.EcsEntity.ID}" : $"#{entity.Id}",
            FontFamily = new FontFamily("JetBrainsMono NFM, Consolas, Monospace"),
            VerticalAlignment = VerticalAlignment.Center,
        };

        Grid.SetColumn(entityGlyph, 0);
        Grid.SetColumn(nameBox, 1);
        Grid.SetColumn(idBadge, 2);
        nameRow.Children.Add(entityGlyph);
        nameRow.Children.Add(nameBox);
        nameRow.Children.Add(idBadge);
        headerStack.Children.Add(nameRow);

        if (entity.PrefabLink != null)
        {
            var prefabRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 6 };
            prefabRow.Children.Add(new Badge
            {
                Size = BadgeSize.Small,
                Tone = BadgeTone.Info,
                Content = "Prefab",
                VerticalAlignment = VerticalAlignment.Center,
            });

            var prefabName = entity.PrefabLink.PrefabAssetGuid.ToString("N")[..10];
            string? prefabSourcePath = null;
            if (_workspace?.AssetCatalog != null && _workspace.AssetCatalog.TryGetByGuid(entity.PrefabLink.PrefabAssetGuid, out var prefabEntry))
            {
                prefabName = prefabEntry.DisplayName;
                prefabSourcePath = prefabEntry.FullSourcePath;
            }

            var prefabLabel = new TextBlock
            {
                Text = prefabName,
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            ArcTokens.Bind(prefabLabel, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);
            Grid.SetColumn(prefabLabel, 1);
            prefabRow.Children.Add(prefabLabel);

            if (!string.IsNullOrEmpty(prefabSourcePath))
            {
                var capturedPath = prefabSourcePath;
                var selectBtn = new ArcButton
                {
                    Variant = ButtonVariant.Ghost,
                    Size = ControlSize.Small,
                    Height = 22,
                    Padding = new Thickness(6, 0),
                    Content = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 4,
                        Children =
                        {
                            new ArcGlyph { Data = ArcIcons.ExternalLink, Size = 11, VerticalAlignment = VerticalAlignment.Center },
                            new TextBlock { Text = "Locate", FontSize = 11, VerticalAlignment = VerticalAlignment.Center },
                        },
                    },
                };
                selectBtn.Click += (_, _) => _workspace?.PingAssetInProject?.Invoke(capturedPath);
                Grid.SetColumn(selectBtn, 2);
                prefabRow.Children.Add(selectBtn);
            }

            headerStack.Children.Add(prefabRow);
        }

        var componentsHost = new StackPanel { Spacing = 0 };

        var filterRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 4 };
        var filterBox = new SearchField
        {
            IsLabelVisible = false,
            Size = ControlSize.Small,
            Placeholder = "Filter components or properties...",
            Text = _propertyFilter,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        filterBox.TextChanged += (_, _) =>
        {
            _propertyFilter = filterBox.Text?.Trim() ?? string.Empty;
            PopulateEntityComponents(entity, componentsHost);
        };

        var expandAllBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Width = 24,
            Height = 24,
            Padding = new Thickness(0),
            Content = new ArcGlyph { Data = ArcIcons.Maximize2, Size = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        ToolTip.SetTip(expandAllBtn, "Expand All Components");
        expandAllBtn.Click += (_, _) => SetAllComponentsExpanded(entity, componentsHost, true);

        var collapseAllBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Width = 24,
            Height = 24,
            Padding = new Thickness(0),
            Content = new ArcGlyph { Data = ArcIcons.Minimize2, Size = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        ToolTip.SetTip(collapseAllBtn, "Collapse All Components");
        collapseAllBtn.Click += (_, _) => SetAllComponentsExpanded(entity, componentsHost, false);

        Grid.SetColumn(filterBox, 0);
        Grid.SetColumn(expandAllBtn, 1);
        Grid.SetColumn(collapseAllBtn, 2);
        filterRow.Children.Add(filterBox);
        filterRow.Children.Add(expandAllBtn);
        filterRow.Children.Add(collapseAllBtn);
        headerStack.Children.Add(filterRow);

        var headerBorder = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = headerStack };
        ArcTokens.Bind(headerBorder, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        ArcTokens.Bind(headerBorder, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);
        _rootContent.Children.Add(headerBorder);

        PopulateEntityComponents(entity, componentsHost);
        _rootContent.Children.Add(componentsHost);

        var footerWrap = new Border { Padding = new Thickness(10, 10, 10, 14), Child = BuildAddComponentFooter(entity) };
        _rootContent.Children.Add(footerWrap);
    }

    private void PopulateEntityComponents(EntityNode entity, StackPanel componentsHost)
    {
        componentsHost.Children.Clear();
        var query = _propertyFilter;
        var hasQuery = !string.IsNullOrWhiteSpace(query);

        for (var i = 0; i < entity.Components.Count; i++)
        {
            var section = BuildComponentSection(entity, entity.Components[i], query, hasQuery, componentsHost);
            if (section != null)
            {
                componentsHost.Children.Add(section);
            }
        }

        if (hasQuery && componentsHost.Children.Count == 0)
        {
            componentsHost.Children.Add(new EmptyState
            {
                Margin = new Thickness(12, 20),
                Icon = new ArcGlyph { Data = ArcIcons.Search, Size = 18 },
                Title = "No Matches",
                Description = $"No components or properties matched '{query}'.",
            });
        }
    }

    private void SetAllComponentsExpanded(EntityNode entity, StackPanel componentsHost, bool expanded)
    {
        for (var i = 0; i < entity.Components.Count; i++)
        {
            _componentExpandedStates[entity.Components[i].ComponentType] = expanded;
        }

        PopulateEntityComponents(entity, componentsHost);
    }

    private Control? BuildComponentSection(EntityNode entity, ComponentNode comp, string query, bool hasQuery, StackPanel componentsHost)
    {
        var displayTitle = HumanizeIdentifier(comp.TypeName);
        var componentMatched = !hasQuery
            || comp.TypeName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || displayTitle.Contains(query, StringComparison.OrdinalIgnoreCase);

        var matchingProps = new List<PropertyNode>(comp.Properties.Count);
        for (var i = 0; i < comp.Properties.Count; i++)
        {
            var prop = comp.Properties[i];
            if (componentMatched || PropertyMatchesFilter(prop, query))
            {
                matchingProps.Add(prop);
            }
        }

        if (hasQuery && !componentMatched && matchingProps.Count == 0)
        {
            return null;
        }

        if (!_componentExpandedStates.TryGetValue(comp.ComponentType, out var isExpanded))
        {
            isExpanded = comp.ComponentType != typeof(LocalToWorld);
        }

        if (hasQuery && matchingProps.Count > 0 && !componentMatched)
        {
            isExpanded = true;
        }

        var chevronGlyph = new ArcGlyph
        {
            Data = isExpanded ? ArcIcons.ChevronDown : ArcIcons.ChevronRight,
            Size = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(chevronGlyph, ArcGlyph.ForegroundProperty, ArcDesignTokenKind.TextSecondary);

        var compGlyph = new ArcGlyph
        {
            Data = ResolveComponentIconGeometry(comp.ComponentType),
            Size = 13,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(compGlyph, ArcGlyph.ForegroundProperty, ResolveComponentIconToken(comp.ComponentType));

        var titleText = new TextBlock
        {
            Text = displayTitle,
            FontWeight = FontWeight.SemiBold,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        var summaryPreview = new TextBlock
        {
            FontSize = 11,
            FontFamily = new FontFamily("JetBrainsMono NFM, Consolas, Monospace"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(6, 0),
        };
        ArcTokens.Bind(summaryPreview, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);

        var customEditor = ComponentEditorRegistry.Default.GetEditor(comp.ComponentType);
        var hasHeaderSummary = customEditor?.FormatHeaderSummary(comp) != null;
        if (hasHeaderSummary)
        {
            void UpdateSummaryPreview()
            {
                summaryPreview.IsVisible = !isExpanded;
                summaryPreview.Text = customEditor!.FormatHeaderSummary(comp) ?? string.Empty;
            }

            UpdateSummaryPreview();
            _liveRefreshers.Add(UpdateSummaryPreview);
        }
        else
        {
            summaryPreview.IsVisible = false;
        }

        var titleArea = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,Auto,*"), ColumnSpacing = 6 };
        Grid.SetColumn(chevronGlyph, 0);
        var isEnableable = typeof(IEnableableComponent).IsAssignableFrom(comp.ComponentType);
        if (isEnableable)
        {
            var enableCheckbox = new Checkbox
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, -2, 0),
            };
            var compId = ComponentRegistry.GetComponentID(comp.ComponentType);
            var suppressToggle = false;

            void SyncEnabledState()
            {
                var world = _workspace?.Host?.EditorWorld;
                if (world != null && compId.IsValid && entity.EcsEntity.IsValid && world.EntityManager.Exists(entity.EcsEntity))
                {
                    suppressToggle = true;
                    enableCheckbox.IsChecked = world.EntityManager.IsEnabled(entity.EcsEntity, compId);
                    suppressToggle = false;
                }
            }

            SyncEnabledState();
            _liveRefreshers.Add(SyncEnabledState);

            enableCheckbox.IsCheckedChanged += (_, _) =>
            {
                if (suppressToggle || !enableCheckbox.IsChecked.HasValue)
                {
                    return;
                }

                var world = _workspace?.Host?.EditorWorld;
                if (world != null && compId.IsValid && entity.EcsEntity.IsValid && world.EntityManager.Exists(entity.EcsEntity))
                {
                    world.EntityManager.SetEnabled(entity.EcsEntity, compId, enableCheckbox.IsChecked.Value);
                    EditorSyncBridge.Instance.SetSceneDirty(entity.SceneId, true);
                }
            };

            enableCheckbox.PointerPressed += (_, ev) => ev.Handled = true;
            ToolTip.SetTip(enableCheckbox, $"Enable/Disable {displayTitle}");
            Grid.SetColumn(enableCheckbox, 1);
            titleArea.Children.Add(enableCheckbox);
        }

        Grid.SetColumn(compGlyph, 2);
        Grid.SetColumn(titleText, 3);
        Grid.SetColumn(summaryPreview, 4);
        titleArea.Children.Add(chevronGlyph);
        titleArea.Children.Add(compGlyph);
        titleArea.Children.Add(titleText);
        titleArea.Children.Add(summaryPreview);

        var moreMenu = BuildComponentMenuSurface(entity, comp, componentsHost);
        var moreBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Width = 22,
            Height = 22,
            Padding = new Thickness(0),
            Content = new ArcGlyph { Data = ArcIcons.Ellipsis, Size = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        DropdownMenu.SetMenu(moreBtn, moreMenu);
        ToolTip.SetTip(moreBtn, $"{displayTitle} Actions");

        var headerRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 4 };
        Grid.SetColumn(titleArea, 0);
        if (comp.ComponentType == typeof(AudioSource))
        {
            var previewBtn = new ArcButton
            {
                Variant = ButtonVariant.Ghost,
                Size = ControlSize.Small,
                Padding = new Thickness(6, 0),
                Height = 22,
                Content = "Preview",
            };
            previewBtn.Click += (_, ev) =>
            {
                ev.Handled = true;
                var world = _workspace?.Host?.EditorWorld;
                var preview = _workspace?.AudioPreviewService;
                if (world != null && preview != null && entity.EcsEntity.IsValid && world.EntityManager.Exists(entity.EcsEntity) && world.EntityManager.HasComponent<AudioSource>(entity.EcsEntity))
                {
                    ref readonly var src = ref world.EntityManager.GetComponent<AudioSource>(entity.EcsEntity);
                    var playing = preview.TogglePreviewSource(in src);
                    previewBtn.Content = playing ? "Stop" : "Preview";
                }
            };
            ToolTip.SetTip(previewBtn, "Preview AudioSource clip");
            Grid.SetColumn(previewBtn, 1);
            headerRow.Children.Add(previewBtn);
        }

        Grid.SetColumn(moreBtn, 2);
        headerRow.Children.Add(titleArea);
        headerRow.Children.Add(moreBtn);

        var headerBorder = new Border
        {
            Padding = new Thickness(8, 3, 6, 3),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = headerRow,
        };
        ArcTokens.Bind(headerBorder, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        headerBorder.PointerEntered += (_, _) => ArcTokens.Bind(headerBorder, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceRaised);
        headerBorder.PointerExited += (_, _) => ArcTokens.Bind(headerBorder, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);

        var body = new StackPanel
        {
            Spacing = 6,
            Margin = new Thickness(12, 8, 10, 10),
            IsVisible = isExpanded,
        };

        if (customEditor != null)
        {
            var editorContext = new ComponentEditorContext(entity, comp, matchingProps, query, _workspace, this, refresher => _liveRefreshers.Add(refresher));
            body.Children.Add(customEditor.BuildBody(editorContext));
        }
        else
        {
            PopulateDefaultComponentBody(body, comp, matchingProps);
        }

        headerBorder.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(headerBorder).Properties.IsRightButtonPressed)
            {
                return;
            }

            isExpanded = !isExpanded;
            _componentExpandedStates[comp.ComponentType] = isExpanded;
            body.IsVisible = isExpanded;
            chevronGlyph.Data = isExpanded ? ArcIcons.ChevronDown : ArcIcons.ChevronRight;
            if (hasHeaderSummary)
            {
                summaryPreview.IsVisible = !isExpanded;
            }

            e.Handled = true;
        };

        var sectionStack = new StackPanel { Spacing = 0 };
        sectionStack.Children.Add(headerBorder);
        sectionStack.Children.Add(body);

        var sectionBorder = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = sectionStack,
        };
        ArcTokens.Bind(sectionBorder, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);
        return sectionBorder;
    }

    private MenuSurface BuildComponentMenuSurface(EntityNode entity, ComponentNode comp, StackPanel componentsHost)
    {
        var menu = new MenuSurface { Alignment = MenuAlignment.End };

        var expandAllItem = new MenuEntry
        {
            Header = "Expand All",
            Icon = new ArcGlyph { Data = ArcIcons.Maximize2, Size = 13 },
        };
        expandAllItem.Click += (_, _) => SetAllComponentsExpanded(entity, componentsHost, true);
        menu.Items.Add(expandAllItem);

        var collapseAllItem = new MenuEntry
        {
            Header = "Collapse All",
            Icon = new ArcGlyph { Data = ArcIcons.Minimize2, Size = 13 },
        };
        collapseAllItem.Click += (_, _) => SetAllComponentsExpanded(entity, componentsHost, false);
        menu.Items.Add(collapseAllItem);

        var removeItem = new MenuEntry
        {
            Header = "Remove Component",
            HasSeparatorBefore = true,
            IsDestructive = true,
            Icon = new ArcGlyph { Data = ArcIcons.Trash2, Size = 13 },
        };
        removeItem.Click += (_, _) => CommandHistory.Instance.Execute(new RemoveComponentCommand(entity, comp));
        menu.Items.Add(removeItem);

        return menu;
    }

    void IInspectorControlHost.PopulateDefaultComponentBody(StackPanel body, ComponentNode component, IReadOnlyList<PropertyNode> matchingProperties) => PopulateDefaultComponentBody(body, component, matchingProperties);

    Control IInspectorControlHost.BuildPropertyRow(PropertyNode property) => BuildPropertyRow(property);

    Control IInspectorControlHost.BuildPropertyEditorControl(PropertyNode property) => BuildPropertyEditorControl(property, InspectorPropertyMetadata.FromMember(property.FieldInfo, property.PropertyType));

    Control IInspectorControlHost.BuildReadOnlyValueControl(Func<object?> getter) => BuildReadOnlyValueControl(getter);

    Control IInspectorControlHost.BuildTypedValueEditor(Type valueType, string fieldName, Func<object?> getter, Action<object?> applyLive, Action<object?, object?> commitChange, PropertyNode? cacheKey, MemberInfo? member) => BuildTypedValueEditor(valueType, fieldName, getter, applyLive, commitChange, cacheKey, metadata: InspectorPropertyMetadata.FromMember(member, valueType));

    internal void PopulateDefaultComponentBody(StackPanel body, ComponentNode comp, IReadOnlyList<PropertyNode> matchingProps)
    {
        string? currentGroup = null;
        for (var i = 0; i < matchingProps.Count; i++)
        {
            var prop = matchingProps[i];
            var meta = InspectorPropertyMetadata.FromMember(prop.FieldInfo, prop.PropertyType);
            if (!string.IsNullOrEmpty(prop.GroupName) && !string.Equals(prop.GroupName, currentGroup, StringComparison.Ordinal))
            {
                currentGroup = prop.GroupName;
                var groupHeader = StudioInspectorWidgets.CreateGroupHeader(currentGroup, new Thickness(0, i == 0 ? 0 : 4, 0, 1));
                body.Children.Add(groupHeader);
            }

            if (meta.SpaceHeight > 0.0)
            {
                body.Children.Add(new Border { Height = meta.SpaceHeight });
            }

            var row = BuildPropertyRow(prop, meta);
            if (meta.ShowWhenConditions is { Count: > 0 })
            {
                var capturedMeta = meta;
                var capturedComp = comp;
                row.IsVisible = EvaluateComponentShowWhen(capturedComp, capturedMeta);
                _liveRefreshers.Add(() => row.IsVisible = EvaluateComponentShowWhen(capturedComp, capturedMeta));
            }

            body.Children.Add(row);
        }
    }

    internal Control BuildPropertyRow(PropertyNode prop, InspectorPropertyMetadata? meta = null)
    {
        if (prop is MaterialPalettePropertyNode paletteProp)
        {
            return BuildMaterialPaletteEditor(paletteProp);
        }

        meta ??= InspectorPropertyMetadata.FromMember(prop.FieldInfo, prop.PropertyType);
        var rawLabel = string.IsNullOrEmpty(prop.DisplayName) ? HumanizeIdentifier(prop.Name) : prop.DisplayName;
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("42*,58*"), ColumnSpacing = 8 };
        var label = new TextBlock
        {
            Text = rawLabel,
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(label, TextBlock.ForegroundProperty, (prop.IsReadOnly || meta.IsReadOnly) ? ArcDesignTokenKind.TextMuted : ArcDesignTokenKind.TextSecondary);
        var baseTip = string.Equals(rawLabel, prop.Name, StringComparison.Ordinal) ? prop.Name : $"{rawLabel} ({prop.Name})";
        ToolTip.SetTip(label, string.IsNullOrEmpty(meta.Tooltip) ? baseTip : $"{meta.Tooltip}\n[{prop.Name}]");

        var editor = BuildPropertyEditorControl(prop, meta);
        Grid.SetColumn(label, 0);
        Grid.SetColumn(editor, 1);
        row.Children.Add(label);
        row.Children.Add(editor);
        return row;
    }

    internal Control BuildPropertyEditorControl(PropertyNode prop, InspectorPropertyMetadata meta)
    {
        if (prop is AssetPropertyNode assetProp)
        {
            var picker = new AssetPickerControl
            {
                Workspace = _workspace,
                ExpectedAssetType = assetProp.ExpectedAssetType,
                SelectedGuid = assetProp.AssetGuid,
                IsReadOnly = prop.IsReadOnly,
            };
            picker.AssetChanged += nextGuid =>
            {
                if (nextGuid != assetProp.AssetGuid)
                {
                    CommandHistory.Instance.Execute(new ModifyPropertyCommand(assetProp, assetProp.AssetGuid, nextGuid));
                }
            };
            _liveRefreshers.Add(() =>
            {
                if (picker.SelectedGuid != assetProp.AssetGuid)
                {
                    picker.SelectedGuid = assetProp.AssetGuid;
                }
            });
            return picker;
        }

        if (prop is EntityRefPropertyNode entityRefProp)
        {
            var picker = new EntityPickerControl
            {
                Workspace = _workspace,
                SelectedEntityGuid = entityRefProp.TargetEditorGuid,
                IsReadOnly = prop.IsReadOnly,
            };
            picker.EntityChanged += nextGuid =>
            {
                if (nextGuid != entityRefProp.TargetEditorGuid)
                {
                    CommandHistory.Instance.Execute(new ModifyPropertyCommand(entityRefProp, entityRefProp.TargetEditorGuid, nextGuid));
                }
            };
            _liveRefreshers.Add(() =>
            {
                if (picker.SelectedEntityGuid != entityRefProp.TargetEditorGuid)
                {
                    picker.SelectedEntityGuid = entityRefProp.TargetEditorGuid;
                }
            });
            return picker;
        }

        if (prop.IsReadOnly || meta.IsReadOnly)
        {
            return BuildReadOnlyValueControl(() => prop.Value);
        }

        return BuildTypedValueEditor(
            prop.PropertyType,
            prop.Name,
            () => prop.Value,
            liveVal => prop.ApplyValue(liveVal),
            (oldVal, newVal) =>
            {
                if (!Equals(oldVal, newVal))
                {
                    CommandHistory.Instance.Execute(new ModifyPropertyCommand(prop, oldVal, newVal));
                }
            },
            prop,
            metadata: meta);
    }

    private Control BuildMaterialPaletteEditor(MaterialPalettePropertyNode paletteProp)
    {
        var panel = new StackPanel { Spacing = 5 };

        var headerRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"), ColumnSpacing = 6 };
        var title = new TextBlock
        {
            Text = string.IsNullOrEmpty(paletteProp.DisplayName) ? HumanizeIdentifier(paletteProp.Name) : paletteProp.DisplayName,
            FontSize = 12,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(title, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);

        var countBadge = new Badge
        {
            Size = BadgeSize.Small,
            Tone = BadgeTone.Neutral,
            Content = paletteProp.MaterialGuids.Count.ToString(),
            VerticalAlignment = VerticalAlignment.Center,
        };

        var addBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Height = 22,
            HorizontalAlignment = HorizontalAlignment.Right,
            Padding = new Thickness(6, 0),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                Children =
                {
                    new ArcGlyph { Data = ArcIcons.Plus, Size = 11, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = "Slot", FontSize = 11, VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        ToolTip.SetTip(addBtn, "Add Material Slot");
        addBtn.Click += (_, _) =>
        {
            var oldArr = paletteProp.MaterialGuids.ToArray();
            var nextArr = new Guid[oldArr.Length + 1];
            Array.Copy(oldArr, nextArr, oldArr.Length);
            nextArr[^1] = Guid.Empty;
            CommandHistory.Instance.Execute(new ModifyPropertyCommand(paletteProp, oldArr, nextArr));
        };

        Grid.SetColumn(title, 0);
        Grid.SetColumn(countBadge, 1);
        Grid.SetColumn(addBtn, 2);
        headerRow.Children.Add(title);
        headerRow.Children.Add(countBadge);
        headerRow.Children.Add(addBtn);
        panel.Children.Add(headerRow);

        for (var idx = 0; idx < paletteProp.MaterialGuids.Count; idx++)
        {
            var slotIndex = idx;
            var slotGuid = paletteProp.MaterialGuids[slotIndex];
            var slotRow = new Grid { ColumnDefinitions = new ColumnDefinitions("26,*,Auto,Auto"), ColumnSpacing = 4 };

            var indexText = new TextBlock
            {
                Text = $"{slotIndex}",
                FontSize = 11,
                FontFamily = new FontFamily("JetBrainsMono NFM, Consolas, Monospace"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            ArcTokens.Bind(indexText, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);

            var picker = new AssetPickerControl
            {
                Workspace = _workspace,
                ExpectedAssetType = AssetType.Material,
                SelectedGuid = slotGuid,
            };
            picker.AssetChanged += nextGuid =>
            {
                var oldArr = paletteProp.MaterialGuids.ToArray();
                if (slotIndex >= oldArr.Length || oldArr[slotIndex] == nextGuid)
                {
                    return;
                }

                var nextArr = (Guid[])oldArr.Clone();
                nextArr[slotIndex] = nextGuid;
                CommandHistory.Instance.Execute(new ModifyPropertyCommand(paletteProp, oldArr, nextArr));
            };

            var hasEditablePath = _workspace?.AssetCatalog != null
                && _workspace.AssetCatalog.TryGetByGuid(slotGuid, out var matEntry)
                && !string.IsNullOrEmpty(matEntry.FullSourcePath)
                && matEntry.FullSourcePath.EndsWith(".gmat", StringComparison.OrdinalIgnoreCase);

            var editBtn = new ArcButton
            {
                Variant = ButtonVariant.Ghost,
                Size = ControlSize.Small,
                Width = 24,
                Height = 24,
                Padding = new Thickness(0),
                IsEnabled = hasEditablePath,
                Content = new ArcGlyph { Data = ArcIcons.Pencil, Size = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            ToolTip.SetTip(editBtn, hasEditablePath ? "Edit Material (.gmat)" : "Built-in material (read-only)");
            editBtn.Click += (_, _) =>
            {
                if (_workspace?.AssetCatalog != null
                    && _workspace.AssetCatalog.TryGetByGuid(slotGuid, out var entry)
                    && !string.IsNullOrEmpty(entry.FullSourcePath))
                {
                    _workspace.OpenAssetInEditor?.Invoke(entry.FullSourcePath);
                }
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
            ToolTip.SetTip(delBtn, "Remove Material Slot");
            delBtn.Click += (_, _) =>
            {
                var oldArr = paletteProp.MaterialGuids.ToArray();
                if (slotIndex >= oldArr.Length)
                {
                    return;
                }

                var nextList = new List<Guid>(oldArr);
                nextList.RemoveAt(slotIndex);
                CommandHistory.Instance.Execute(new ModifyPropertyCommand(paletteProp, oldArr, nextList.ToArray()));
            };

            Grid.SetColumn(indexText, 0);
            Grid.SetColumn(picker, 1);
            Grid.SetColumn(editBtn, 2);
            Grid.SetColumn(delBtn, 3);
            slotRow.Children.Add(indexText);
            slotRow.Children.Add(picker);
            slotRow.Children.Add(editBtn);
            slotRow.Children.Add(delBtn);

            panel.Children.Add(slotRow);
        }

        return panel;
    }

    private Control BuildAddComponentFooter(EntityNode entity)
    {
        var addBtn = new ArcButton
        {
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new ArcGlyph { Data = ArcIcons.Plus, Size = 13, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = "Add Component", FontSize = 12, VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };

        var allTypes = ComponentNodeFactory.DiscoverComponentTypes();
        var hasRenderVolume = HasComponentType(entity, typeof(RenderVolume));

        var searchBox = new SearchField
        {
            IsLabelVisible = false,
            Size = ControlSize.Small,
            Placeholder = "Search components...",
        };
        var listBox = new ListBox
        {
            Width = 280,
            MaxHeight = 300,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
        };

        void Populate(string query)
        {
            var items = new List<Type>();
            for (var i = 0; i < allTypes.Count; i++)
            {
                var t = allTypes[i];
                if (HasComponentType(entity, t))
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(query)
                    || t.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || HumanizeIdentifier(t.Name).Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    items.Add(t);
                }
            }

            listBox.ItemsSource = items;
        }

        listBox.ItemTemplate = new FuncDataTemplate<Type>((t, _) =>
        {
            if (t == null)
            {
                return new Border();
            }

            var disabled = t == typeof(RenderVolumeDataContainer) && !hasRenderVolume;
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Opacity = disabled ? 0.45 : 1.0,
                Margin = new Thickness(2, 1),
            };

            var glyph = new ArcGlyph { Data = ResolveComponentIconGeometry(t), Size = 13, VerticalAlignment = VerticalAlignment.Center };
            ArcTokens.Bind(glyph, ArcGlyph.ForegroundProperty, ResolveComponentIconToken(t));
            row.Children.Add(glyph);
            row.Children.Add(new TextBlock
            {
                Text = disabled ? $"{HumanizeIdentifier(t.Name)} (requires RenderVolume)" : HumanizeIdentifier(t.Name),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
            });
            return row;
        });

        var container = new StackPanel { Width = 288, Spacing = 6, Margin = new Thickness(2) };
        container.Children.Add(searchBox);
        container.Children.Add(listBox);

        var popover = new Popover
        {
            Placement = PopoverPlacement.Top,
            Alignment = PopoverAlignment.Center,
            TriggerMode = PopoverTriggerMode.Manual,
            Content = container,
        };
        Popover.SetAttach(addBtn, popover);

        searchBox.TextChanged += (_, _) => Populate(searchBox.Text?.Trim() ?? string.Empty);
        listBox.SelectionChanged += (_, _) =>
        {
            if (listBox.SelectedItem is Type chosen)
            {
                if (chosen == typeof(RenderVolumeDataContainer) && !hasRenderVolume)
                {
                    return;
                }

                popover.IsOpen = false;
                CommandHistory.Instance.Execute(new AddComponentCommand(entity, chosen));
            }
        };

        addBtn.Click += (_, _) =>
        {
            searchBox.Text = string.Empty;
            Populate(string.Empty);
            popover.IsOpen = !popover.IsOpen;
            if (popover.IsOpen)
            {
                global::Avalonia.Threading.Dispatcher.UIThread.Post(() => searchBox.Focus(), global::Avalonia.Threading.DispatcherPriority.Input);
            }
        };

        return addBtn;
    }

    private static bool PropertyMatchesFilter(PropertyNode prop, string query)
    {
        if (prop.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || HumanizeIdentifier(prop.Name).Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrEmpty(prop.DisplayName) && prop.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (prop is VolumeOverridesPropertyNode volumeProp)
        {
            for (var i = 0; i < volumeProp.Overrides.Count; i++)
            {
                var ovr = volumeProp.Overrides[i];
                if (ovr.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                for (var f = 0; f < ovr.Fields.Count; f++)
                {
                    if (ovr.Fields[f].DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static bool HasComponentType(EntityNode entity, Type componentType)
    {
        for (var i = 0; i < entity.Components.Count; i++)
        {
            if (entity.Components[i].ComponentType == componentType)
            {
                return true;
            }
        }

        return false;
    }

    private static bool EvaluateComponentShowWhen(ComponentNode comp, InspectorPropertyMetadata meta)
    {
        return InspectorPropertyMetadata.EvaluateShowWhen(meta.ShowWhenConditions, propName =>
        {
            for (var i = 0; i < comp.Properties.Count; i++)
            {
                if (string.Equals(comp.Properties[i].Name, propName, StringComparison.Ordinal))
                {
                    return comp.Properties[i].Value;
                }
            }

            if (comp.LiveValue != null)
            {
                var field = comp.ComponentType.GetField(propName, BindingFlags.Public | BindingFlags.Instance);
                if (field != null)
                {
                    return field.GetValue(comp.LiveValue);
                }
            }

            return null;
        });
    }

    internal static string FormatReadOnlyValue(object? val)
    {
        if (val == null)
        {
            return "null";
        }

        if (val is float4x4 m)
        {
            return $"T({m.c3.x:0.##}, {m.c3.y:0.##}, {m.c3.z:0.##})";
        }

        return val.ToString() ?? string.Empty;
    }

    private static Geometry ResolveEntityIconGeometry(EntityNode entity)
    {
        if (HasComponentType(entity, typeof(Camera)))
        {
            return ArcIcons.Camera;
        }

        if (HasComponentType(entity, typeof(DirectionalLight)))
        {
            return ArcIcons.Sun;
        }

        if (HasComponentType(entity, typeof(PunctualLight)))
        {
            return ArcIcons.Lightbulb;
        }

        if (HasComponentType(entity, typeof(RenderVolume)))
        {
            return ArcIcons.Layers;
        }

        if (HasComponentType(entity, typeof(MeshInstance)))
        {
            return ArcIcons.Box;
        }

        return entity.PrefabLink != null ? ArcIcons.Package : ArcIcons.Box;
    }

    private static Geometry ResolveComponentIconGeometry(Type componentType)
    {
        if (componentType == typeof(LocalTransform) || componentType == typeof(LocalToWorld) || componentType == typeof(Hierarchy))
        {
            return ArcIcons.Move;
        }

        if (componentType == typeof(MeshInstance))
        {
            return ArcIcons.Box;
        }

        if (componentType == typeof(Camera))
        {
            return ArcIcons.Camera;
        }

        if (componentType == typeof(DirectionalLight))
        {
            return ArcIcons.Sun;
        }

        if (componentType == typeof(PunctualLight))
        {
            return ArcIcons.Lightbulb;
        }

        if (componentType == typeof(AudioSource) || componentType == typeof(AudioListener))
        {
            return ArcIcons.Volume2;
        }

        if (componentType == typeof(RenderVolume) || componentType == typeof(RenderVolumeDataContainer))
        {
            return ArcIcons.Layers;
        }

        return ArcIcons.SlidersHorizontal;
    }

    private static ArcDesignTokenKind ResolveComponentIconToken(Type componentType)
    {
        if (componentType == typeof(DirectionalLight) || componentType == typeof(PunctualLight) || componentType == typeof(AudioSource) || componentType == typeof(AudioListener))
        {
            return ArcDesignTokenKind.Warning;
        }

        if (componentType == typeof(RenderVolume) || componentType == typeof(RenderVolumeDataContainer))
        {
            return ArcDesignTokenKind.Success;
        }

        if (componentType == typeof(MeshInstance) || componentType == typeof(Camera))
        {
            return ArcDesignTokenKind.Accent;
        }

        return ArcDesignTokenKind.TextSecondary;
    }

    private string MakeProjectRelativePath(string fullPath)
    {
        var projectRoot = _workspace?.ProjectService.CurrentProject?.RootPath;
        if (!string.IsNullOrEmpty(projectRoot))
        {
            try
            {
                return Path.GetRelativePath(projectRoot, fullPath);
            }
            catch
            {
            }
        }

        return Path.GetFileName(fullPath);
    }

    private string MakeProjectRelativeAssetPath(string fullPath)
    {
        var dirs = _workspace?.ProjectService.AssetDirectories;
        if (dirs != null)
        {
            for (var i = 0; i < dirs.Count; i++)
            {
                var dirFull = Path.GetFullPath(dirs[i]);
                if (fullPath.StartsWith(dirFull, StringComparison.OrdinalIgnoreCase))
                {
                    return Path.GetRelativePath(dirFull, fullPath).Replace('\\', '/');
                }
            }
        }

        return Path.GetFileName(fullPath);
    }

    private static Vector3 QuaternionToEulerDegrees(quaternion q)
    {
        var m = new float3x3(q);
        float rx;
        float ry;
        float rz;

        var sy = Math.Clamp(m.c2.x, -1.0f, 1.0f);
        if (MathF.Abs(sy) < 0.99999f)
        {
            rx = MathF.Atan2(-m.c2.y, m.c2.z);
            ry = MathF.Asin(sy);
            rz = MathF.Atan2(-m.c1.x, m.c0.x);
        }
        else
        {
            rx = MathF.Atan2(m.c1.z, m.c1.y);
            ry = MathF.Asin(sy);
            rz = 0.0f;
        }

        const float radToDeg = 180.0f / MathF.PI;
        return new Vector3(rx * radToDeg, ry * radToDeg, rz * radToDeg);
    }
}
