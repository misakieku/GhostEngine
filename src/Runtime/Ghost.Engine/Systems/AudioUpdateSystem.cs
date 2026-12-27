using Ghost.Engine.Audio;
using Ghost.Entities;

namespace Ghost.Engine.Systems;

/// <summary>
/// Advances <see cref="AudioService"/> once per frame: polls async opens, starts queued voices,
/// updates fade ramps, flushes deferred releases, ticks lazy clip cache retention, and calls FMOD update.
/// </summary>
[UpdateAfter<AudioListenerSystem>]
public sealed class AudioUpdateSystem : SystemBase
{
    private AudioService _audioService = null!;

    protected override void OnInitialize(scoped in SystemAPI systemAPI)
    {
        _audioService = systemAPI.World.GetService<AudioService>();
    }

    protected override void OnUpdate(scoped in SystemUpdateAPI systemAPI)
    {
        _audioService.Update(systemAPI.Time.DeltaTime);
    }
}
