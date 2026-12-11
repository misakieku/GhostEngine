using Avalonia.Controls;

namespace Ghost.Studio.Drawer;

[AttributeUsage(AttributeTargets.Class)]
public class CustomPropertyDrawerAttribute : Attribute
{
    public Type TargetType { get; }
    public CustomPropertyDrawerAttribute(Type targetType)
    {
        TargetType = targetType;
    }
}

[AttributeUsage(AttributeTargets.Class)]
public class CustomPropertyDrawerAttribute<T> : CustomPropertyDrawerAttribute
{
    public CustomPropertyDrawerAttribute() : base(typeof(T))
    {
    }
}

public abstract class PropertyDrawer
{
    public abstract Control Draw(Func<object?> getter, Action<object?> applyLive, Action<object?, object?> commitChange, List<Action> liveRefreshers);
}