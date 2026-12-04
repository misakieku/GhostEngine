using Avalonia.Controls;
using Avalonia.Input;
using Ghost.Editor.Core.Menus;
using System.Collections;
using System.Collections.Generic;
using TKCode.Arc;

namespace Ghost.Studio.Services;

/// <summary>
/// Converts <see cref="EditorMenuRegistry"/> <see cref="MenuNode"/> trees into Avalonia <see cref="MenuItem"/> hierarchies.
/// </summary>
public static class StudioMenuBuilder
{
    public static void PopulateMenuItems(IList targetItems, IReadOnlyList<MenuNode> nodes)
    {
        for (var i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            if (node is MenuSeparatorNode)
            {
                targetItems.Add(new Separator());
            }
            else if (node is MenuSubMenuNode subMenu)
            {
                var menuItem = new MenuItem { Header = subMenu.Label };
                PopulateMenuItems(menuItem.Items, subMenu.Children);
                targetItems.Add(menuItem);
            }
            else if (node is MenuActionNode actionNode)
            {
                var menuItem = new MenuItem
                {
                    Header = actionNode.Label,
                    IsEnabled = actionNode.IsEnabled,
                };

                if (!string.IsNullOrWhiteSpace(actionNode.Shortcut))
                {
                    try
                    {
                        menuItem.InputGesture = KeyGesture.Parse(actionNode.Shortcut);
                    }
                    catch
                    {
                        menuItem.Header = $"{actionNode.Label} ({actionNode.Shortcut})";
                    }
                }

                var execute = actionNode.Execute;
                menuItem.Click += (_, _) => execute();
                targetItems.Add(menuItem);
            }
        }
    }

    public static void PopulateArcMenuEntries(ItemCollection targetItems, IReadOnlyList<MenuNode> nodes)
    {
        for (var i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            if (node is MenuSeparatorNode)
            {
                targetItems.Add(new MenuEntrySeparator());
            }
            else if (node is MenuSubMenuNode subMenu)
            {
                var entry = new TKCode.Arc.MenuEntry { Header = subMenu.Label };
                PopulateArcMenuEntries(entry.Items, subMenu.Children);
                targetItems.Add(entry);
            }
            else if (node is MenuActionNode actionNode)
            {
                var entry = new TKCode.Arc.MenuEntry
                {
                    Header = actionNode.Label,
                    IsEnabled = actionNode.IsEnabled,
                    InputGestureText = string.IsNullOrWhiteSpace(actionNode.Shortcut) ? null : actionNode.Shortcut,
                };

                var execute = actionNode.Execute;
                entry.Click += (_, _) => execute();
                targetItems.Add(entry);
            }
        }
    }

    public static MenuSurface BuildArcContextMenu(IReadOnlyList<MenuNode> nodes)
    {
        var surface = new MenuSurface
        {
            Variant = MenuSurfaceVariant.Context,
            ClosesOnViewportChange = true,
        };
        PopulateArcMenuEntries(surface.Items, nodes);
        return surface;
    }

    public static Avalonia.Controls.ContextMenu BuildContextMenu(IReadOnlyList<MenuNode> nodes)
    {
        var contextMenu = new Avalonia.Controls.ContextMenu();
        PopulateMenuItems(contextMenu.Items, nodes);
        return contextMenu;
    }
}
