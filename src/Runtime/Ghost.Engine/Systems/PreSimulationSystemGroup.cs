using Ghost.Entities;

namespace Ghost.Engine.Systems;

/// <summary>
/// Frame-phase group executed before simulation for world streaming and unmanaged component cleanup.
/// </summary>
public sealed class PreSimulationSystemGroup : SystemGroup
{
    public PreSimulationSystemGroup()
    {
        AddSystem<SceneStreamingSystem>();
        AddSystem<RenderVolumeCleanupSystem>();
    }
}
