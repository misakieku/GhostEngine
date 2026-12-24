using Avalonia.Controls;
using Ghost.Editor.Core.Sync;

namespace Ghost.Studio.SDK.Editors;

/// <summary>
/// Base class for custom inspector editors targeting a specific ECS component type.
/// Annotate subclasses with <see cref="CustomEditorAttribute"/> for automatic discovery by <see cref="ComponentEditorRegistry"/>.
/// Implementations should remain stateless because a single cached instance is shared across inspections.
/// </summary>
public abstract class ComponentEditor
{
    /// <summary>
    /// Builds the Avalonia control displayed inside the component's collapsible inspector body.
    /// </summary>
    public abstract Control BuildBody(ComponentEditorContext context);

    /// <summary>
    /// Optional summary text shown inline on the component header while collapsed.
    /// Return <c>null</c> to omit a header summary.
    /// </summary>
    public virtual string? FormatHeaderSummary(ComponentNode component) => null;
}
