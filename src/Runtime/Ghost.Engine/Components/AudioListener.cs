using Ghost.Entities;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Components;

/// <summary>
/// Marks an entity as a 3D audio listener. Toggle via <see cref="EntityManager.SetEnabled{AudioListener}"/>.
/// When multiple enabled listeners exist, the highest <see cref="priority"/> wins.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct AudioListener : IEnableableComponent
{
    public int priority;

    public static AudioListener Default => new()
    {
        priority = 0,
    };
}
