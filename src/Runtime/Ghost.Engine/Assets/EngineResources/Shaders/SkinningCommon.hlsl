#ifndef GHOST_SKINNING_COMMON_HLSL
#define GHOST_SKINNING_COMMON_HLSL

#include "EngineResources/Shaders/Generated/SkinningConstants.hlsl"

void UnpackSkinWeights8(uint2 raw, out uint4 boneIndices, out float4 boneWeights)
{
    boneIndices = uint4(
        raw.x & 0xFFu,
        (raw.x >> 8u) & 0xFFu,
        (raw.x >> 16u) & 0xFFu,
        raw.x >> 24u);
    boneWeights = float4(
        float(raw.y & 0xFFu),
        float((raw.y >> 8u) & 0xFFu),
        float((raw.y >> 16u) & 0xFFu),
        float(raw.y >> 24u)) * (1.0f / 255.0f);
}

void UnpackSkinWeights16(uint3 raw, out uint4 boneIndices, out float4 boneWeights)
{
    boneIndices = uint4(
        raw.x & 0xFFFFu,
        raw.x >> 16u,
        raw.y & 0xFFFFu,
        raw.y >> 16u);
    boneWeights = float4(
        float(raw.z & 0xFFu),
        float((raw.z >> 8u) & 0xFFu),
        float((raw.z >> 16u) & 0xFFu),
        float(raw.z >> 24u)) * (1.0f / 255.0f);
}

float3x4 ComputeBlendedSkinMatrixFromBuffer(StructuredBuffer<float3x4> bonePalette, uint bonePaletteOffset, uint4 boneIndices, float4 boneWeights)
{
    float weightSum = boneWeights.x + boneWeights.y + boneWeights.z + boneWeights.w;
    if (weightSum <= 1e-5f)
    {
        return float3x4(
            1.0f, 0.0f, 0.0f, 0.0f,
            0.0f, 1.0f, 0.0f, 0.0f,
            0.0f, 0.0f, 1.0f, 0.0f);
    }

    float4 w = boneWeights * rcp(weightSum);
    float3x4 m = bonePalette[bonePaletteOffset + boneIndices.x] * w.x;
    if (w.y > 0.0f)
    {
        m += bonePalette[bonePaletteOffset + boneIndices.y] * w.y;
    }
    if (w.z > 0.0f)
    {
        m += bonePalette[bonePaletteOffset + boneIndices.z] * w.z;
    }
    if (w.w > 0.0f)
    {
        m += bonePalette[bonePaletteOffset + boneIndices.w] * w.w;
    }
    return m;
}

// Exact normal transformation via sign-preserving cofactor of the 3x3 skin matrix (handles non-uniform & mirrored bone scale)
float3 TransformSkinnedNormal(float3x4 skinMat, float3 normal)
{
    float3 r0 = skinMat[0].xyz;
    float3 r1 = skinMat[1].xyz;
    float3 r2 = skinMat[2].xyz;
    float3 c0 = cross(r1, r2);
    float3 c1 = cross(r2, r0);
    float3 c2 = cross(r0, r1);
    float det = dot(r0, c0);
    float signDet = (det < 0.0f) ? -1.0f : 1.0f;
    float3 transformed = float3(dot(c0, normal), dot(c1, normal), dot(c2, normal)) * signDet;
    float lenSq = dot(transformed, transformed);
    return (lenSq > 1e-12f) ? (transformed * rsqrt(lenSq)) : normal;
}

uint ExtractSkinnedBone(uint4 packedBones, uint index)
{
    uint word = packedBones[index >> 1u];
    return ((index & 1u) != 0u) ? (word >> 16u) : (word & 0xFFFFu);
}

// Computes exact conservative animated bounds axes in RWS using UE5-style Bone-Union AABB.
// - bone0 == SKINNED_BONE_INVALID: >8-bone overflow -> falls back to instance animated AABB (fallbackMin..fallbackMax).
// - bone1 == SKINNED_BONE_INVALID: rigid single-bone fast path -> exact oriented OBB in RWS (1 bone fetch, zero loop).
// - Otherwise: union of 2..8 transformed bind-pose boxes in model space, then transformed to RWS.
void ComputeSkinnedBoundsAxes(
    StructuredBuffer<float3x4> bonePalette,
    float3 localMin,
    float3 localMax,
    uint4 packedBones,
    uint bonePaletteOffset,
    float boundsInflation,
    float3 fallbackMin,
    float3 fallbackMax,
    float4x4 localToRWS,
    out float3 centerWorld,
    out float3 dXWorld,
    out float3 dYWorld,
    out float3 dZWorld)
{
    uint b0 = packedBones.x & 0xFFFFu;
    if (b0 == SKINNED_BONE_INVALID)
    {
        float3 fbCenter = 0.5f * (fallbackMin + fallbackMax);
        float3 fbExtent = 0.5f * (fallbackMax - fallbackMin);
        centerWorld = mul(localToRWS, float4(fbCenter, 1.0f)).xyz;
        dXWorld = localToRWS._m00_m10_m20 * fbExtent.x;
        dYWorld = localToRWS._m01_m11_m21 * fbExtent.y;
        dZWorld = localToRWS._m02_m12_m22 * fbExtent.z;
        return;
    }

    float3 boxCenter = 0.5f * (localMin + localMax);
    float3 boxExtent = 0.5f * (localMax - localMin);

    uint b1 = packedBones.x >> 16u;
    if (b1 == SKINNED_BONE_INVALID)
    {
        // Rigid single-bone fast path: build exact oriented WorldBox directly in RWS
        float3x4 bm = bonePalette[bonePaletteOffset + b0];
        float3 bc0 = float3(bm[0][0], bm[1][0], bm[2][0]);
        float3 bc1 = float3(bm[0][1], bm[1][1], bm[2][1]);
        float3 bc2 = float3(bm[0][2], bm[1][2], bm[2][2]);
        float3 animCenter = mul(bm, float4(boxCenter, 1.0f));
        float3 inflatedExtent = boxExtent + boundsInflation;
        float3x3 rws3 = (float3x3)localToRWS;

        centerWorld = mul(localToRWS, float4(animCenter, 1.0f)).xyz;
        dXWorld = mul(rws3, bc0 * inflatedExtent.x);
        dYWorld = mul(rws3, bc1 * inflatedExtent.y);
        dZWorld = mul(rws3, bc2 * inflatedExtent.z);
        return;
    }

    float3 boundsMin = float3(1e20f, 1e20f, 1e20f);
    float3 boundsMax = float3(-1e20f, -1e20f, -1e20f);

    [loop]
    for (uint i = 0u; i < SKINNED_MESHLET_MAX_BONES; ++i)
    {
        uint boneIdx = ExtractSkinnedBone(packedBones, i);
        if (boneIdx == SKINNED_BONE_INVALID)
        {
            break;
        }

        float3x4 bm = bonePalette[bonePaletteOffset + boneIdx];
        float3 c = mul(bm, float4(boxCenter, 1.0f));
        float3 bc0 = float3(bm[0][0], bm[1][0], bm[2][0]);
        float3 bc1 = float3(bm[0][1], bm[1][1], bm[2][1]);
        float3 bc2 = float3(bm[0][2], bm[1][2], bm[2][2]);
        float3 d = abs(bc0) * boxExtent.x + abs(bc1) * boxExtent.y + abs(bc2) * boxExtent.z;

        boundsMin = min(boundsMin, c - d);
        boundsMax = max(boundsMax, c + d);
    }

    boundsMin -= boundsInflation;
    boundsMax += boundsInflation;

    float3 unionCenter = 0.5f * (boundsMin + boundsMax);
    float3 unionExtent = 0.5f * (boundsMax - boundsMin);
    centerWorld = mul(localToRWS, float4(unionCenter, 1.0f)).xyz;
    dXWorld = localToRWS._m00_m10_m20 * unionExtent.x;
    dYWorld = localToRWS._m01_m11_m21 * unionExtent.y;
    dZWorld = localToRWS._m02_m12_m22 * unionExtent.z;
}

#endif // GHOST_SKINNING_COMMON_HLSL
