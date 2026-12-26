using Ghost.Entities;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Components;

/// <summary>
/// Transient per-frame local-space root motion displacement extracted from an animated entity's root bone.
/// Gameplay movement systems (e.g., character controller) consume this delta each frame.
/// </summary>
[TransientComponent]
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct RootMotionDelta : IComponentData
{
    public float3 deltaPosition;
    public quaternion deltaRotation;
    public byte valid;

    public static RootMotionDelta Identity => new()
    {
        deltaPosition = float3.zero,
        deltaRotation = quaternion.identity,
        valid = 0,
    };
}
