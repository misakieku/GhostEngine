using Ghost.Core.Animation;
using Ghost.Engine.Physics;
using Ghost.Entities;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Components;

/// <summary>
/// Declarative bipedal ground Foot IK component.
/// Raycasts beneath both feet via <see cref="PhysicsService"/>, smoothly drops the pelvis for uneven terrain,
/// solves analytical two-bone leg IK, and optionally aligns feet to slope normals.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct AnimFootIK : IComponentData
{
    public ulong leftThighBoneHash;
    public ulong leftKneeBoneHash;
    public ulong leftFootBoneHash;
    public ulong rightThighBoneHash;
    public ulong rightKneeBoneHash;
    public ulong rightFootBoneHash;
    public short leftThighBone;
    public short leftKneeBone;
    public short leftFootBone;
    public short rightThighBone;
    public short rightKneeBone;
    public short rightFootBone;

    public float3 kneePoleLocalDir;
    public float footHeightOffset;
    public float rayUpOffset;
    public float rayDownDistance;
    public float maxPelvisDrop;
    public float maxStepUp;
    public float smoothSpeed;
    public float weight;
    public uint layerMask;
    public byte alignFootRotation;

    public static AnimFootIK Create(string leftFootBoneName, string rightFootBoneName, float footHeightOffset = 0.0f, float maxPelvisDrop = 0.45f, float maxStepUp = 0.45f, float3? kneePoleLocalDir = null, float smoothSpeed = 14.0f, uint layerMask = 0u, bool alignFootRotation = true, float weight = 1.0f, float rayUpOffset = 0.65f, float rayDownDistance = 0.75f)
    {
        return new AnimFootIK
        {
            leftFootBoneHash = AnimationNameHash.Hash(leftFootBoneName),
            rightFootBoneHash = AnimationNameHash.Hash(rightFootBoneName),
            leftThighBone = -1,
            leftKneeBone = -1,
            leftFootBone = -1,
            rightThighBone = -1,
            rightKneeBone = -1,
            rightFootBone = -1,
            kneePoleLocalDir = kneePoleLocalDir ?? new float3(0.0f, 0.0f, -1.0f),
            footHeightOffset = footHeightOffset,
            rayUpOffset = rayUpOffset,
            rayDownDistance = rayDownDistance,
            maxPelvisDrop = maxPelvisDrop,
            maxStepUp = maxStepUp,
            smoothSpeed = smoothSpeed,
            weight = weight,
            layerMask = layerMask != 0u ? layerMask : PhysicsLayer.MaskOf(PhysicsLayer.Static),
            alignFootRotation = alignFootRotation ? (byte)1 : (byte)0,
        };
    }

    /// <summary>
    /// Creates Foot IK with explicit thigh, knee, and foot bone names per leg (safe for rigs containing thigh/calf twist bones).
    /// </summary>
    public static AnimFootIK CreateExplicit(string leftThighBoneName, string leftKneeBoneName, string leftFootBoneName, string rightThighBoneName, string rightKneeBoneName, string rightFootBoneName, float footHeightOffset = 0.0f, float maxPelvisDrop = 0.45f, float maxStepUp = 0.45f, float3? kneePoleLocalDir = null, float smoothSpeed = 14.0f, uint layerMask = 0u, bool alignFootRotation = true, float weight = 1.0f, float rayUpOffset = 0.65f, float rayDownDistance = 0.75f)
    {
        var ik = Create(leftFootBoneName, rightFootBoneName, footHeightOffset, maxPelvisDrop, maxStepUp, kneePoleLocalDir, smoothSpeed, layerMask, alignFootRotation, weight, rayUpOffset, rayDownDistance);
        ik.leftThighBoneHash = AnimationNameHash.Hash(leftThighBoneName);
        ik.leftKneeBoneHash = AnimationNameHash.Hash(leftKneeBoneName);
        ik.rightThighBoneHash = AnimationNameHash.Hash(rightThighBoneName);
        ik.rightKneeBoneHash = AnimationNameHash.Hash(rightKneeBoneName);
        return ik;
    }
}
