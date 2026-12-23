using Ghost.Entities;

namespace Ghost.Engine.Systems;

/// <summary>
/// Frame-phase group executed after simulation to propagate <see cref="Components.LocalTransform"/> hierarchies into <see cref="Components.LocalToWorld"/>.
/// </summary>
public sealed class TransformSystemGroup : SystemGroup
{
    public TransformSystemGroup()
        : this(false)
    {
    }

    public TransformSystemGroup(bool includeStatic)
    {
        AddSystem(new TransformSystem(includeStatic));
    }
}
