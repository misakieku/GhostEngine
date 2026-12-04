namespace Ghost.Core;

/// <summary>
/// Base class for attributes that customize how a field or property is drawn in the inspector.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, Inherited = true)]
public abstract class DrawerAttribute : Attribute
{
}
