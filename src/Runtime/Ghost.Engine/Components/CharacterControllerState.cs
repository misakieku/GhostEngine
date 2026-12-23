using Ghost.Engine.Physics;
using Ghost.Entities;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Components;

[TransientComponent]
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct CharacterControllerState : IComponentData
{
    public GroundState groundState;
    public byte isSupported;
    public Entity groundEntity;
    public float3 groundNormal;
    public float3 groundVelocity;
    public float3 actualVelocity;

    public readonly bool IsSupported => isSupported != 0;
}
