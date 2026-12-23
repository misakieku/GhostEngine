using Ghost.Entities;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Components;

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct PhysicsVelocity : IComponentData
{
    public float3 linear;
    public float3 angular;
}
