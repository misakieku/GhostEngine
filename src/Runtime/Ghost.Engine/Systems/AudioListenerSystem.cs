using Ghost.Core;
using Ghost.Engine.Audio;
using Ghost.Engine.Components;
using Ghost.Entities;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Engine.Systems;

/// <summary>
/// Selects the highest-priority active <see cref="AudioListener"/> and updates the FMOD 3D listener transform.
/// </summary>
[UpdateAfter<AudioSourceSystem>]
public sealed class AudioListenerSystem : SystemBase
{
    private AudioService _audioService = null!;
    private Identifier<EntityQuery> _listenerQueryID;
    private float3 _lastPosition;
    private byte _hasLastPosition;

    protected override void OnInitialize(scoped in SystemAPI systemAPI)
    {
        _audioService = systemAPI.World.GetService<AudioService>();

        _listenerQueryID = QueryBuilder.New()
            .WithAll<AudioListener, LocalToWorld>()
            .Build(systemAPI.World);
    }

    protected override void OnUpdate(scoped in SystemUpdateAPI systemAPI)
    {
        ref var query = ref systemAPI.World.ComponentManager.GetEntityQueryReference(_listenerQueryID);
        var bestPriority = int.MinValue;
        var found = false;
        var bestMatrix = float4x4.identity;

        foreach (var chunk in query.GetChunkIterator())
        {
            var listeners = chunk.GetComponentData<AudioListener>();
            var transforms = chunk.GetComponentData<LocalToWorld>();

            for (var i = 0; i < chunk.EntityCount; i++)
            {
                if (!chunk.IsComponentEnabled<AudioListener>(i))
                {
                    continue;
                }

                if (!found || listeners[i].priority > bestPriority)
                {
                    found = true;
                    bestPriority = listeners[i].priority;
                    bestMatrix = transforms[i].matrix;
                }
            }
        }

        if (!found)
        {
            _hasLastPosition = 0;
            return;
        }

        var pos = bestMatrix.c3.xyz;
        var forward = math.normalizesafe(bestMatrix.c2.xyz, new float3(0.0f, 0.0f, 1.0f));
        var up = math.normalizesafe(bestMatrix.c1.xyz, new float3(0.0f, 1.0f, 0.0f));
        var velocity = float3.zero;
        var dt = systemAPI.Time.DeltaTime;

        if (_hasLastPosition != 0 && dt > 1e-5f)
        {
            velocity = (pos - _lastPosition) / dt;
        }

        _lastPosition = pos;
        _hasLastPosition = 1;
        _audioService.SetListenerTransform(pos, forward, up, velocity);
    }
}
