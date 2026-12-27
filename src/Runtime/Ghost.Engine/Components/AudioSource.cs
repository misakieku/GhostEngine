using Ghost.Core;
using Ghost.Engine.Audio;
using Ghost.Entities;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Components;

[Flags]
public enum AudioSourceFlags : byte
{
    None = 0,
    PlayOnAwake = 1 << 0,
    Loop = 1 << 1,
    Mute = 1 << 2,
    StopOnDestroy = 1 << 3,
}

/// <summary>
/// Authoring component that plays an <see cref="AudioClip"/> from an entity's <see cref="LocalToWorld"/> position.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct AudioSource : IComponentData
{
    public Handle<AudioClip> clip;
    public AudioBus bus;
    public AudioSpatialMode spatialMode;
    public AudioRolloffMode rolloffMode;
    public AudioSourceFlags flags;

    public float volume;
    public float pitch;
    public float minDistance;
    public float maxDistance;
    public int priority;

    public bool PlayOnAwake
    {
        readonly get => (flags & AudioSourceFlags.PlayOnAwake) != 0;
        set => flags = value ? flags | AudioSourceFlags.PlayOnAwake : flags & ~AudioSourceFlags.PlayOnAwake;
    }

    public bool Loop
    {
        readonly get => (flags & AudioSourceFlags.Loop) != 0;
        set => flags = value ? flags | AudioSourceFlags.Loop : flags & ~AudioSourceFlags.Loop;
    }

    public bool Mute
    {
        readonly get => (flags & AudioSourceFlags.Mute) != 0;
        set => flags = value ? flags | AudioSourceFlags.Mute : flags & ~AudioSourceFlags.Mute;
    }

    public bool StopOnDestroy
    {
        readonly get => (flags & AudioSourceFlags.StopOnDestroy) != 0;
        set => flags = value ? flags | AudioSourceFlags.StopOnDestroy : flags & ~AudioSourceFlags.StopOnDestroy;
    }

    public static AudioSource Default => new()
    {
        clip = Handle<AudioClip>.Invalid,
        bus = AudioBus.SFX,
        spatialMode = AudioSpatialMode.Spatial3D,
        rolloffMode = AudioRolloffMode.Inverse,
        flags = AudioSourceFlags.PlayOnAwake | AudioSourceFlags.StopOnDestroy,
        volume = 1.0f,
        pitch = 1.0f,
        minDistance = 1.0f,
        maxDistance = 50.0f,
        priority = 128,
    };
}
