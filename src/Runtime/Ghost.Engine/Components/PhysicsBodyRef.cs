using Ghost.Entities;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Components;

/// <summary>
/// Runtime cleanup handle tying an entity to a physics body inside <see cref="Physics.PhysicsService"/>.
/// </summary>
[TransientComponent]
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct PhysicsBodyRef : ICleanupComponent
{
    public const uint INVALID_ID = uint.MaxValue;

    public uint bodyId;

    public readonly bool IsValid => bodyId != INVALID_ID;
}
