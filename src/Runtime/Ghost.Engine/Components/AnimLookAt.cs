using Ghost.Core.Animation;
using Ghost.Entities;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Components;

/// <summary>
/// Declarative multi-bone LookAt / AimOffset component (up to 3 bones, e.g., Spine2 -> Neck -> Head).
/// Smoothly aims the chain toward <see cref="worldTarget"/> (or <see cref="targetEntity"/> if valid) with yaw/pitch clamping.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct AnimLookAt : IComponentData
{
    public Entity targetEntity;
    public float3 worldTarget;
    public float3 targetOffset;
    public float3 modelForwardAxis;

    public ulong bone0Hash;
    public ulong bone1Hash;
    public ulong bone2Hash;
    public float bone0Weight;
    public float bone1Weight;
    public float bone2Weight;
    public short bone0Index;
    public short bone1Index;
    public short bone2Index;
    private ushort _pad;

    public float maxYawRad;
    public float fadeOutYawRad;
    public float maxPitchRad;
    public float smoothSpeed;
    public float weight;

    public static AnimLookAt Create(string headBoneName, string? neckBoneName = null, string? spineBoneName = null, float3? modelForwardAxis = null, float maxYawDeg = 75.0f, float maxPitchDeg = 45.0f, float smoothSpeed = 10.0f, float weight = 1.0f, float fadeOutYawDeg = 135.0f)
    {
        var hasSpine = !string.IsNullOrEmpty(spineBoneName);
        var hasNeck = !string.IsNullOrEmpty(neckBoneName);

        ulong h0 = 0ul, h1 = 0ul, h2 = 0ul;
        float w0 = 0.0f, w1 = 0.0f, w2 = 0.0f;

        if (hasSpine && hasNeck)
        {
            h0 = AnimationNameHash.Hash(spineBoneName!);
            h1 = AnimationNameHash.Hash(neckBoneName!);
            h2 = AnimationNameHash.Hash(headBoneName);
            w0 = 0.20f;
            w1 = 0.30f;
            w2 = 0.50f;
        }
        else if (hasNeck)
        {
            h0 = AnimationNameHash.Hash(neckBoneName!);
            h1 = AnimationNameHash.Hash(headBoneName);
            w0 = 0.35f;
            w1 = 0.65f;
        }
        else
        {
            h0 = AnimationNameHash.Hash(headBoneName);
            w0 = 1.0f;
        }

        var clampedFadeYaw = MathF.Max(fadeOutYawDeg, maxYawDeg + 15.0f);

        return new AnimLookAt
        {
            targetEntity = Entity.Invalid,
            worldTarget = float3.zero,
            targetOffset = float3.zero,
            modelForwardAxis = modelForwardAxis ?? new float3(0.0f, 0.0f, -1.0f),
            bone0Hash = h0,
            bone1Hash = h1,
            bone2Hash = h2,
            bone0Weight = w0,
            bone1Weight = w1,
            bone2Weight = w2,
            bone0Index = -1,
            bone1Index = -1,
            bone2Index = -1,
            maxYawRad = math.radians(maxYawDeg),
            fadeOutYawRad = math.radians(clampedFadeYaw),
            maxPitchRad = math.radians(maxPitchDeg),
            smoothSpeed = smoothSpeed,
            weight = weight,
        };
    }
}
