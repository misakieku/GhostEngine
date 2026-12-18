using Avalonia.Controls;
using Avalonia.Layout;
using Ghost.Studio.Documents;
using System;
using System.Collections.Generic;
using System.IO;
using TKCode.Arc;

namespace Ghost.Studio.Docking;

/// <summary>
/// Builds and manages the default 5-pane Unity-style docking layout for GhostStudio using <see cref="DockLayout"/>.
/// </summary>
public sealed class StudioDockFactory
{
    public const string SCENE_ID = "Scene";
    public const string HIERARCHY_ID = "Hierarchy";
    public const string INSPECTOR_ID = "Inspector";
    public const string PROJECT_ID = "Project";
    public const string CONSOLE_ID = "Console";

    private readonly Dictionary<string, Control> _views;
    private readonly DockLayout _dockLayout;
    private readonly Dictionary<DockPane, Action> _dirtyUnsubscribers = new Dictionary<DockPane, Action>();

    public StudioDockFactory(Dictionary<string, Control> views, DockLayout dockLayout)
    {
        _views = views;
        _dockLayout = dockLayout;
        _dockLayout.PaneClosed += HandlePaneClosed;
        _dockLayout.PaneResolver = ResolveBuiltInPane;
    }

    public DockWorkspace CreateLayout() => CreatePresetLayout(StudioLayoutPreset.Default);

    public DockWorkspace CreatePresetLayout(StudioLayoutPreset preset)
    {
        var preservedDocuments = new List<(string Id, string Title, bool IsModified, Control Content)>();
        if (_dockLayout.Workspace != null)
        {
            foreach (var pane in _dockLayout.Workspace.AllPanes())
            {
                if (!IsBuiltInPane(pane.Id) && pane.Content is Control docControl)
                {
                    preservedDocuments.Add((pane.Id, pane.Title, pane.IsModified, docControl));
                }

                DetachPaneCallbacks(pane);
                pane.Content = null;
            }
        }

        var scenePane = CreateScenePane();
        var hierarchyPane = CreateToolPane(HIERARCHY_ID, "Hierarchy", DockSide.Left, 280);
        var inspectorPane = CreateToolPane(INSPECTOR_ID, "Inspector", DockSide.Right, 340);
        var projectPane = CreateToolPane(PROJECT_ID, "Project", DockSide.Bottom, 240);
        var consolePane = CreateToolPane(CONSOLE_ID, "Console", DockSide.Bottom, 240);

        var documentPanes = new List<DockPane>(1 + preservedDocuments.Count);
        documentPanes.Add(scenePane);
        for (var i = 0; i < preservedDocuments.Count; i++)
        {
            var docInfo = preservedDocuments[i];
            var restoredPane = CreateDocumentPane(docInfo.Id, docInfo.Title, docInfo.Content);
            restoredPane.IsModified = docInfo.IsModified;
            documentPanes.Add(restoredPane);
        }

        var documentGroup = new DockGroup(documentPanes.ToArray());
        documentGroup.ActivePane = scenePane;

        DockNode root = preset switch
        {
            StudioLayoutPreset.TwoByThree => BuildTwoByThreeRoot(documentGroup, hierarchyPane, inspectorPane, projectPane, consolePane),
            StudioLayoutPreset.Wide => BuildWideRoot(documentGroup, hierarchyPane, inspectorPane, projectPane, consolePane),
            StudioLayoutPreset.Tall => BuildTallRoot(documentGroup, hierarchyPane, inspectorPane, projectPane, consolePane),
            _ => BuildDefaultRoot(documentGroup, hierarchyPane, inspectorPane, projectPane, consolePane),
        };

        var workspace = new DockWorkspace { Root = root };
        _dockLayout.Workspace = workspace;
        _dockLayout.ActivePane = scenePane;
        return workspace;
    }

    public DockPane? ResolveBuiltInPane(string id)
    {
        return id switch
        {
            SCENE_ID => CreateScenePane(),
            HIERARCHY_ID => CreateToolPane(HIERARCHY_ID, "Hierarchy", DockSide.Left, 280),
            INSPECTOR_ID => CreateToolPane(INSPECTOR_ID, "Inspector", DockSide.Right, 340),
            PROJECT_ID => CreateToolPane(PROJECT_ID, "Project", DockSide.Bottom, 240),
            CONSOLE_ID => CreateToolPane(CONSOLE_ID, "Console", DockSide.Bottom, 240),
            _ => null,
        };
    }

    public void EnsureBuiltInPaneContents()
    {
        var workspace = _dockLayout.Workspace;
        if (workspace == null)
        {
            return;
        }

        foreach (var pane in workspace.AllPanes())
        {
            if (IsBuiltInPane(pane.Id) && pane.Content == null && _views.TryGetValue(pane.Id, out var view))
            {
                pane.Content = view;
            }
        }
    }

    private DockPane CreateScenePane()
    {
        return new DockPane
        {
            Id = SCENE_ID,
            Title = "Scene",
            CanClose = false,
            CanFloat = false,
            CanAutoHide = false,
            Content = _views[SCENE_ID],
        };
    }

    private static DockNode BuildDefaultRoot(DockGroup documentGroup, DockPane hierarchyPane, DockPane inspectorPane, DockPane projectPane, DockPane consolePane)
    {
        var hierarchyGroup = new DockGroup(hierarchyPane) { Size = 25 };
        var documentArea = new DockDocumentArea { Root = documentGroup, Size = 75 };
        var topLeftAndCenter = new DockSplit(Orientation.Horizontal, hierarchyGroup, documentArea) { Size = 71 };
        var bottomGroup = new DockGroup(projectPane, consolePane) { Size = 29, ActivePane = projectPane };
        var leftAndCenterColumn = new DockSplit(Orientation.Vertical, topLeftAndCenter, bottomGroup) { Size = 73 };
        var inspectorGroup = new DockGroup(inspectorPane) { Size = 27 };
        return new DockSplit(Orientation.Horizontal, leftAndCenterColumn, inspectorGroup);
    }

    private static DockNode BuildTwoByThreeRoot(DockGroup documentGroup, DockPane hierarchyPane, DockPane inspectorPane, DockPane projectPane, DockPane consolePane)
    {
        var sceneArea = new DockDocumentArea { Root = documentGroup, Size = 52 };
        var hierarchyGroup = new DockGroup(hierarchyPane) { Size = 48 };
        var projectGroup = new DockGroup(projectPane) { Size = 52 };
        var middleCol = new DockSplit(Orientation.Vertical, hierarchyGroup, projectGroup) { Size = 23 };
        var inspectorGroup = new DockGroup(inspectorPane) { Size = 68 };
        var consoleGroup = new DockGroup(consolePane) { Size = 32 };
        var rightCol = new DockSplit(Orientation.Vertical, inspectorGroup, consoleGroup) { Size = 25 };
        var leftAndMid = new DockSplit(Orientation.Horizontal, sceneArea, middleCol) { Size = 75 };
        return new DockSplit(Orientation.Horizontal, leftAndMid, rightCol);
    }

    private static DockNode BuildWideRoot(DockGroup documentGroup, DockPane hierarchyPane, DockPane inspectorPane, DockPane projectPane, DockPane consolePane)
    {
        var sceneArea = new DockDocumentArea { Root = documentGroup, Size = 65 };
        var hierarchyGroup = new DockGroup(hierarchyPane) { Size = 24 };
        var bottomAssets = new DockGroup(projectPane, consolePane) { Size = 46, ActivePane = projectPane };
        var inspectorGroup = new DockGroup(inspectorPane) { Size = 30 };
        var bottomLeftMid = new DockSplit(Orientation.Horizontal, hierarchyGroup, bottomAssets) { Size = 70 };
        var bottomRow = new DockSplit(Orientation.Horizontal, bottomLeftMid, inspectorGroup) { Size = 35 };
        return new DockSplit(Orientation.Vertical, sceneArea, bottomRow);
    }

    private static DockNode BuildTallRoot(DockGroup documentGroup, DockPane hierarchyPane, DockPane inspectorPane, DockPane projectPane, DockPane consolePane)
    {
        var sceneArea = new DockDocumentArea { Root = documentGroup, Size = 56 };
        var hierarchyGroup = new DockGroup(hierarchyPane) { Size = 55 };
        var bottomTools = new DockGroup(projectPane, consolePane) { Size = 45, ActivePane = projectPane };
        var middleCol = new DockSplit(Orientation.Vertical, hierarchyGroup, bottomTools) { Size = 21 };
        var inspectorGroup = new DockGroup(inspectorPane) { Size = 23 };
        var leftAndMid = new DockSplit(Orientation.Horizontal, sceneArea, middleCol) { Size = 77 };
        return new DockSplit(Orientation.Horizontal, leftAndMid, inspectorGroup);
    }

    public bool IsDockableOpen(string id)
    {
        return _dockLayout.Workspace?.FindPane(id) != null;
    }

    public void ToggleDockable(string id)
    {
        var existing = _dockLayout.Workspace?.FindPane(id);
        if (existing != null)
        {
            if (existing.CanClose)
            {
                _dockLayout.Close(existing);
            }
            else
            {
                _dockLayout.Activate(existing);
            }

            return;
        }

        if (!_views.ContainsKey(id))
        {
            return;
        }

        var (side, preferredSize) = id switch
        {
            HIERARCHY_ID => (DockSide.Left, 280.0),
            INSPECTOR_ID => (DockSide.Right, 340.0),
            _ => (DockSide.Bottom, 240.0),
        };

        var pane = CreateToolPane(id, id, side, preferredSize);
        _dockLayout.Open(pane);
        _dockLayout.Activate(pane);
    }

    public void FocusDockable(string id)
    {
        var existing = _dockLayout.Workspace?.FindPane(id);
        if (existing == null)
        {
            ToggleDockable(id);
            existing = _dockLayout.Workspace?.FindPane(id);
        }

        if (existing != null)
        {
            _dockLayout.Activate(existing);
        }
    }

    /// <summary>
    /// Opens a new closable document tab in the central <see cref="DockDocumentArea"/> or focuses an existing tab with the same <paramref name="docId"/>.
    /// Automatically synchronizes the tab modified dot when <paramref name="content"/> implements <see cref="IAssetDocumentTab"/>.
    /// </summary>
    public void OpenOrFocusDocument(string docId, string title, Control content)
    {
        var existing = _dockLayout.Workspace?.FindPane(docId);
        if (existing != null)
        {
            _dockLayout.Activate(existing);
            return;
        }

        var pane = CreateDocumentPane(docId, title, content);
        _dockLayout.Open(pane);
        _dockLayout.Activate(pane);
    }

    /// <summary>
    /// Gets the currently active <see cref="IAssetDocumentTab"/> inside the central <see cref="DockDocumentArea"/>, if any.
    /// </summary>
    public IAssetDocumentTab? GetActiveAssetDocumentTab()
    {
        if (_dockLayout.ActivePane?.Content is IAssetDocumentTab activeTab)
        {
            return activeTab;
        }

        var workspace = _dockLayout.Workspace;
        if (workspace != null)
        {
            foreach (var pane in workspace.AllPanes())
            {
                if (pane.Group is { IsDocumentGroup: true } group && ReferenceEquals(group.ActivePane, pane) && pane.Content is IAssetDocumentTab groupTab)
                {
                    return groupTab;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Collects all currently open dirty <see cref="IAssetDocumentTab"/> documents across the docking layout.
    /// </summary>
    public List<IAssetDocumentTab> GetDirtyAssetDocumentTabs()
    {
        var dirty = new List<IAssetDocumentTab>();
        var workspace = _dockLayout.Workspace;
        if (workspace == null)
        {
            return dirty;
        }

        foreach (var pane in workspace.AllPanes())
        {
            if (pane.Content is IAssetDocumentTab tab && tab.IsDirty)
            {
                dirty.Add(tab);
            }
        }

        return dirty;
    }

    public T? FindDocumentControl<T>(string docId) where T : Control
    {
        return _dockLayout.Workspace?.FindPane(docId)?.Content as T;
    }

    public void CloseDocumentsForPaths(IReadOnlyList<string> deletedPaths)
    {
        var workspace = _dockLayout.Workspace;
        if (workspace == null || deletedPaths.Count == 0)
        {
            return;
        }

        var canonicalDeleted = new string[deletedPaths.Count];
        for (var i = 0; i < deletedPaths.Count; i++)
        {
            canonicalDeleted[i] = Path.GetFullPath(deletedPaths[i]).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        var toClose = new List<DockPane>();
        foreach (var pane in workspace.AllPanes())
        {
            if (!pane.CanClose || IsBuiltInPane(pane.Id) || pane.Content is not IAssetDocumentTab tab)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(tab.AssetPath))
            {
                continue;
            }

            var tabPath = Path.GetFullPath(tab.AssetPath);
            for (var i = 0; i < canonicalDeleted.Length; i++)
            {
                var del = canonicalDeleted[i];
                if (string.Equals(tabPath, del, StringComparison.OrdinalIgnoreCase)
                    || tabPath.StartsWith(del + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    toClose.Add(pane);
                    break;
                }
            }
        }

        for (var i = 0; i < toClose.Count; i++)
        {
            _dockLayout.Close(toClose[i]);
        }
    }

    /// <summary>
    /// Closes all closable asset document tabs (leaving the pinned <c>Scene</c> document intact).
    /// </summary>
    public void CloseAllAssetDocuments()
    {
        var workspace = _dockLayout.Workspace;
        if (workspace == null)
        {
            return;
        }

        var toClose = new List<DockPane>();
        foreach (var pane in workspace.AllPanes())
        {
            if (pane.CanClose && !IsBuiltInPane(pane.Id) && pane.PreferredSide == null)
            {
                toClose.Add(pane);
            }
        }

        for (var i = 0; i < toClose.Count; i++)
        {
            _dockLayout.Close(toClose[i]);
        }
    }

    private DockPane CreateToolPane(string id, string title, DockSide preferredSide, double preferredSize)
    {
        return new DockPane
        {
            Id = id,
            Title = title,
            CanClose = true,
            CanFloat = true,
            CanAutoHide = true,
            PreferredSide = preferredSide,
            PreferredSize = preferredSize,
            Content = _views[id],
        };
    }

    private DockPane CreateDocumentPane(string docId, string title, Control content)
    {
        var pane = new DockPane
        {
            Id = docId,
            Title = title,
            CanClose = true,
            CanFloat = true,
            CanAutoHide = false,
            Content = content,
        };

        if (content is IAssetDocumentTab assetTab)
        {
            void SyncTitle()
            {
                pane.Title = assetTab.DisplayTitle;
                pane.IsModified = assetTab.IsDirty;
            }

            SyncTitle();
            assetTab.DirtyStateChanged += SyncTitle;
            _dirtyUnsubscribers[pane] = () => assetTab.DirtyStateChanged -= SyncTitle;
        }

        return pane;
    }

    private void HandlePaneClosed(object? sender, DockPaneEventArgs e)
    {
        if (e.Pane == null)
        {
            return;
        }

        DetachPaneCallbacks(e.Pane);
        e.Pane.Content = null;
    }

    private void DetachPaneCallbacks(DockPane pane)
    {
        if (_dirtyUnsubscribers.Remove(pane, out var unsubscribe))
        {
            unsubscribe();
        }
    }

    private static bool IsBuiltInPane(string id)
    {
        return string.Equals(id, SCENE_ID, StringComparison.Ordinal) ||
               string.Equals(id, HIERARCHY_ID, StringComparison.Ordinal) ||
               string.Equals(id, INSPECTOR_ID, StringComparison.Ordinal) ||
               string.Equals(id, PROJECT_ID, StringComparison.Ordinal) ||
               string.Equals(id, CONSOLE_ID, StringComparison.Ordinal);
    }
}
