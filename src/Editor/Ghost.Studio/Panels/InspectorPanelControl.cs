using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Ghost.Core;
using Ghost.Editor.Core.Commands;
using Ghost.Editor.Core.Icons;
using Ghost.Editor.Core.Selection;
using Ghost.Editor.Core.Sync;
using Ghost.Engine.Components;
using Ghost.Engine.Utilities;
using Ghost.Studio.Controls;
using Ghost.Studio.Services;
using Misaki.HighPerformance.Mathematics;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Numerics;

namespace Ghost.Studio.Panels;

/// <summary>
/// Renders Scene and Entity property inspectors, collapsible component cards, typed property editors with drag-scrubbing and Undo/Redo, and Volume Overrides.
/// </summary>
public sealed partial class InspectorPanelControl : UserControl
{
    private readonly ScrollViewer _scrollViewer;
    private readonly StackPanel _rootContent;
    private readonly Dictionary<PropertyNode, Vector3> _eulerCache = new Dictionary<PropertyNode, Vector3>();
    private readonly List<Action> _liveRefreshers = new List<Action>();

    private StudioWorkspaceContext? _workspace;
    private HierarchyNode? _inspectedObject;
    private long _lastObservedRevision = -1;
    private int _lastObservedComponentCount = -1;
    private int _lastObservedSelectionCount = -1;
    private bool _isAttached;

    public InspectorPanelControl()
    {
        _rootContent = new StackPanel
        {
            Spacing = 6,
            Margin = new Thickness(8),
        };

        _scrollViewer = new ScrollViewer
        {
            Content = _rootContent,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };

        Content = _scrollViewer;
        this[!BackgroundProperty] = new DynamicResourceExtension("StudioPanelBrush");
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
        _rootContent.Children.Clear();
        _liveRefreshers.Clear();

        var selection = EditorSelection.Instance;
        _inspectedObject = selection.ActiveObject as HierarchyNode;
        _lastObservedRevision = EditorSyncBridge.Instance.Revision;
        _lastObservedSelectionCount = selection.SelectedObjects.Count;

        if (_inspectedObject is SceneNode sceneNode)
        {
            _lastObservedComponentCount = -1;
            BuildSceneInspector(sceneNode);
            return;
        }

        if (selection.ActiveEntity is { } entity)
        {
            _lastObservedComponentCount = entity.Components.Count;
            BuildEntityInspector(entity, selection.SelectedObjects.Count);
            return;
        }

        _lastObservedComponentCount = -1;
        _rootContent.Children.Add(new TextBlock
        {
            Text = "Select an entity or scene to inspect its properties.",
            Opacity = 0.6,
            FontSize = 12,
            Margin = new Thickness(4, 12),
            TextWrapping = TextWrapping.Wrap,
        });
    }

    private void BuildSceneInspector(SceneNode sceneNode)
    {
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        var iconText = new TextBlock
        {
            Text = EditorIcons.SCENE,
            FontSize = 15,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (this.TryFindResource("NerdIconFont", out var iconFontObj) && iconFontObj is FontFamily iconFont)
        {
            iconText.FontFamily = iconFont;
        }

        iconText[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("StudioWarningBrush");
        header.Children.Add(iconText);
        header.Children.Add(new TextBlock
        {
            Text = sceneNode.IsDirty ? $"{sceneNode.Name}*" : sceneNode.Name,
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        header.Children.Add(new TextBlock
        {
            Text = $"#Scene {sceneNode.SceneId}",
            FontSize = 11,
            Opacity = 0.65,
            VerticalAlignment = VerticalAlignment.Center,
        });
        _rootContent.Children.Add(header);

        var badges = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        badges.Children.Add(CreateBadge(sceneNode.IsDirty ? "Modified" : "Clean", sceneNode.IsDirty ? "StudioWarningBrush" : "StudioSuccessBrush"));
        if (EditorSyncBridge.Instance.ActiveSceneId == sceneNode.SceneId)
        {
            badges.Children.Add(CreateBadge("Active", "StudioAccentBrush"));
        }

        badges.Children.Add(CreateBadge($"{sceneNode.SceneEntityCount} Entities", "StudioTextSecondaryBrush"));
        _rootContent.Children.Add(badges);

        _rootContent.Children.Add(new Separator { Margin = new Thickness(0, 4) });

        var hasFile = !string.IsNullOrEmpty(sceneNode.ScenePath) && File.Exists(sceneNode.ScenePath);
        var assetRow = new Grid { ColumnDefinitions = new ColumnDefinitions("70,*,Auto"), ColumnSpacing = 6 };
        assetRow.Children.Add(new TextBlock { Text = "Asset", FontSize = 12, Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center });

        var relPath = hasFile ? MakeProjectRelativePath(sceneNode.ScenePath!) : "Unsaved Scene";
        var pathText = new TextBlock
        {
            Text = relPath,
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = hasFile ? 1.0 : 0.55,
        };
        if (hasFile)
        {
            ToolTip.SetTip(pathText, sceneNode.ScenePath);
        }

        Grid.SetColumn(pathText, 1);
        assetRow.Children.Add(pathText);

        if (hasFile)
        {
            var pingBtn = new Button { Content = "Select", Padding = new Thickness(6, 2) };
            pingBtn.Click += (_, _) => _workspace?.PingAssetInProject?.Invoke(sceneNode.ScenePath!);
            Grid.SetColumn(pingBtn, 2);
            assetRow.Children.Add(pingBtn);
        }

        _rootContent.Children.Add(assetRow);

        var actions = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        var saveBtn = new Button { Content = "Save Scene", Margin = new Thickness(0, 0, 6, 6) };
        saveBtn.Click += async (_, _) =>
        {
            if (_workspace?.SaveSceneAsync != null)
            {
                await _workspace.SaveSceneAsync(sceneNode.SceneId, false);
            }
        };

        var saveAsBtn = new Button { Content = "Save As...", Margin = new Thickness(0, 0, 6, 6) };
        saveAsBtn.Click += async (_, _) =>
        {
            if (_workspace?.SaveSceneAsync != null)
            {
                await _workspace.SaveSceneAsync(sceneNode.SceneId, true);
            }
        };

        var setActiveBtn = new Button
        {
            Content = "Set Active",
            IsEnabled = EditorSyncBridge.Instance.ActiveSceneId != sceneNode.SceneId,
            Margin = new Thickness(0, 0, 6, 6),
        };
        setActiveBtn.Click += (_, _) =>
        {
            _workspace?.SceneSession?.SetActiveScene(sceneNode.SceneId);
            RebuildInspector();
        };

        var unloadBtn = new Button
        {
            Content = "Unload",
            IsEnabled = EditorSyncBridge.Instance.GetRegisteredSceneIds().Count > 1,
            Margin = new Thickness(0, 0, 6, 6),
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
            var setDefaultBtn = new Button { Content = "Set as Default Scene", Margin = new Thickness(0, 0, 6, 6) };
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

        _rootContent.Children.Add(actions);
    }

    private void BuildEntityInspector(EntityNode entity, int selectedCount)
    {
        if (selectedCount > 1)
        {
            _rootContent.Children.Add(new TextBlock
            {
                Text = $"Active of {selectedCount} selected entities",
                FontSize = 11,
                Opacity = 0.7,
            });
        }

        var headerGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
        var nameBox = new TextBox { Text = entity.Name, FontWeight = FontWeight.SemiBold };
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

        var idBadge = new TextBlock
        {
            Text = entity.EcsEntity.IsValid ? $"#{entity.EcsEntity.ID}" : $"#{entity.Id}",
            FontSize = 11,
            Opacity = 0.65,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(nameBox, 0);
        Grid.SetColumn(idBadge, 1);
        headerGrid.Children.Add(nameBox);
        headerGrid.Children.Add(idBadge);
        _rootContent.Children.Add(headerGrid);

        if (entity.PrefabLink != null)
        {
            var prefabRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 6 };
            prefabRow.Children.Add(CreateBadge("Prefab", "StudioAccentHoveredBrush"));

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
            Grid.SetColumn(prefabLabel, 1);
            prefabRow.Children.Add(prefabLabel);

            if (!string.IsNullOrEmpty(prefabSourcePath))
            {
                var selectBtn = new Button { Content = "Select", Padding = new Thickness(6, 2) };
                var capturedPath = prefabSourcePath;
                selectBtn.Click += (_, _) => _workspace?.PingAssetInProject?.Invoke(capturedPath);
                Grid.SetColumn(selectBtn, 2);
                prefabRow.Children.Add(selectBtn);
            }

            _rootContent.Children.Add(prefabRow);
        }

        _rootContent.Children.Add(new Separator { Margin = new Thickness(0, 2) });

        for (var i = 0; i < entity.Components.Count; i++)
        {
            _rootContent.Children.Add(BuildComponentCard(entity, entity.Components[i]));
        }

        _rootContent.Children.Add(new Separator { Margin = new Thickness(0, 4) });
        _rootContent.Children.Add(BuildAddComponentFooter(entity));
    }

    private Control BuildComponentCard(EntityNode entity, ComponentNode comp)
    {
        var headerGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
        headerGrid.Children.Add(new TextBlock
        {
            Text = comp.TypeName,
            FontWeight = FontWeight.SemiBold,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var removeBtn = new Button
        {
            Content = "X",
            Padding = new Thickness(5, 1),
            MinHeight = 20,
            FontSize = 10,
        };
        ToolTip.SetTip(removeBtn, $"Remove {comp.TypeName}");
        removeBtn.Click += (_, e) =>
        {
            e.Handled = true;
            CommandHistory.Instance.Execute(new RemoveComponentCommand(entity, comp));
        };
        Grid.SetColumn(removeBtn, 1);
        headerGrid.Children.Add(removeBtn);

        var body = new StackPanel { Spacing = 5, Margin = new Thickness(4, 4, 2, 4) };

        string? currentGroup = null;
        for (var i = 0; i < comp.Properties.Count; i++)
        {
            var prop = comp.Properties[i];
            if (prop is VolumeOverridesPropertyNode volumeProp)
            {
                body.Children.Add(BuildVolumeOverridesSection(entity, volumeProp));
                continue;
            }

            if (!string.IsNullOrEmpty(prop.GroupName) && !string.Equals(prop.GroupName, currentGroup, StringComparison.Ordinal))
            {
                currentGroup = prop.GroupName;
                body.Children.Add(new TextBlock
                {
                    Text = currentGroup,
                    FontSize = 11,
                    FontWeight = FontWeight.SemiBold,
                    Opacity = 0.72,
                    Margin = new Thickness(0, 4, 0, 1),
                });
            }

            body.Children.Add(BuildPropertyRow(prop));
        }

        var expander = new Expander
        {
            Header = headerGrid,
            Content = body,
            IsExpanded = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(4),
        };
        expander[!Expander.BackgroundProperty] = new DynamicResourceExtension("StudioPanelElevatedBrush");
        return expander;
    }

    private Control BuildPropertyRow(PropertyNode prop)
    {
        if (prop is MaterialPalettePropertyNode paletteProp)
        {
            return BuildMaterialPaletteEditor(paletteProp);
        }

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("118,*"), ColumnSpacing = 8 };
        var label = new TextBlock
        {
            Text = string.IsNullOrEmpty(prop.DisplayName) ? prop.Name : prop.DisplayName,
            FontSize = 12,
            Opacity = prop.IsReadOnly ? 0.65 : 0.9,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(label, prop.Name);
        Grid.SetColumn(label, 0);
        row.Children.Add(label);

        var editor = BuildPropertyEditorControl(prop);
        Grid.SetColumn(editor, 1);
        row.Children.Add(editor);

        return row;
    }

    private Control BuildPropertyEditorControl(PropertyNode prop)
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

        if (prop.IsReadOnly)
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
            prop);
    }

    private Control BuildMaterialPaletteEditor(MaterialPalettePropertyNode paletteProp)
    {
        var panel = new StackPanel { Spacing = 4 };
        var headerRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        headerRow.Children.Add(new TextBlock
        {
            Text = $"{(string.IsNullOrEmpty(paletteProp.DisplayName) ? paletteProp.Name : paletteProp.DisplayName)} ({paletteProp.MaterialGuids.Count})",
            FontSize = 12,
            Opacity = 0.9,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var addBtn = new Button { Content = "+ Slot", Padding = new Thickness(6, 1), MinHeight = 22 };
        addBtn.Click += (_, _) =>
        {
            var oldArr = paletteProp.MaterialGuids.ToArray();
            var nextArr = new Guid[oldArr.Length + 1];
            Array.Copy(oldArr, nextArr, oldArr.Length);
            nextArr[^1] = Guid.Empty;
            CommandHistory.Instance.Execute(new ModifyPropertyCommand(paletteProp, oldArr, nextArr));
        };
        Grid.SetColumn(addBtn, 1);
        headerRow.Children.Add(addBtn);
        panel.Children.Add(headerRow);

        for (var idx = 0; idx < paletteProp.MaterialGuids.Count; idx++)
        {
            var slotIndex = idx;
            var slotGuid = paletteProp.MaterialGuids[slotIndex];
            var slotRow = new Grid { ColumnDefinitions = new ColumnDefinitions("34,*,Auto,Auto"), ColumnSpacing = 4 };
            slotRow.Children.Add(new TextBlock
            {
                Text = $"[{slotIndex}]",
                FontSize = 11,
                Opacity = 0.65,
                VerticalAlignment = VerticalAlignment.Center,
            });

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
            Grid.SetColumn(picker, 1);
            slotRow.Children.Add(picker);

            var editBtn = new Button { Content = "Edit", Padding = new Thickness(5, 1), MinHeight = 22 };
            var hasEditablePath = _workspace?.AssetCatalog != null
                && _workspace.AssetCatalog.TryGetByGuid(slotGuid, out var matEntry)
                && !string.IsNullOrEmpty(matEntry.FullSourcePath)
                && matEntry.FullSourcePath.EndsWith(".gmat", StringComparison.OrdinalIgnoreCase);
            editBtn.IsEnabled = hasEditablePath;
            editBtn.Click += (_, _) =>
            {
                if (_workspace?.AssetCatalog != null
                    && _workspace.AssetCatalog.TryGetByGuid(slotGuid, out var entry)
                    && !string.IsNullOrEmpty(entry.FullSourcePath))
                {
                    _workspace.OpenAssetInEditor?.Invoke(entry.FullSourcePath);
                }
            };
            Grid.SetColumn(editBtn, 2);
            slotRow.Children.Add(editBtn);

            var delBtn = new Button { Content = "X", Padding = new Thickness(5, 1), MinHeight = 22 };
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
            Grid.SetColumn(delBtn, 3);
            slotRow.Children.Add(delBtn);

            panel.Children.Add(slotRow);
        }

        return panel;
    }

    internal Control BuildTypedValueEditor(Type valueType, string fieldName, Func<object?> getter, Action<object?> applyLive, Action<object?, object?> commitChange, PropertyNode? cacheKey = null)
    {
        if (valueType == typeof(bool))
        {
            var cb = new CheckBox { IsChecked = getter() is bool b && b, MinHeight = 22 };
            var suppress = false;
            cb.IsCheckedChanged += (_, _) =>
            {
                if (suppress)
                {
                    return;
                }

                var oldVal = getter() is bool prev && prev;
                var newVal = cb.IsChecked == true;
                if (oldVal != newVal)
                {
                    commitChange(oldVal, newVal);
                }
            };
            _liveRefreshers.Add(() =>
            {
                var cur = getter() is bool bVal && bVal;
                if (cb.IsChecked != cur)
                {
                    suppress = true;
                    cb.IsChecked = cur;
                    suppress = false;
                }
            });
            return cb;
        }

        if (valueType.IsEnum)
        {
            var enumValues = Enum.GetValues(valueType);
            var list = new List<object>(enumValues.Length);
            foreach (var v in enumValues)
            {
                if (v != null)
                {
                    list.Add(v);
                }
            }

            var combo = new ComboBox
            {
                ItemsSource = list,
                SelectedItem = getter(),
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            var suppress = false;
            combo.SelectionChanged += (_, _) =>
            {
                if (suppress || combo.SelectedItem == null)
                {
                    return;
                }

                var oldVal = getter();
                var newVal = combo.SelectedItem;
                if (!Equals(oldVal, newVal))
                {
                    commitChange(oldVal, newVal);
                }
            };
            _liveRefreshers.Add(() =>
            {
                var cur = getter();
                if (!Equals(combo.SelectedItem, cur))
                {
                    suppress = true;
                    combo.SelectedItem = cur;
                    suppress = false;
                }
            });
            return combo;
        }

        if (valueType == typeof(string))
        {
            var box = new TextBox { Text = getter() as string ?? string.Empty };
            void Commit()
            {
                var oldVal = getter() as string ?? string.Empty;
                var nextVal = box.Text ?? string.Empty;
                if (!string.Equals(oldVal, nextVal, StringComparison.Ordinal))
                {
                    commitChange(oldVal, nextVal);
                }
            }

            box.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    Commit();
                    e.Handled = true;
                }
            };
            box.LostFocus += (_, _) => Commit();
            _liveRefreshers.Add(() =>
            {
                if (!box.IsFocused)
                {
                    var cur = getter() as string ?? string.Empty;
                    if (!string.Equals(box.Text, cur, StringComparison.Ordinal))
                    {
                        box.Text = cur;
                    }
                }
            });
            return box;
        }

        if (valueType == typeof(float))
        {
            return CreateScrubFloatControl(null, null, 0.05f, () => getter() is float f ? f : 0.0f,
                v => applyLive(v),
                (start, end) => commitChange(start, end));
        }

        if (valueType == typeof(double))
        {
            return CreateScrubFloatControl(null, null, 0.05f, () => getter() is double d ? (float)d : 0.0f,
                v => applyLive((double)v),
                (start, end) => commitChange((double)start, (double)end));
        }

        if (valueType == typeof(int))
        {
            return CreateScrubIntControl(null, null, () => getter() is int iv ? iv : 0,
                v => applyLive(v),
                (start, end) => commitChange(start, end));
        }

        if (valueType == typeof(uint))
        {
            return CreateScrubIntControl(null, null, () => getter() is uint uv ? (int)Math.Min(uv, int.MaxValue) : 0,
                v => applyLive((uint)Math.Max(0, v)),
                (start, end) => commitChange((uint)Math.Max(0, start), (uint)Math.Max(0, end)));
        }

        if (valueType == typeof(float2) || valueType == typeof(Vector2))
        {
            var isMath = valueType == typeof(float2);
            float GetComp(int idx)
            {
                var raw = getter();
                if (raw is float2 f2) { return idx == 0 ? f2.x : f2.y; }
                if (raw is Vector2 v2) { return idx == 0 ? v2.X : v2.Y; }
                return 0.0f;
            }

            object MakeVec(float x, float y) => isMath ? new float2(x, y) : new Vector2(x, y);
            return CreateMultiFloatEditor(new[] { "X", "Y" }, new[] { Color.Parse("#D94A4A"), Color.Parse("#4DB865") }, 0.05f, GetComp,
                (idx, val) => applyLive(MakeVec(idx == 0 ? val : GetComp(0), idx == 1 ? val : GetComp(1))),
                (idx, startComp, endComp) =>
                {
                    var x0 = idx == 0 ? startComp : GetComp(0);
                    var y0 = idx == 1 ? startComp : GetComp(1);
                    var x1 = idx == 0 ? endComp : GetComp(0);
                    var y1 = idx == 1 ? endComp : GetComp(1);
                    commitChange(MakeVec(x0, y0), MakeVec(x1, y1));
                },
                isColor: false, hasAlpha: false, getter, applyLive, commitChange);
        }

        if (valueType == typeof(float3) || valueType == typeof(Vector3))
        {
            var isMath = valueType == typeof(float3);
            var isColor = IsColorFieldName(fieldName);
            float GetComp(int idx)
            {
                var raw = getter();
                if (raw is float3 f3) { return idx == 0 ? f3.x : (idx == 1 ? f3.y : f3.z); }
                if (raw is Vector3 v3) { return idx == 0 ? v3.X : (idx == 1 ? v3.Y : v3.Z); }
                return 0.0f;
            }

            object MakeVec(float x, float y, float z) => isMath ? new float3(x, y, z) : new Vector3(x, y, z);
            return CreateMultiFloatEditor(new[] { "X", "Y", "Z" }, new[] { Color.Parse("#D94A4A"), Color.Parse("#4DB865"), Color.Parse("#4A90E2") }, 0.05f, GetComp,
                (idx, val) => applyLive(MakeVec(idx == 0 ? val : GetComp(0), idx == 1 ? val : GetComp(1), idx == 2 ? val : GetComp(2))),
                (idx, startComp, endComp) =>
                {
                    var x0 = idx == 0 ? startComp : GetComp(0);
                    var y0 = idx == 1 ? startComp : GetComp(1);
                    var z0 = idx == 2 ? startComp : GetComp(2);
                    var x1 = idx == 0 ? endComp : GetComp(0);
                    var y1 = idx == 1 ? endComp : GetComp(1);
                    var z1 = idx == 2 ? endComp : GetComp(2);
                    commitChange(MakeVec(x0, y0, z0), MakeVec(x1, y1, z1));
                },
                isColor, hasAlpha: false, getter, applyLive, commitChange);
        }

        if (valueType == typeof(float4) || valueType == typeof(Vector4))
        {
            var isMath = valueType == typeof(float4);
            var isColor = IsColorFieldName(fieldName);
            float GetComp(int idx)
            {
                var raw = getter();
                if (raw is float4 f4) { return idx == 0 ? f4.x : (idx == 1 ? f4.y : (idx == 2 ? f4.z : f4.w)); }
                if (raw is Vector4 v4) { return idx == 0 ? v4.X : (idx == 1 ? v4.Y : (idx == 2 ? v4.Z : v4.W)); }
                return 0.0f;
            }

            object MakeVec(float x, float y, float z, float w) => isMath ? new float4(x, y, z, w) : new Vector4(x, y, z, w);
            return CreateMultiFloatEditor(new[] { "X", "Y", "Z", "W" }, new[] { Color.Parse("#D94A4A"), Color.Parse("#4DB865"), Color.Parse("#4A90E2"), Color.Parse("#8A8A8A") }, 0.05f, GetComp,
                (idx, val) => applyLive(MakeVec(idx == 0 ? val : GetComp(0), idx == 1 ? val : GetComp(1), idx == 2 ? val : GetComp(2), idx == 3 ? val : GetComp(3))),
                (idx, startComp, endComp) =>
                {
                    var x0 = idx == 0 ? startComp : GetComp(0);
                    var y0 = idx == 1 ? startComp : GetComp(1);
                    var z0 = idx == 2 ? startComp : GetComp(2);
                    var w0 = idx == 3 ? startComp : GetComp(3);
                    var x1 = idx == 0 ? endComp : GetComp(0);
                    var y1 = idx == 1 ? endComp : GetComp(1);
                    var z1 = idx == 2 ? endComp : GetComp(2);
                    var w1 = idx == 3 ? endComp : GetComp(3);
                    commitChange(MakeVec(x0, y0, z0, w0), MakeVec(x1, y1, z1, w1));
                },
                isColor, hasAlpha: true, getter, applyLive, commitChange);
        }

        if (valueType == typeof(quaternion))
        {
            Vector3 GetEulerDegrees()
            {
                var q = getter() is quaternion qVal ? qVal : quaternion.identity;
                if (cacheKey != null && _eulerCache.TryGetValue(cacheKey, out var cached))
                {
                    var fromCached = quaternion.EulerXYZ(math.radians(cached.X), math.radians(cached.Y), math.radians(cached.Z));
                    if (MathF.Abs(math.dot(q.value, fromCached.value)) > 0.9998f)
                    {
                        return cached;
                    }
                }

                var deg = QuaternionToEulerDegrees(q);
                if (cacheKey != null)
                {
                    _eulerCache[cacheKey] = deg;
                }

                return deg;
            }

            float GetAxis(int idx)
            {
                var e = GetEulerDegrees();
                return idx == 0 ? e.X : (idx == 1 ? e.Y : e.Z);
            }

            quaternion FromDeg(Vector3 deg) => quaternion.EulerXYZ(math.radians(deg.X), math.radians(deg.Y), math.radians(deg.Z));

            return CreateMultiFloatEditor(new[] { "X", "Y", "Z" }, new[] { Color.Parse("#D94A4A"), Color.Parse("#4DB865"), Color.Parse("#4A90E2") }, 0.35f, GetAxis,
                (idx, val) =>
                {
                    var deg = GetEulerDegrees();
                    var next = new Vector3(idx == 0 ? val : deg.X, idx == 1 ? val : deg.Y, idx == 2 ? val : deg.Z);
                    if (cacheKey != null)
                    {
                        _eulerCache[cacheKey] = next;
                    }

                    applyLive(FromDeg(next));
                },
                (idx, startDeg, endDeg) =>
                {
                    var cur = GetEulerDegrees();
                    var oldVec = new Vector3(idx == 0 ? startDeg : cur.X, idx == 1 ? startDeg : cur.Y, idx == 2 ? startDeg : cur.Z);
                    var newVec = new Vector3(idx == 0 ? endDeg : cur.X, idx == 1 ? endDeg : cur.Y, idx == 2 ? endDeg : cur.Z);
                    if (cacheKey != null)
                    {
                        _eulerCache[cacheKey] = newVec;
                    }

                    commitChange(FromDeg(oldVec), FromDeg(newVec));
                },
                isColor: false, hasAlpha: false, getter, applyLive, commitChange);
        }

        return BuildReadOnlyValueControl(getter);
    }

    private Control CreateMultiFloatEditor(string[] labels, Color[] chipColors, float dragSpeed, Func<int, float> getComp, Action<int, float> applyComp, Action<int, float, float> commitComp, bool isColor, bool hasAlpha, Func<object?> rawGetter, Action<object?> applyRaw, Action<object?, object?> commitRaw)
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

        for (var i = 0; i < labels.Length; i++)
        {
            var idx = i;
            var ctrl = CreateScrubFloatControl(labels[idx], chipColors[idx], dragSpeed,
                () => getComp(idx),
                v => applyComp(idx, v),
                (s, e) => commitComp(idx, s, e));
            Grid.SetColumn(ctrl, idx);
            grid.Children.Add(ctrl);
        }

        if (isColor)
        {
            var swatchBorder = new Border
            {
                Width = 24,
                Height = 22,
                CornerRadius = new CornerRadius(3),
                BorderThickness = new Thickness(1),
                Cursor = new Cursor(StandardCursorType.Hand),
            };
            swatchBorder[!Border.BorderBrushProperty] = new DynamicResourceExtension("StudioBorderSubtleBrush");

            Color ReadColor()
            {
                var r = (byte)Math.Clamp(MathF.Round(getComp(0) * 255.0f), 0.0f, 255.0f);
                var g = (byte)Math.Clamp(MathF.Round(getComp(1) * 255.0f), 0.0f, 255.0f);
                var b = (byte)Math.Clamp(MathF.Round(getComp(2) * 255.0f), 0.0f, 255.0f);
                var a = hasAlpha ? (byte)Math.Clamp(MathF.Round(getComp(3) * 255.0f), 0.0f, 255.0f) : (byte)255;
                return Color.FromArgb(a, r, g, b);
            }

            swatchBorder.Background = new SolidColorBrush(ReadColor());
            _liveRefreshers.Add(() =>
            {
                var c = ReadColor();
                if (swatchBorder.Background is not SolidColorBrush sb || sb.Color != c)
                {
                    swatchBorder.Background = new SolidColorBrush(c);
                }
            });

            swatchBorder.PointerPressed += (_, _) =>
            {
                var startRaw = rawGetter();
                var cur = ReadColor();
                object ColorToValue(Color c)
                {
                    var rf = c.R / 255.0f;
                    var gf = c.G / 255.0f;
                    var bf = c.B / 255.0f;
                    var af = c.A / 255.0f;
                    if (startRaw is float3) { return new float3(rf, gf, bf); }
                    if (startRaw is Vector3) { return new Vector3(rf, gf, bf); }
                    if (startRaw is float4) { return new float4(rf, gf, bf, af); }
                    return new Vector4(rf, gf, bf, af);
                }

                var preview = new Border { Height = 24, CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(cur) };
                var rSlider = new Slider { Minimum = 0, Maximum = 255, Value = cur.R };
                var gSlider = new Slider { Minimum = 0, Maximum = 255, Value = cur.G };
                var bSlider = new Slider { Minimum = 0, Maximum = 255, Value = cur.B };
                var aSlider = new Slider { Minimum = 0, Maximum = 255, Value = cur.A };

                Color CurrentSliderColor() => Color.FromArgb(
                    hasAlpha ? (byte)Math.Round(aSlider.Value) : (byte)255,
                    (byte)Math.Round(rSlider.Value),
                    (byte)Math.Round(gSlider.Value),
                    (byte)Math.Round(bSlider.Value));

                void PushColor()
                {
                    var c = CurrentSliderColor();
                    preview.Background = new SolidColorBrush(c);
                    swatchBorder.Background = new SolidColorBrush(c);
                    applyRaw(ColorToValue(c));
                }

                rSlider.PropertyChanged += (_, a) => { if (a.Property == RangeBase.ValueProperty) { PushColor(); } };
                gSlider.PropertyChanged += (_, a) => { if (a.Property == RangeBase.ValueProperty) { PushColor(); } };
                bSlider.PropertyChanged += (_, a) => { if (a.Property == RangeBase.ValueProperty) { PushColor(); } };
                aSlider.PropertyChanged += (_, a) => { if (a.Property == RangeBase.ValueProperty) { PushColor(); } };

                var pickerStack = new StackPanel { Width = 220, Spacing = 4 };
                pickerStack.Children.Add(preview);
                pickerStack.Children.Add(new TextBlock { Text = "Red", FontSize = 11 });
                pickerStack.Children.Add(rSlider);
                pickerStack.Children.Add(new TextBlock { Text = "Green", FontSize = 11 });
                pickerStack.Children.Add(gSlider);
                pickerStack.Children.Add(new TextBlock { Text = "Blue", FontSize = 11 });
                pickerStack.Children.Add(bSlider);
                if (hasAlpha)
                {
                    pickerStack.Children.Add(new TextBlock { Text = "Alpha", FontSize = 11 });
                    pickerStack.Children.Add(aSlider);
                }

                var flyout = new Flyout { Content = pickerStack, Placement = PlacementMode.BottomEdgeAlignedRight };
                flyout.Closed += (_, _) =>
                {
                    var finalRaw = ColorToValue(CurrentSliderColor());
                    if (!Equals(startRaw, finalRaw))
                    {
                        commitRaw(startRaw, finalRaw);
                    }
                };
                flyout.ShowAt(swatchBorder);
            };

            Grid.SetColumn(swatchBorder, labels.Length);
            grid.Children.Add(swatchBorder);
        }

        return grid;
    }

    private Control CreateScrubFloatControl(string? chipLabel, Color? chipColor, float dragSpeed, Func<float> getter, Action<float> applyLive, Action<float, float> commitChange)
    {
        var box = new TextBox
        {
            Text = FormatFloat(getter()),
            MinWidth = 36,
            Padding = new Thickness(4, 2),
        };

        void CommitBoxText()
        {
            var oldVal = getter();
            if (float.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && float.IsFinite(parsed))
            {
                if (MathF.Abs(parsed - oldVal) > 1e-6f)
                {
                    commitChange(oldVal, parsed);
                }

                box.Text = FormatFloat(parsed);
            }
            else
            {
                box.Text = FormatFloat(oldVal);
            }
        }

        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                CommitBoxText();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                box.Text = FormatFloat(getter());
                e.Handled = true;
            }
        };
        box.LostFocus += (_, _) => CommitBoxText();

        _liveRefreshers.Add(() =>
        {
            if (!box.IsFocused)
            {
                var expected = FormatFloat(getter());
                if (!string.Equals(box.Text, expected, StringComparison.Ordinal))
                {
                    box.Text = expected;
                }
            }
        });

        if (string.IsNullOrEmpty(chipLabel))
        {
            return box;
        }

        var chip = new Border
        {
            Background = new SolidColorBrush(chipColor ?? Colors.Gray),
            CornerRadius = new CornerRadius(3, 0, 0, 3),
            Padding = new Thickness(5, 0),
            Cursor = new Cursor(StandardCursorType.SizeWestEast),
            Child = new TextBlock
            {
                Text = chipLabel,
                FontSize = 11,
                FontWeight = FontWeight.Bold,
                Foreground = Brushes.White,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };

        var isScrubbing = false;
        var scrubStartX = 0.0;
        var scrubStartValue = 0.0f;
        var scrubLastValue = 0.0f;

        chip.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(chip).Properties.IsLeftButtonPressed)
            {
                return;
            }

            isScrubbing = true;
            scrubStartX = e.GetPosition(this).X;
            scrubStartValue = getter();
            scrubLastValue = scrubStartValue;
            e.Pointer.Capture(chip);
            e.Handled = true;
        };

        chip.PointerMoved += (_, e) =>
        {
            if (!isScrubbing)
            {
                return;
            }

            var dx = (float)(e.GetPosition(this).X - scrubStartX);
            var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? dragSpeed * 0.1f : dragSpeed;
            scrubLastValue = scrubStartValue + dx * step;
            applyLive(scrubLastValue);
            box.Text = FormatFloat(scrubLastValue);
            e.Handled = true;
        };

        chip.PointerReleased += (_, e) =>
        {
            if (!isScrubbing)
            {
                return;
            }

            isScrubbing = false;
            e.Pointer.Capture(null);
            if (MathF.Abs(scrubLastValue - scrubStartValue) > 1e-6f)
            {
                commitChange(scrubStartValue, scrubLastValue);
            }

            e.Handled = true;
        };

        var container = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        Grid.SetColumn(chip, 0);
        Grid.SetColumn(box, 1);
        container.Children.Add(chip);
        container.Children.Add(box);
        return container;
    }

    private Control CreateScrubIntControl(string? chipLabel, Color? chipColor, Func<int> getter, Action<int> applyLive, Action<int, int> commitChange)
    {
        var box = new TextBox
        {
            Text = getter().ToString(CultureInfo.InvariantCulture),
            MinWidth = 40,
            Padding = new Thickness(4, 2),
        };

        void CommitBoxText()
        {
            var oldVal = getter();
            if (int.TryParse(box.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                if (parsed != oldVal)
                {
                    commitChange(oldVal, parsed);
                }

                box.Text = parsed.ToString(CultureInfo.InvariantCulture);
            }
            else
            {
                box.Text = oldVal.ToString(CultureInfo.InvariantCulture);
            }
        }

        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                CommitBoxText();
                e.Handled = true;
            }
        };
        box.LostFocus += (_, _) => CommitBoxText();

        _liveRefreshers.Add(() =>
        {
            if (!box.IsFocused)
            {
                var expected = getter().ToString(CultureInfo.InvariantCulture);
                if (!string.Equals(box.Text, expected, StringComparison.Ordinal))
                {
                    box.Text = expected;
                }
            }
        });

        return box;
    }

    private Control BuildReadOnlyValueControl(Func<object?> getter)
    {
        var text = new TextBlock
        {
            Text = FormatReadOnlyValue(getter()),
            FontSize = 11,
            Opacity = 0.72,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _liveRefreshers.Add(() =>
        {
            var formatted = FormatReadOnlyValue(getter());
            if (!string.Equals(text.Text, formatted, StringComparison.Ordinal))
            {
                text.Text = formatted;
            }
        });
        return text;
    }

    private Control BuildAddComponentFooter(EntityNode entity)
    {
        var addBtn = new Button
        {
            Content = "Add Component",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 8),
        };

        addBtn.Click += (_, _) =>
        {
            var allTypes = ComponentNodeFactory.DiscoverComponentTypes();
            var hasRenderVolume = HasComponentType(entity, typeof(RenderVolume));

            var searchBox = new TextBox { PlaceholderText = "Search components...", Margin = new Thickness(0, 0, 0, 6) };
            var listBox = new ListBox { Width = 280, MaxHeight = 320 };
            var flyout = new Flyout { Placement = PlacementMode.Top };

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

                    if (string.IsNullOrWhiteSpace(query) || t.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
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
                return new TextBlock
                {
                    Text = disabled ? $"{t.Name} (requires RenderVolume)" : t.Name,
                    FontSize = 12,
                    Opacity = disabled ? 0.45 : 1.0,
                };
            });

            Populate(string.Empty);
            searchBox.TextChanged += (_, _) => Populate(searchBox.Text?.Trim() ?? string.Empty);
            listBox.SelectionChanged += (_, _) =>
            {
                if (listBox.SelectedItem is Type chosen)
                {
                    if (chosen == typeof(RenderVolumeDataContainer) && !hasRenderVolume)
                    {
                        return;
                    }

                    flyout.Hide();
                    CommandHistory.Instance.Execute(new AddComponentCommand(entity, chosen));
                }
            };

            var container = new StackPanel { Width = 292 };
            container.Children.Add(searchBox);
            container.Children.Add(listBox);
            flyout.Content = container;
            flyout.ShowAt(addBtn);
            searchBox.Focus();
        };

        return addBtn;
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

    private static bool IsColorFieldName(string name)
    {
        return name.Contains("color", StringComparison.OrdinalIgnoreCase)
            || name.Contains("tint", StringComparison.OrdinalIgnoreCase)
            || name.Contains("albedo", StringComparison.OrdinalIgnoreCase);
    }

    private static string FormatFloat(float v)
    {
        return MathF.Abs(v) < 1e-6f ? "0" : v.ToString("0.###", CultureInfo.InvariantCulture);
    }

    private static string FormatReadOnlyValue(object? val)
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

    private static Border CreateBadge(string text, string foregroundResourceKey)
    {
        var label = new TextBlock { Text = text, FontSize = 10, FontWeight = FontWeight.SemiBold };
        label[!TextBlock.ForegroundProperty] = new DynamicResourceExtension(foregroundResourceKey);

        var border = new Border
        {
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(6, 2),
            Child = label,
        };
        border[!Border.BackgroundProperty] = new DynamicResourceExtension("StudioControlBrush");
        return border;
    }
}
