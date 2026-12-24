using Avalonia.Controls;
using Ghost.Editor.Core.Sync;
using System.Reflection;

namespace Ghost.Studio.SDK.Editors;

/// <summary>
/// Context passed to a <see cref="ComponentEditor"/> when building a component's inspector body.
/// Provides access to the inspected entity/component, workspace services, live refresh registration,
/// and helpers for reusing default inspector rendering with Undo/Redo support.
/// </summary>
public sealed class ComponentEditorContext
{
    private readonly IInspectorControlHost _host;
    private readonly Action<Action> _addLiveRefresher;

    public EntityNode Entity { get; }
    public ComponentNode Component { get; }
    public IReadOnlyList<PropertyNode> MatchingProperties { get; }
    public string PropertyFilter { get; }
    public IEditorWorkspace? Workspace { get; }

    public ComponentEditorContext(EntityNode entity, ComponentNode component, IReadOnlyList<PropertyNode> matchingProperties, string propertyFilter, IEditorWorkspace? workspace, IInspectorControlHost host, Action<Action> addLiveRefresher)
    {
        Entity = entity;
        Component = component;
        MatchingProperties = matchingProperties;
        PropertyFilter = propertyFilter;
        Workspace = workspace;
        _host = host;
        _addLiveRefresher = addLiveRefresher;
    }

    /// <summary>
    /// Registers a callback invoked on each editor sync tick while this inspector view remains active.
    /// </summary>
    public void AddLiveRefresher(Action refresher)
    {
        _addLiveRefresher(refresher);
    }

    /// <summary>
    /// Builds the default inspector layout for <see cref="MatchingProperties"/>, preserving groups, spacing, and <c>ShowWhen</c> rules.
    /// </summary>
    public Control DrawDefaultInspector()
    {
        var stack = new StackPanel { Spacing = 6 };
        _host.PopulateDefaultComponentBody(stack, Component, MatchingProperties);
        return stack;
    }

    /// <summary>
    /// Builds a standard labeled property row for the specified property node.
    /// </summary>
    public Control DrawProperty(PropertyNode property)
    {
        return _host.BuildPropertyRow(property);
    }

    /// <summary>
    /// Finds a property by name on <see cref="Component"/> and builds a standard labeled row, or returns <c>null</c> if absent.
    /// </summary>
    public Control? DrawProperty(string propertyName)
    {
        var prop = Component.FindProperty(propertyName);
        return prop != null ? _host.BuildPropertyRow(prop) : null;
    }

    /// <summary>
    /// Builds the value editor control (without label) for the specified property node.
    /// </summary>
    public Control DrawPropertyControl(PropertyNode property)
    {
        return _host.BuildPropertyEditorControl(property);
    }

    /// <summary>
    /// Builds a read-only formatted value display bound to <paramref name="getter"/>.
    /// </summary>
    public Control DrawReadOnlyValue(Func<object?> getter)
    {
        return _host.BuildReadOnlyValueControl(getter);
    }

    /// <summary>
    /// Builds a typed editor control using the inspector's built-in widgets and registered custom property drawers.
    /// Pass <paramref name="member"/> to resolve inspector attributes such as <c>[Slider]</c>, <c>[Color]</c>, or <c>[Min]</c>/<c>[Max]</c>.
    /// </summary>
    public Control DrawTypedValueEditor(Type valueType, string fieldName, Func<object?> getter, Action<object?> applyLive, Action<object?, object?> commitChange, PropertyNode? cacheKey = null, MemberInfo? member = null)
    {
        return _host.BuildTypedValueEditor(valueType, fieldName, getter, applyLive, commitChange, cacheKey, member);
    }
}
