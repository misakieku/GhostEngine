using Ghost.Core;
using Ghost.Engine.Audio;
using Ghost.Entities;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Components;

/// <summary>
/// Transient runtime playback state tracked for an entity carrying <see cref="AudioSource"/>.
/// </summary>
[TransientComponent]
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct AudioSourceRef : IComponentData
{
    public Handle<AudioVoice> voice;
    public Handle<AudioClip> activeClip;
    public float3 lastPosition;
    public byte hasPlayedOnAwake;
    public byte hasLastPosition;
    public byte stopOnDestroy;
}
