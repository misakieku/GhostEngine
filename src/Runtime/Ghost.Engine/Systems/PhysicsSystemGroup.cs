using Ghost.Entities;

namespace Ghost.Engine.Systems;

/// <summary>
/// Sequential frame-phase group executed before simulation for physics body lifecycle, stepping, and character updates.
/// Runs on the calling thread so all <see cref="Misaki.HighPerformance.Jobs.JobScheduler"/> workers stay free for Jolt's internal DAG jobs.
/// </summary>
public sealed class PhysicsSystemGroup : SystemGroup
{
    public PhysicsSystemGroup()
        : base(parallelize: false)
    {
        AddSystem<PhysicsCleanupSystem>();
        AddSystem<PhysicsBuildSystem>();
        AddSystem<PhysicsStepSystem>();
    }
}
