using Ghost.Engine.Components;
using Ghost.Entities;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Editor.Core.Gizmos;

/// <summary>
/// Strongly-typed base class for component gizmo drawers that eliminates boilerplate component lookups and bounds validation.
/// </summary>
public abstract class EntityGizmoDrawer<TComponent> : IEditorGizmoDrawer where TComponent : unmanaged, IComponentData
{
    public virtual string Category => GizmoCategories.CUSTOM;

    public Type? TargetComponentType => typeof(TComponent);

    public virtual int Priority => 0;

    public void DrawEntityGizmos(EntityManager em, Entity entity, bool isSelected, IGizmoCanvas canvas, in GizmoThemeColors tokens)
    {
        if (!em.HasComponent<TComponent>(entity))
        {
            return;
        }

        ref readonly var component = ref em.GetComponent<TComponent>(entity);
        ref readonly var localToWorld = ref em.GetComponent<LocalToWorld>(entity).matrix;
        DrawGizmo(em, entity, in component, in localToWorld, isSelected, canvas, in tokens);
    }

    protected abstract void DrawGizmo(EntityManager em, Entity entity, in TComponent component, in float4x4 localToWorld, bool isSelected, IGizmoCanvas canvas, in GizmoThemeColors tokens);
}
