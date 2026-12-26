using Ghost.Entities;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Components;

/// <summary>
/// Links a skinned <see cref="MeshInstance"/> entity to the entity owning its <see cref="Animator"/> and <see cref="AnimatorRef"/>.
/// Allows multi-mesh characters to share a single bone evaluation and GPU bone palette.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct SkinnedMesh : IComponentData
{
    public Entity animatorEntity;
}
