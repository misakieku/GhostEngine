namespace Ghost.Editor.Core.Sync;

/// <summary>
/// Evaluates structural or stateful hierarchy row overrides (such as scenes or prefab instances) before component lookup.
/// Implementations are auto-discovered across loaded assemblies or registered explicitly via <see cref="HierarchyVisualRegistry"/>.
/// </summary>
public interface IHierarchyVisualRule
{
    int Priority { get; }

    bool TryResolve(HierarchyNode node, in HierarchyThemeColors theme, out HierarchyVisualDescriptor descriptor);
}
