using Ghost.Entities;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Components;

/// <summary>
/// Runtime cleanup handle tying an entity to a character controller inside <see cref="Physics.PhysicsService"/>.
/// </summary>
[TransientComponent]
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct PhysicsCharacterRef : ICleanupComponent
{
    public const uint INVALID_ID = uint.MaxValue;

    public uint characterId;

    public readonly bool IsValid => characterId != INVALID_ID;
}
