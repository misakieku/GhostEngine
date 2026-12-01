namespace Ghost.Editor.Core.Sync;

/// <summary>
/// Supplies Hierarchy icon and row color metadata for a specific ECS component type in O(1) dictionary dispatch.
/// Implementations are auto-discovered across loaded assemblies or registered explicitly via <see cref="HierarchyVisualRegistry"/>.
/// </summary>
public interface IComponentHierarchyVisualProvider
{
    Type ComponentType { get; }

    int Priority { get; }

    HierarchyVisualDescriptor Resolve(EntityNode entity, ComponentNode component, in HierarchyThemeColors theme);
}
