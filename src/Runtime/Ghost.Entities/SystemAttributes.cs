namespace Ghost.Entities;

/// <summary>
/// Forces the marked system to execute on the calling thread instead of a worker job when inside a parallel <see cref="SystemGroup"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, AllowMultiple = false)]
public sealed class MainThreadOnlyAttribute : Attribute
{
}

/// <summary>
/// Marks a system as a full scheduling barrier within its owning <see cref="SystemGroup"/>:
/// it waits for all preceding systems and all subsequent systems wait for it.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, AllowMultiple = false)]
public sealed class SyncPointAttribute : Attribute
{
}
