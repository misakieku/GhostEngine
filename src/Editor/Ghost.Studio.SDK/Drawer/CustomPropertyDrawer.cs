using Avalonia.Controls;

namespace Ghost.Studio.SDK.Drawer;

/// <summary>
/// Marks a <see cref="PropertyDrawer"/> subclass as customizing how a specific field or value type is drawn in the inspector.
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public class CustomPropertyDrawerAttribute : Attribute
{
    public Type TargetType { get; }

    public CustomPropertyDrawerAttribute(Type targetType)
    {
        TargetType = targetType;
    }
}

/// <summary>
/// Generic variant of <see cref="CustomPropertyDrawerAttribute"/> targeting <typeparamref name="T"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public class CustomPropertyDrawerAttribute<T> : CustomPropertyDrawerAttribute
{
    public CustomPropertyDrawerAttribute() : base(typeof(T))
    {
    }
}

/// <summary>
/// Base class for custom field/type property drawers rendered inside the inspector.
/// </summary>
public abstract class PropertyDrawer
{
    public abstract Control Draw(Func<object?> getter, Action<object?> applyLive, Action<object?, object?> commitChange, List<Action> liveRefreshers);
}
