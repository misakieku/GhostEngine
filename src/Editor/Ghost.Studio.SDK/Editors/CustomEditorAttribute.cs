namespace Ghost.Studio.SDK.Editors;

/// <summary>
/// Marks a <see cref="ComponentEditor"/> subclass as targeting a specific ECS component type
/// so <see cref="ComponentEditorRegistry"/> can discover it automatically across assemblies.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public class CustomEditorAttribute : Attribute
{
    public Type TargetType { get; }
    public int Priority { get; }

    public CustomEditorAttribute(Type targetType, int priority = 0)
    {
        TargetType = targetType ?? throw new ArgumentNullException(nameof(targetType));
        Priority = priority;
    }
}

/// <summary>
/// Generic variant of <see cref="CustomEditorAttribute"/> targeting <typeparamref name="T"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class CustomEditorAttribute<T> : CustomEditorAttribute
{
    public CustomEditorAttribute(int priority = 0) : base(typeof(T), priority)
    {
    }
}
