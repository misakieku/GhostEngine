using Ghost.Entities;

namespace Ghost.Engine.Systems;

/// <summary>
/// Parallel frame-phase group executed after simulation for animation evaluation, transform propagation, and audio synchronization.
/// Dependencies are resolved automatically from component Read/Write access masks and explicit ordering attributes.
/// </summary>
public sealed class PostSimulationSystemGroup : SystemGroup;
