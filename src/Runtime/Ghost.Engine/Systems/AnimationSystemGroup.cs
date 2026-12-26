using Ghost.Entities;

namespace Ghost.Engine.Systems;

/// <summary>
/// Evaluates skeletal animation poses, updates GPU bone palettes, and computes conservative dynamic bounds.
/// </summary>
public sealed class AnimationSystemGroup : SystemGroup
{
    public AnimationSystemGroup()
        : base(parallelize: false)
    {
        AddSystem<AnimationCleanupSystem>();
        AddSystem<AnimationBuildSystem>();
        AddSystem<AnimationEvaluateSystem>();
        AddSystem<AnimationPostSystem>();
    }
}
