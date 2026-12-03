using Avalonia.Controls;
using Dock.Model.Avalonia;
using Dock.Model.Avalonia.Controls;
using Dock.Model.Controls;
using Dock.Model.Core;
using Ghost.Studio.Documents;
using System;
using System.Collections.Generic;

namespace Ghost.Studio.Docking;

/// <summary>
/// Builds and manages the default 5-pane Unity-style docking layout for GhostStudio.
/// </summary>
public sealed class StudioDockFactory : Factory
{
    public const string SCENE_ID = "Scene";
    public const string HIERARCHY_ID = "Hierarchy";
    public const string INSPECTOR_ID = "Inspector";
    public const string PROJECT_ID = "Project";
    public const string CONSOLE_ID = "Console";

    private readonly Dictionary<string, Control> _views;
    private ToolDock? _hierarchyDock;
    private ToolDock? _inspectorDock;
    private ToolDock? _bottomDock;
    private DocumentDock? _documentDock;

    public DocumentDock? DocumentDock => _documentDock;

    public StudioDockFactory(Dictionary<string, Control> views)
    {
        _views = views;
    }

    public override IRootDock CreateLayout()
    {
        var sceneDocument = new Document
        {
            Id = SCENE_ID,
            Title = "Scene",
            CanClose = false,
            CanFloat = false,
            Content = _views[SCENE_ID],
        };

        var hierarchyTool = CreateTool(HIERARCHY_ID, "Hierarchy");
        var inspectorTool = CreateTool(INSPECTOR_ID, "Inspector");
        var projectTool = CreateTool(PROJECT_ID, "Project");
        var consoleTool = CreateTool(CONSOLE_ID, "Console");

        _hierarchyDock = new ToolDock
        {
            Id = "HierarchyDock",
            Proportion = 0.25,
            Alignment = Alignment.Left,
            VisibleDockables = CreateList<IDockable>(hierarchyTool),
            ActiveDockable = hierarchyTool,
            CanClose = false,
        };

        _documentDock = new DocumentDock
        {
            Id = "DocumentsDock",
            Proportion = 0.75,
            IsCollapsable = false,
            CanCreateDocument = false,
            VisibleDockables = CreateList<IDockable>(sceneDocument),
            ActiveDockable = sceneDocument,
        };

        var topLeftAndCenter = new ProportionalDock
        {
            Id = "TopLeftCenter",
            Orientation = Orientation.Horizontal,
            Proportion = 0.71,
            VisibleDockables = CreateList<IDockable>(
                _hierarchyDock,
                new ProportionalDockSplitter(),
                _documentDock),
        };

        _bottomDock = new ToolDock
        {
            Id = "BottomDock",
            Proportion = 0.29,
            Alignment = Alignment.Bottom,
            VisibleDockables = CreateList<IDockable>(projectTool, consoleTool),
            ActiveDockable = projectTool,
            CanClose = false,
        };

        var leftAndCenterColumn = new ProportionalDock
        {
            Id = "LeftAndCenterColumn",
            Orientation = Orientation.Vertical,
            Proportion = 0.73,
            VisibleDockables = CreateList<IDockable>(
                topLeftAndCenter,
                new ProportionalDockSplitter(),
                _bottomDock),
        };

        _inspectorDock = new ToolDock
        {
            Id = "InspectorDock",
            Proportion = 0.27,
            Alignment = Alignment.Right,
            VisibleDockables = CreateList<IDockable>(inspectorTool),
            ActiveDockable = inspectorTool,
            CanClose = false,
        };

        var mainLayout = new ProportionalDock
        {
            Id = "MainLayout",
            Orientation = Orientation.Horizontal,
            VisibleDockables = CreateList<IDockable>(
                leftAndCenterColumn,
                new ProportionalDockSplitter(),
                _inspectorDock),
        };

        var rootDock = CreateRootDock();
        rootDock.Id = "Root";
        rootDock.VisibleDockables = CreateList<IDockable>(mainLayout);
        rootDock.ActiveDockable = mainLayout;
        rootDock.DefaultDockable = mainLayout;

        InitLayout(rootDock);
        return rootDock;
    }

    public bool IsDockableOpen(IRootDock layout, string id)
    {
        return FindDockableRecursive(layout, id) != null;
    }

    public void ToggleDockable(IRootDock layout, string id)
    {
        var existing = FindDockableRecursive(layout, id);
        if (existing != null)
        {
            if (existing.CanClose)
            {
                CloseDockable(existing);
            }
            else if (existing.Owner is IDock ownerDock)
            {
                ownerDock.ActiveDockable = existing;
            }

            return;
        }

        if (!_views.ContainsKey(id))
        {
            return;
        }

        var tool = CreateTool(id, id);
        var targetDock = id switch
        {
            HIERARCHY_ID => _hierarchyDock,
            INSPECTOR_ID => _inspectorDock,
            _ => _bottomDock,
        };

        if (targetDock != null)
        {
            AddDockable(targetDock, tool);
            SetActiveDockable(tool);
        }
    }

    public void FocusDockable(IRootDock layout, string id)
    {
        var existing = FindDockableRecursive(layout, id);
        if (existing == null)
        {
            ToggleDockable(layout, id);
            existing = FindDockableRecursive(layout, id);
        }

        if (existing != null)
        {
            SetActiveDockable(existing);
            SetFocusedDockable(layout, existing);
        }
    }

    /// <summary>
    /// Opens a new closable document tab in the central <see cref="DocumentDock"/> or focuses an existing tab with the same <paramref name="docId"/>.
    /// Automatically synchronizes the tab title with a dirty asterisk (<c>*</c>) when <paramref name="content"/> implements <see cref="IAssetDocumentTab"/>.
    /// </summary>
    public void OpenOrFocusDocument(IRootDock layout, string docId, string title, Control content)
    {
        var existing = FindDockableRecursive(layout, docId);
        if (existing != null)
        {
            SetActiveDockable(existing);
            SetFocusedDockable(layout, existing);
            return;
        }

        if (_documentDock == null)
        {
            return;
        }

        var doc = new Document
        {
            Id = docId,
            Title = title,
            CanClose = true,
            CanFloat = true,
            Content = content,
        };

        if (content is IAssetDocumentTab assetTab)
        {
            void SyncTitle()
            {
                doc.Title = assetTab.IsDirty ? $"{assetTab.DisplayTitle} *" : assetTab.DisplayTitle;
            }

            SyncTitle();
            assetTab.DirtyStateChanged += SyncTitle;
        }

        AddDockable(_documentDock, doc);
        SetActiveDockable(doc);
        SetFocusedDockable(layout, doc);
    }

    /// <summary>
    /// Gets the currently active <see cref="IAssetDocumentTab"/> inside the central <see cref="DocumentDock"/>, if any.
    /// </summary>
    public IAssetDocumentTab? GetActiveAssetDocumentTab()
    {
        if (_documentDock?.ActiveDockable is Document activeDoc && activeDoc.Content is IAssetDocumentTab assetTab)
        {
            return assetTab;
        }

        return null;
    }

    /// <summary>
    /// Collects all currently open dirty <see cref="IAssetDocumentTab"/> documents across the docking layout.
    /// </summary>
    public List<IAssetDocumentTab> GetDirtyAssetDocumentTabs(IRootDock layout)
    {
        var dirty = new List<IAssetDocumentTab>();
        CollectAssetTabsRecursive(layout, dirty, onlyDirty: true);
        return dirty;
    }

    /// <summary>
    /// Closes all closable asset document tabs (leaving the pinned <c>Scene</c> document intact).
    /// </summary>
    public void CloseAllAssetDocuments(IRootDock layout)
    {
        var toClose = new List<IDockable>();
        CollectClosableDocumentsRecursive(layout, toClose);
        for (var i = 0; i < toClose.Count; i++)
        {
            CloseDockable(toClose[i]);
        }
    }

    private static void CollectAssetTabsRecursive(IDockable current, List<IAssetDocumentTab> results, bool onlyDirty)
    {
        if (current is Document doc && doc.Content is IAssetDocumentTab tab)
        {
            if (!onlyDirty || tab.IsDirty)
            {
                results.Add(tab);
            }
        }

        if (current is IDock dock && dock.VisibleDockables != null)
        {
            for (var i = 0; i < dock.VisibleDockables.Count; i++)
            {
                CollectAssetTabsRecursive(dock.VisibleDockables[i], results, onlyDirty);
            }
        }
    }

    private static void CollectClosableDocumentsRecursive(IDockable current, List<IDockable> results)
    {
        if (current is Document doc && doc.CanClose && !string.Equals(doc.Id, SCENE_ID, StringComparison.Ordinal))
        {
            results.Add(doc);
            return;
        }

        if (current is IDock dock && dock.VisibleDockables != null)
        {
            for (var i = 0; i < dock.VisibleDockables.Count; i++)
            {
                CollectClosableDocumentsRecursive(dock.VisibleDockables[i], results);
            }
        }
    }

    private Tool CreateTool(string id, string title)
    {
        return new Tool
        {
            Id = id,
            Title = title,
            CanClose = true,
            Content = _views[id],
        };
    }

    private static IDockable? FindDockableRecursive(IDockable current, string id)
    {
        if (string.Equals(current.Id, id, System.StringComparison.Ordinal))
        {
            return current;
        }

        if (current is IDock dock && dock.VisibleDockables != null)
        {
            for (var i = 0; i < dock.VisibleDockables.Count; i++)
            {
                var found = FindDockableRecursive(dock.VisibleDockables[i], id);
                if (found != null)
                {
                    return found;
                }
            }
        }

        return null;
    }
}
