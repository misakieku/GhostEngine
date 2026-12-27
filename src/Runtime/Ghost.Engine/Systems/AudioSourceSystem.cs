using Ghost.Core;
using Ghost.Engine.Audio;
using Ghost.Engine.Components;
using Ghost.Entities;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Engine.Systems;

/// <summary>
/// Synchronizes <see cref="AudioSource"/> entities with <see cref="AudioService"/>, attaching transient
/// <see cref="AudioSourceRef"/> components, handling PlayOnAwake, clip swaps, and 3D transform/velocity updates.
/// </summary>
[UpdateAfter<AudioCleanupSystem>]
public sealed class AudioSourceSystem : SystemBase
{
    private const float POSITION_EPSILON_SQ = 1e-6f;

    private AudioService _audioService = null!;
    private Identifier<EntityQuery> _newSourcesQueryID;
    private Identifier<EntityQuery> _activeSourcesQueryID;

    protected override void OnInitialize(scoped in SystemAPI systemAPI)
    {
        _audioService = systemAPI.World.GetService<AudioService>();

        _newSourcesQueryID = QueryBuilder.New()
            .WithAll<AudioSource>()
            .WithAbsent<AudioSourceRef>()
            .Build(systemAPI.World);

        _activeSourcesQueryID = QueryBuilder.New()
            .WithAll<AudioSource, AudioSourceRef>()
            .Build(systemAPI.World);
    }

    protected override void OnUpdate(scoped in SystemUpdateAPI systemAPI)
    {
        var em = systemAPI.World.EntityManager;
        var dt = systemAPI.Time.DeltaTime;
        var isFirstRun = LastSystemVersion == uint.MaxValue - 1;

        InitializeNewSources(systemAPI);

        ref var activeQuery = ref systemAPI.World.ComponentManager.GetEntityQueryReference(_activeSourcesQueryID);
        foreach (var chunk in activeQuery.GetChunkIterator())
        {
            var sourceChanged = isFirstRun || chunk.HasChanged<AudioSource>(LastSystemVersion);
            var hasTransform = chunk.HasComponent<LocalToWorld>();
            var transformChanged = hasTransform && (isFirstRun || chunk.HasChanged<LocalToWorld>(LastSystemVersion));

            var sources = chunk.GetComponentData<AudioSource>();
            var refs = chunk.GetComponentDataRW<AudioSourceRef>();
            var transforms = hasTransform ? chunk.GetComponentData<LocalToWorld>() : default;

            for (var i = 0; i < chunk.EntityCount; i++)
            {
                ref readonly var src = ref sources[i];
                ref var state = ref refs[i];
                var worldPos = hasTransform ? transforms[i].matrix.c3.xyz : float3.zero;
                var velocity = float3.zero;

                if (hasTransform && state.hasLastPosition != 0 && dt > 1e-5f)
                {
                    velocity = (worldPos - state.lastPosition) / dt;
                }

                // Restart voice when the referenced clip changes.
                if (state.activeClip != src.clip)
                {
                    if (state.voice.IsValid)
                    {
                        _audioService.Stop(state.voice);
                        state.voice = Handle<AudioVoice>.Invalid;
                    }

                    state.activeClip = src.clip;
                    state.hasPlayedOnAwake = 0;
                }

                if (src.PlayOnAwake && state.hasPlayedOnAwake == 0 && src.clip.IsValid)
                {
                    var desc = new AudioPlayDesc
                    {
                        bus = src.bus,
                        spatialMode = src.spatialMode,
                        rolloffMode = src.rolloffMode,
                        volume = src.Mute ? 0.0f : src.volume,
                        pitch = src.pitch,
                        minDistance = src.minDistance,
                        maxDistance = src.maxDistance,
                        loop = src.Loop,
                        priority = src.priority,
                        position = worldPos,
                        velocity = velocity,
                    };

                    state.voice = _audioService.Play(src.clip, in desc);
                    state.hasPlayedOnAwake = 1;
                    state.lastPosition = worldPos;
                    state.hasLastPosition = hasTransform ? (byte)1 : (byte)0;
                    continue;
                }

                if (!state.voice.IsValid)
                {
                    continue;
                }

                if (!_audioService.IsPlaying(state.voice))
                {
                    state.voice = Handle<AudioVoice>.Invalid;
                    continue;
                }

                if (sourceChanged)
                {
                    _audioService.SetVolume(state.voice, src.Mute ? 0.0f : src.volume);
                    _audioService.SetPitch(state.voice, src.pitch);
                    _audioService.SetLooping(state.voice, src.Loop);
                }

                if (transformChanged && src.spatialMode == AudioSpatialMode.Spatial3D)
                {
                    var deltaSq = math.lengthsq(worldPos - state.lastPosition);
                    if (deltaSq > POSITION_EPSILON_SQ || state.hasLastPosition == 0)
                    {
                        _audioService.SetTransform(state.voice, worldPos, velocity);
                        state.lastPosition = worldPos;
                        state.hasLastPosition = 1;
                    }
                }
            }
        }
    }

    private void InitializeNewSources(scoped in SystemUpdateAPI systemAPI)
    {
        ref var newQuery = ref systemAPI.World.ComponentManager.GetEntityQueryReference(_newSourcesQueryID);

        foreach (var chunk in newQuery.GetChunkIterator())
        {
            var entities = chunk.GetEntities();
            var hasTransform = chunk.HasComponent<LocalToWorld>();
            var transforms = hasTransform ? chunk.GetComponentData<LocalToWorld>() : default;

            for (var i = 0; i < chunk.EntityCount; i++)
            {
                var pos = hasTransform ? transforms[i].matrix.c3.xyz : float3.zero;
                systemAPI.EntityCommandBuffer.AddComponent(entities[i], new AudioSourceRef
                {
                    voice = Handle<AudioVoice>.Invalid,
                    activeClip = Handle<AudioClip>.Invalid,
                    lastPosition = pos,
                    hasPlayedOnAwake = 0,
                    hasLastPosition = hasTransform ? (byte)1 : (byte)0,
                });
            }
        }
    }
}
