using Avalonia.Controls;
using Ghost.Editor.Core.Sync;
using System.Reflection;

namespace Ghost.Studio.SDK;

/// <summary>
/// Host callback surface implemented by the inspector panel so <see cref="Editors.ComponentEditorContext"/>
/// can reuse default property rendering without depending on the <c>Ghost.Studio</c> executable assembly.
/// </summary>
public interface IInspectorControlHost
{
    void PopulateDefaultComponentBody(StackPanel body, ComponentNode component, IReadOnlyList<PropertyNode> matchingProperties);

    Control BuildPropertyRow(PropertyNode property);

    Control BuildPropertyEditorControl(PropertyNode property);

    Control BuildReadOnlyValueControl(Func<object?> getter);

    Control BuildTypedValueEditor(Type valueType, string fieldName, Func<object?> getter, Action<object?> applyLive, Action<object?, object?> commitChange, PropertyNode? cacheKey = null, MemberInfo? member = null);
}
