using Ghost.Core.Animation;
using Ghost.Entities;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Components;

/// <summary>
/// Attaches an entity's <see cref="LocalTransform"/> to a named socket or bone on an animated <see cref="target"/> entity.
/// Updated every frame by <c>AnimationPostSystem</c> right before <c>TransformSystemGroup</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct BoneAttachment : IComponentData
{
    public Entity target;
    public ulong socketOrBoneNameHash;
    public float3 localPosition;
    public quaternion localRotation;
    public float3 localScale;
    public short cachedBoneIndex;
    private ushort _pad;

    public static BoneAttachment Create(Entity target, string socketOrBoneName, float3 localPosition = default, quaternion? localRotation = null, float3? localScale = null)
    {
        return new BoneAttachment
        {
            target = target,
            socketOrBoneNameHash = AnimationNameHash.Hash(socketOrBoneName),
            localPosition = localPosition,
            localRotation = localRotation ?? quaternion.identity,
            localScale = localScale ?? new float3(1.0f),
            cachedBoneIndex = -1,
        };
    }

    public static BoneAttachment Create(Entity target, ulong socketOrBoneNameHash, float3 localPosition = default, quaternion? localRotation = null, float3? localScale = null)
    {
        return new BoneAttachment
        {
            target = target,
            socketOrBoneNameHash = socketOrBoneNameHash,
            localPosition = localPosition,
            localRotation = localRotation ?? quaternion.identity,
            localScale = localScale ?? new float3(1.0f),
            cachedBoneIndex = -1,
        };
    }
}
