namespace Ghost.Editor.Core.Gizmos;

/// <summary>
/// Marks an editor gizmo drawer class as targeting a specific component type so <see cref="EditorGizmoRegistry"/>
/// can discover it automatically across assemblies and dispatch it only on entities containing that component.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class CustomGizmoAttribute : Attribute
{
    public Type TargetType { get; }
    public string Category { get; }
    public int Priority { get; }

    public CustomGizmoAttribute(Type targetType, string category = "Custom", int priority = 0)
    {
        TargetType = targetType;
        Category = string.IsNullOrWhiteSpace(category) ? "Custom" : category;
        Priority = priority;
    }
}
