using Ghost.Entities;

namespace Ghost.Editor.Core.Gizmos;

/// <summary>
/// Draws interactive viewport icons and 3D wireframes for entities in the Scene View.
/// Implementations are auto-discovered across loaded assemblies or registered explicitly on <see cref="EditorGizmoRegistry"/>.
/// </summary>
public interface IEditorGizmoDrawer
{
    string Category { get; }

    Type? TargetComponentType => null;

    int Priority => 0;

    void DrawEntityGizmos(EntityManager em, Entity entity, bool isSelected, IGizmoCanvas canvas, in GizmoThemeColors tokens);
}
