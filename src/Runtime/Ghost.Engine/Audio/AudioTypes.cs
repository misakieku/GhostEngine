using Ghost.Core;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Engine.Audio;

/// <summary>
/// Marker type for active playback voice handles (<see cref="Handle{AudioVoice}"/>).
/// </summary>
public readonly struct AudioVoice
{
}

/// <summary>
/// Marker type for baked audio clip asset references (<see cref="Handle{AudioClip}"/> and <see cref="AssetRef{AudioClip}"/>).
/// </summary>
public readonly struct AudioClip
{
}

public enum AudioSpatialMode : byte
{
    NonSpatial = 0,
    Spatial3D = 1,
}

public enum AudioRolloffMode : byte
{
    Inverse = 0,
    Linear = 1,
    LinearSquare = 2,
}

public enum AudioVoiceState : byte
{
    Invalid = 0,
    PendingLoad = 1,
    Playing = 2,
    Paused = 3,
    Stopped = 4,
}

/// <summary>
/// Three-band equalizer parameters applied to an <see cref="AudioBus"/>.
/// </summary>
public struct AudioBusEq
{
    public float lowGainDb;
    public float midGainDb;
    public float highGainDb;
    public float lowCrossoverHz;
    public float highCrossoverHz;

    public static AudioBusEq Flat => new()
    {
        lowGainDb = 0.0f,
        midGainDb = 0.0f,
        highGainDb = 0.0f,
        lowCrossoverHz = 400.0f,
        highCrossoverHz = 4000.0f,
    };

    public readonly bool IsFlat => MathF.Abs(lowGainDb) < 0.01f && MathF.Abs(midGainDb) < 0.01f && MathF.Abs(highGainDb) < 0.01f;
}

/// <summary>
/// Playback descriptor passed to <see cref="AudioService.Play(Handle{AudioClip}, in AudioPlayDesc)"/> and <see cref="AudioService.Play(AssetRef{AudioClip}, in AudioPlayDesc)"/>.
/// </summary>
public struct AudioPlayDesc
{
    public AudioBus bus;
    public AudioSpatialMode spatialMode;
    public AudioRolloffMode rolloffMode;
    public float volume;
    public float pitch;
    public float minDistance;
    public float maxDistance;
    public float fadeInSeconds;
    public float startTimeSeconds;
    public bool loop;
    public bool startPaused;
    public int priority;
    public float3 position;
    public float3 velocity;

    public static AudioPlayDesc Default => new()
    {
        bus = AudioBus.SFX,
        spatialMode = AudioSpatialMode.NonSpatial,
        rolloffMode = AudioRolloffMode.Inverse,
        volume = 1.0f,
        pitch = 1.0f,
        minDistance = 1.0f,
        maxDistance = 50.0f,
        fadeInSeconds = 0.0f,
        startTimeSeconds = 0.0f,
        loop = false,
        startPaused = false,
        priority = 128,
        position = float3.zero,
        velocity = float3.zero,
    };

    public static AudioPlayDesc Default3D(float3 position, float minDistance = 1.0f, float maxDistance = 50.0f, AudioBus bus = AudioBus.SFX) => new()
    {
        bus = bus,
        spatialMode = AudioSpatialMode.Spatial3D,
        rolloffMode = AudioRolloffMode.LinearSquare,
        volume = 1.0f,
        pitch = 1.0f,
        minDistance = minDistance,
        maxDistance = maxDistance,
        fadeInSeconds = 0.0f,
        startTimeSeconds = 0.0f,
        loop = false,
        startPaused = false,
        priority = 128,
        position = position,
        velocity = float3.zero,
    };
}
