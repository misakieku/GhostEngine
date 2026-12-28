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
    private bool _hasRun;

    protected override void OnInitialize(scoped in SystemAPI systemAPI)
    {
        _audioService = systemAPI.World.GetService<AudioService>();

        _newSourcesQueryID = QueryBuilder.New()
            .WithAll<AudioSource>()
            .WithOptional<LocalToWorld>()
            .WithAbsent<AudioSourceRef>()
            .Build(systemAPI.World);

        _activeSourcesQueryID = QueryBuilder.New()
            .WithAll<AudioSource>()
            .WithAllRW<AudioSourceRef>()
            .WithOptional<LocalToWorld>()
            .Build(systemAPI.World);
    }

    protected override void OnUpdate(scoped in SystemUpdateAPI systemAPI)
    {
        var dt = systemAPI.Time.DeltaTime;
        var isFirstRun = !_hasRun;
        _hasRun = true;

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
                state.stopOnDestroy = src.StopOnDestroy ? (byte)1 : (byte)0;

                var worldPos = hasTransform ? transforms[i].matrix.c3.xyz : float3.zero;
                var prevPos = state.lastPosition;
                var hadPrevPos = state.hasLastPosition != 0;
                var velocity = float3.zero;

                if (hasTransform)
                {
                    if (hadPrevPos && dt > 1e-5f)
                    {
                        velocity = (worldPos - prevPos) / dt;
                    }

                    state.lastPosition = worldPos;
                    state.hasLastPosition = 1;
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
                    continue;
                }

                if (!state.voice.IsValid)
                {
                    continue;
                }

                var voiceState = _audioService.GetVoiceState(state.voice);
                if (voiceState is AudioVoiceState.Stopped or AudioVoiceState.Invalid)
                {
                    state.voice = Handle<AudioVoice>.Invalid;
                    continue;
                }

                if (sourceChanged)
                {
                    _audioService.SetVolume(state.voice, src.Mute ? 0.0f : src.volume);
                    _audioService.SetPitch(state.voice, src.pitch);
                    _audioService.SetLooping(state.voice, src.Loop);
                    _audioService.SetDistance(state.voice, src.minDistance, src.maxDistance);
                }

                if (transformChanged && src.spatialMode == AudioSpatialMode.Spatial3D)
                {
                    var deltaSq = math.lengthsq(worldPos - prevPos);
                    if (deltaSq > POSITION_EPSILON_SQ || !hadPrevPos)
                    {
                        _audioService.SetTransform(state.voice, worldPos, velocity);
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
            var sources = chunk.GetComponentData<AudioSource>();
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
                    stopOnDestroy = sources[i].StopOnDestroy ? (byte)1 : (byte)0,
                });
            }
        }
    }
}
