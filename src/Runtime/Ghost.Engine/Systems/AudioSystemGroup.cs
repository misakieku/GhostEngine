using Ghost.Entities;

namespace Ghost.Engine.Systems;

/// <summary>
/// Sequential frame-phase group registered after <see cref="TransformSystemGroup"/> so
/// <see cref="Components.LocalToWorld"/> matrices are finalized before listener and source transforms update.
/// </summary>
public sealed class AudioSystemGroup : SystemGroup
{
    public AudioSystemGroup()
        : base(parallelize: false)
    {
        AddSystem<AudioCleanupSystem>();
        AddSystem<AudioSourceSystem>();
        AddSystem<AudioListenerSystem>();
        AddSystem<AudioUpdateSystem>();
    }
}
