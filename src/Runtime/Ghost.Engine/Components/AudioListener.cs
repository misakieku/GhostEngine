using Ghost.Entities;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Components;

/// <summary>
/// Marks an entity as an active 3D audio listener. When multiple active listeners exist, the highest <see cref="priority"/> wins.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct AudioListener : IComponentData
{
    public byte isActive;
    public int priority;

    public bool IsActive
    {
        readonly get => isActive != 0;
        set => isActive = value ? (byte)1 : (byte)0;
    }

    public static AudioListener Default => new()
    {
        isActive = 1,
        priority = 0,
    };
}
