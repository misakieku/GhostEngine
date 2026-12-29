#ifndef GHOST_CULL_COMMON_HLSL
#define GHOST_CULL_COMMON_HLSL

#include "EngineResources/Shaders/Common.hlsl"

struct FrustumTestResult
{
    bool isVisible;
    bool intersectsNearPlane;
    
    static FrustumTestResult Create(bool visible, bool nearIntersect)
    {
        FrustumTestResult r;
        r.isVisible = visible;
        r.intersectsNearPlane = nearIntersect;
        return r;
    }
};

struct MeshletCandidateRecord
{
    uint instanceIndex;
    uint meshletIndex;
    uint pad;
};

struct UnbinnedMeshletEntry
{
    uint instanceIndex;
    uint meshletIndex;
    uint variantIndex;
};

struct VisibleMeshletEntry
{
    uint instanceIndex;
    uint meshletIndex;
};

#define MAX_CULL_VARIANTS 1024u
#define OFFSET_PASS1_VISIBLE_COUNT 0u
#define OFFSET_PASS1_OCCLUDED_COUNT 4u
#define OFFSET_PASS2_VISIBLE_COUNT 8u
#define OFFSET_PASS1_VARIANT_COUNTS 16u
#define OFFSET_PASS2_VARIANT_COUNTS (16u + MAX_CULL_VARIANTS * 4u)
#define CULL_COUNTER_BUFFER_BYTE_SIZE (16u + MAX_CULL_VARIANTS * 8u)

#define INDIRECT_OFFSET_PASS1_VARIANTS 0u
#define INDIRECT_OFFSET_PASS2_VARIANTS (MAX_CULL_VARIANTS * 16u)
#define INDIRECT_OFFSET_PASS2_CULL (MAX_CULL_VARIANTS * 32u)
#define CULL_INDIRECT_ARGS_BYTE_SIZE (MAX_CULL_VARIANTS * 32u + 16u)

struct BBoxFrustumResult
{
    bool isVisible;
    bool clipValid;
    float4 clipMin;
    float4 clipMax;
};

// Transforms an AABB by a 4x4 matrix, returning the tight world AABB
void TransformAABB(float3 minPt, float3 maxPt, float4x4 mat, out float3 outMin, out float3 outMax)
{
    float3 center = (minPt + maxPt) * 0.5f;
    float3 extents = (maxPt - minPt) * 0.5f;

    float3 worldCenter = mul(mat, float4(center, 1.0f)).xyz;
    // GhostEngine uses column-major matrices (mul(mat, v)); columns are the coordinate frame axes.
    float3 worldExtents = abs(mat._m00_m10_m20) * extents.x +
                          abs(mat._m01_m11_m21) * extents.y +
                          abs(mat._m02_m12_m22) * extents.z;

    outMin = worldCenter - worldExtents;
    outMax = worldCenter + worldExtents;
}

#define CULL_EPSILON 1.2e-07f
#define DEPTH_EPSILON (2.0 / float(1 << 24))

float4 BuildAabbCorner(float3 bboxMin, float3 bboxMax, uint cornerIndex)
{
    bool3 useMax = bool3((cornerIndex & 1u) != 0u, (cornerIndex & 2u) != 0u, (cornerIndex & 4u) != 0u);
    float3 selector = float3(
        useMax.x ? 1.0f : 0.0f,
        useMax.y ? 1.0f : 0.0f,
        useMax.z ? 1.0f : 0.0f);
    return float4(lerp(bboxMin, bboxMax, selector), 1.0f);
}

float4 ProjectToClip(float4 homogeneousPos, out bool validClip)
{
    validClip = (homogeneousPos.w >= CULL_EPSILON);
    return float4(homogeneousPos.xyz * rcp(homogeneousPos.w), homogeneousPos.w);
}

uint ComputeHomogeneousClipMask(float4 homogeneousPos)
{
    uint mask = 0;
    mask |= (homogeneousPos.x < -homogeneousPos.w) ? 1u : 0u;
    mask |= (homogeneousPos.x >  homogeneousPos.w) ? 2u : 0u;
    mask |= (homogeneousPos.y < -homogeneousPos.w) ? 4u : 0u;
    mask |= (homogeneousPos.y >  homogeneousPos.w) ? 8u : 0u;
    // In reversed-Z: 0 <= z <= w (near=1.0, far=0.0)
    mask |= (homogeneousPos.z < 0.0f) ? 16u : 0u;
    mask |= (homogeneousPos.z > homogeneousPos.w) ? 32u : 0u;
    mask |= (homogeneousPos.w <= 0.0f) ? 64u : 0u;
    return mask;
}

bool IsTriangleOutsideFrustum(float4 h0, float4 h1, float4 h2)
{
    uint cullBits =
        ComputeHomogeneousClipMask(h0) &
        ComputeHomogeneousClipMask(h1) &
        ComputeHomogeneousClipMask(h2);
    return cullBits != 0;
}

bool IsTriangleFrontFacing(float4 h0, float4 h1, float4 h2, float subpixelThreshold = 0.0f)
{
#if false
    if (min(h0.w, min(h1.w, h2.w)) <= 0.0f)
    {
        return true;
    }

    float2 e0 = h1.xy * h0.w - h0.xy * h1.w;
    float2 e1 = h2.xy * h0.w - h0.xy * h2.w;

    float crossProduct = e1.x * e0.y - e1.y * e0.x;

    return crossProduct > subpixelThreshold;
#else
    return determinant(float3x3(h0.xyw, h1.xyw, h2.xyw)) < 0.0f;
#endif
}

#define ACCUMULATE_CLIP_CORNER(P, minXY, maxXY, minZ, maxZ) \
{ \
    float rcpW = rcp((P).w); \
    minXY = min(minXY, (P).xy * rcpW); \
    maxXY = max(maxXY, (P).xy * rcpW); \
    minZ  = min(minZ,  (P).z  * rcpW); \
    maxZ  = max(maxZ,  (P).z  * rcpW); \
}

struct WorldBox
{
    float3 centerWorld;
    float3 dXWorld;
    float3 dYWorld;
    float3 dZWorld;
};

WorldBox ComputeWorldBox(float3 bboxMin, float3 bboxMax, float4x4 worldMatrix)
{
    WorldBox box;
    float3 boxCenter = 0.5f * (bboxMin + bboxMax);
    float3 boxExtent = 0.5f * (bboxMax - bboxMin);
    box.centerWorld = mul(worldMatrix, float4(boxCenter, 1.0f)).xyz;
    box.dXWorld = worldMatrix._m00_m10_m20 * boxExtent.x;
    box.dYWorld = worldMatrix._m01_m11_m21 * boxExtent.y;
    box.dZWorld = worldMatrix._m02_m12_m22 * boxExtent.z;
    return box;
}

void WorldBoxToAABB(WorldBox box, out float3 worldMin, out float3 worldMax)
{
    float3 extents = abs(box.dXWorld) + abs(box.dYWorld) + abs(box.dZWorld);
    worldMin = box.centerWorld - extents;
    worldMax = box.centerWorld + extents;
}

float WorldBoxRadius(WorldBox box)
{
    return sqrt(dot(box.dXWorld, box.dXWorld) + dot(box.dYWorld, box.dYWorld) + dot(box.dZWorld, box.dZWorld));
}

#if defined(GHOST_SKINNING_COMMON_HLSL) && defined(GHOST_PROPERTIES_HLSL)
WorldBox ComputeSkinnedWorldBox(
    float3 localMin,
    float3 localMax,
    uint4 packedBones,
    uint bonePaletteOffset,
    float boundsInflation,
    float3 fallbackMin,
    float3 fallbackMax,
    float4x4 localToRWS)
{
    StructuredBuffer<float3x4> bonePalette = GET_BUFFER(g_FrameData.bonePaletteBuffer);
    WorldBox box;
    ComputeSkinnedBoundsAxes(bonePalette, localMin, localMax, packedBones, bonePaletteOffset, boundsInflation, fallbackMin, fallbackMax, localToRWS, box.centerWorld, box.dXWorld, box.dYWorld, box.dZWorld);
    return box;
}
#endif

template<bool usePreVP, bool computeClipBounds>
BBoxFrustumResult BBoxIntersectFrustumFromWorld(WorldBox box)
{
    BBoxFrustumResult result = (BBoxFrustumResult)0;

    // Transform to clip space using constant buffer view-projection
    float4 cClip, dX, dY, dZ;
    if (usePreVP)
    {
        cClip = mul(g_ViewData.preVPMatrix, float4(box.centerWorld, 1.0f));
        dX = mul(g_ViewData.preVPMatrix, float4(box.dXWorld, 0.0f));
        dY = mul(g_ViewData.preVPMatrix, float4(box.dYWorld, 0.0f));
        dZ = mul(g_ViewData.preVPMatrix, float4(box.dZWorld, 0.0f));
    }
    else
    {
        cClip = mul(g_ViewData.viewProjectionMatrix, float4(box.centerWorld, 1.0f));
        dX = mul(g_ViewData.viewProjectionMatrix, float4(box.dXWorld, 0.0f));
        dY = mul(g_ViewData.viewProjectionMatrix, float4(box.dYWorld, 0.0f));
        dZ = mul(g_ViewData.viewProjectionMatrix, float4(box.dZWorld, 0.0f));
    }

    // Frustum culling (6 homogeneous clip-space plane tests in reversed-Z)
    // Left: x + w >= 0
    float rLeft = abs(dX.x + dX.w) + abs(dY.x + dY.w) + abs(dZ.x + dZ.w);
    if ((cClip.x + cClip.w) + rLeft < 0.0f)
        return result;

    // Right: w - x >= 0
    float rRight = abs(dX.w - dX.x) + abs(dY.w - dY.x) + abs(dZ.w - dZ.x);
    if ((cClip.w - cClip.x) + rRight < 0.0f)
        return result;

    // Bottom: y + w >= 0
    float rBottom = abs(dX.y + dX.w) + abs(dY.y + dY.w) + abs(dZ.y + dZ.w);
    if ((cClip.y + cClip.w) + rBottom < 0.0f)
        return result;

    // Top: w - y >= 0
    float rTop = abs(dX.w - dX.y) + abs(dY.w - dY.y) + abs(dZ.w - dZ.y);
    if ((cClip.w - cClip.y) + rTop < 0.0f)
        return result;

    // Far plane (Reversed-Z: z >= 0)
    float rFar = abs(dX.z) + abs(dY.z) + abs(dZ.z);
    if (cClip.z + rFar < 0.0f)
        return result;

    // Near plane (Reversed-Z: w - z >= 0)
    float rNear = abs(dX.w - dX.z) + abs(dY.w - dY.z) + abs(dZ.w - dZ.z);
    if ((cClip.w - cClip.z) + rNear < 0.0f)
        return result;

    result.isVisible = true;
    if (!computeClipBounds)
    {
        return result;
    }

    // Near plane crossing test (cannot project 2D NDC if any corner is behind eye or penetrates near plane)
    float minW = cClip.w - (abs(dX.w) + abs(dY.w) + abs(dZ.w));
    float minNear = (cClip.w - cClip.z) - rNear;
    if (minW <= CULL_EPSILON || minNear < 0.0f)
    {
        result.clipValid = false;
        return result;
    }

    // Project 8 corners to 2D NDC clip bounds and depth
    result.clipValid = true;
    float2 minXY = float2(1e9f, 1e9f);
    float2 maxXY = float2(-1e9f, -1e9f);
    float minZVal = 1e9f;
    float maxZVal = -1e9f;

    // -Z plane
    float4 pZ0 = cClip - dZ;
    float4 pZ0_Y0 = pZ0 - dY;
    ACCUMULATE_CLIP_CORNER(pZ0_Y0 - dX, minXY, maxXY, minZVal, maxZVal);
    ACCUMULATE_CLIP_CORNER(pZ0_Y0 + dX, minXY, maxXY, minZVal, maxZVal);

    float4 pZ0_Y1 = pZ0 + dY;
    ACCUMULATE_CLIP_CORNER(pZ0_Y1 - dX, minXY, maxXY, minZVal, maxZVal);
    ACCUMULATE_CLIP_CORNER(pZ0_Y1 + dX, minXY, maxXY, minZVal, maxZVal);

    // +Z plane
    float4 pZ1 = cClip + dZ;
    float4 pZ1_Y0 = pZ1 - dY;
    ACCUMULATE_CLIP_CORNER(pZ1_Y0 - dX, minXY, maxXY, minZVal, maxZVal);
    ACCUMULATE_CLIP_CORNER(pZ1_Y0 + dX, minXY, maxXY, minZVal, maxZVal);

    float4 pZ1_Y1 = pZ1 + dY;
    ACCUMULATE_CLIP_CORNER(pZ1_Y1 - dX, minXY, maxXY, minZVal, maxZVal);
    ACCUMULATE_CLIP_CORNER(pZ1_Y1 + dX, minXY, maxXY, minZVal, maxZVal);

    // In reversed-Z, minZVal is furthest depth (clipMin.z) and maxZVal is nearest depth (clipMax.z)
    result.clipMin = float4(clamp(minXY, float2(-1.0f, -1.0f), float2(1.0f, 1.0f)), minZVal, 0.0f);
    result.clipMax = float4(clamp(maxXY, float2(-1.0f, -1.0f), float2(1.0f, 1.0f)), maxZVal, 0.0f);

    return result;
}

template<bool usePreVP>
BBoxFrustumResult BBoxIntersectFrustum(float3 bboxMin, float3 bboxMax, float4x4 worldMatrix)
{
    WorldBox box = ComputeWorldBox(bboxMin, bboxMax, worldMatrix);
    return BBoxIntersectFrustumFromWorld<usePreVP, true>(box);
}

#undef ACCUMULATE_CLIP_CORNER

bool SphereIntersectFrustum(float3 center, float radius, float4 planes[6])
{
    [unroll]
    for (uint i = 0u; i < 6u; ++i)
    {
        float distance = dot(planes[i].xyz, center) + planes[i].w;
        if (distance < -radius)
        {
            return false;
        }
    }
    
    return true;
}

bool AABBIntersectFrustum(float3 minPt, float3 maxPt, float4 planes[6])
{
    float3 center = (minPt + maxPt) * 0.5f;
    float3 extents = (maxPt - minPt) * 0.5f;
    
    [unroll]
    for (uint i = 0u; i < 6u; ++i)
    {
        // Calculate the projected radius of the AABB onto the plane normal
        float projRadius = dot(abs(planes[i].xyz), extents);
        if (dot(planes[i].xyz, center) + planes[i].w < -projRadius)
        {
            return false;
        }
    }
    
    return true;
}

// Fast 6-plane AABB frustum cull wrapper
FrustumTestResult FrustumCullAABB(float3 minPt, float3 maxPt, float4x4 viewProjectionMatrix)
{
    float3 boxCenter = 0.5f * (minPt + maxPt);
    float3 boxExtent = 0.5f * (maxPt - minPt);

    float4 cClip = mul(viewProjectionMatrix, float4(boxCenter, 1.0f));
    float4 dX = viewProjectionMatrix._m00_m10_m20_m30 * boxExtent.x;
    float4 dY = viewProjectionMatrix._m01_m11_m21_m31 * boxExtent.y;
    float4 dZ = viewProjectionMatrix._m02_m12_m22_m32 * boxExtent.z;

    float rLeft = abs(dX.x + dX.w) + abs(dY.x + dY.w) + abs(dZ.x + dZ.w);
    if ((cClip.x + cClip.w) + rLeft < 0.0f)
        return FrustumTestResult::Create(false, false);

    float rRight = abs(dX.w - dX.x) + abs(dY.w - dY.x) + abs(dZ.w - dZ.x);
    if ((cClip.w - cClip.x) + rRight < 0.0f)
        return FrustumTestResult::Create(false, false);

    float rBottom = abs(dX.y + dX.w) + abs(dY.y + dY.w) + abs(dZ.y + dZ.w);
    if ((cClip.y + cClip.w) + rBottom < 0.0f)
        return FrustumTestResult::Create(false, false);

    float rTop = abs(dX.w - dX.y) + abs(dY.w - dY.y) + abs(dZ.w - dZ.y);
    if ((cClip.w - cClip.y) + rTop < 0.0f)
        return FrustumTestResult::Create(false, false);

    float rFar = abs(dX.z) + abs(dY.z) + abs(dZ.z);
    if (cClip.z + rFar < 0.0f)
        return FrustumTestResult::Create(false, false);

    float rNear = abs(dX.w - dX.z) + abs(dY.w - dY.z) + abs(dZ.w - dZ.z);
    if ((cClip.w - cClip.z) + rNear < 0.0f)
        return FrustumTestResult::Create(false, false);

    float minW = cClip.w - (abs(dX.w) + abs(dY.w) + abs(dZ.w));
    float minNear = (cClip.w - cClip.z) - rNear;
    bool intersectsNear = (minW <= CULL_EPSILON || minNear < 0.0f);

    return FrustumTestResult::Create(true, intersectsNear);
}

// Selects HZB mip level such that the rect footprint is at most desiredFootprintPixels (4x4)
int MipLevelForRect(int4 rectPixels, int desiredFootprintPixels = 4)
{
    const int maxPixelOffset = desiredFootprintPixels - 1; // 3
    const int footprintMipBias = int(log2((float)desiredFootprintPixels)) - 1; // 1

    int2 size = max(rectPixels.zw - rectPixels.xy, int2(0, 0));
    int maxDim = max(size.x, size.y);
    int mipLevel = maxDim > 0 ? max((int)firstbithigh((uint)maxDim) - footprintMipBias, 0) : 0;

    mipLevel += any(((rectPixels.zw >> mipLevel) - (rectPixels.xy >> mipLevel)) > maxPixelOffset) ? 1 : 0;
    return mipLevel;
}

// Evaluates whether a projected clip-space bounding box is visible against the HZB pyramid using a 4x4 footprint (16 samples)
bool HZBVisible(float4 clipMin, float4 clipMax, uint hzbMipCount, uint hzbTexture, uint hzbBaseWidth, uint hzbBaseHeight)
{
    if (clipMin.x > 1.0f || clipMin.y > 1.0f || clipMax.x < -1.0f || clipMax.y < -1.0f)
    {
        return false;
    }

    if (!IS_VALID_TEXTURE(hzbTexture) || hzbMipCount == 0 || hzbBaseWidth == 0 || hzbBaseHeight == 0)
    {
        return true;
    }

    // Map NDC [-1, 1] to UV [0, 1] with inverted Y: (minX, minY, maxX, maxY)
    float4 uvRect = saturate(float4(clipMin.xy, clipMax.xy) * float2(0.5f, -0.5f).xyxy + 0.5f).xwzy;

    // Active viewport footprint in HZB Mip 0 (each Mip 0 texel covers 2x2 render pixels)
    float2 viewHzbSize = g_ViewData.screenSize.xy * 0.5f;
    int2 maxActiveTexel = int2((int)viewHzbSize.x - 1, (int)viewHzbSize.y - 1);
    int2 rectMin = clamp((int2)floor(uvRect.xy * viewHzbSize), int2(0, 0), maxActiveTexel);
    int2 rectMax = clamp((int2)ceil(uvRect.zw * viewHzbSize) - 1, rectMin, maxActiveTexel);
    int4 coarseRect = int4(rectMin, rectMax);
    // Determine target mip level for 4x4 footprint
    int hzbLevel = MipLevelForRect(coarseRect, 4);
    uint hzbMip = min((uint)hzbLevel, hzbMipCount - 1);
    coarseRect >>= hzbMip;
    // Clamp coordinates to the allocated texture dimensions at this mip level
    int2 mipSize = max(int2(1, 1), int2(hzbBaseWidth >> hzbMip, hzbBaseHeight >> hzbMip));
    coarseRect.xy = clamp(coarseRect.xy, int2(0, 0), mipSize - 1);
    coarseRect.zw = clamp(coarseRect.zw, int2(0, 0), mipSize - 1);

    // If the rect footprint at the coarsest mip exceeds 4x4, it covers a large screen area and cannot be conservatively proven occluded
    if (any((coarseRect.zw - coarseRect.xy) > 3))
    {
        return true;
    }
    
    // 16 samples covering the complete 4x4 grid across the bounding box interior & borders
    int4 xCoords = min(coarseRect.x + int4(0, 1, 2, 3), coarseRect.z);
    int4 yCoords = min(coarseRect.y + int4(0, 1, 2, 3), coarseRect.w);

    Texture2D<float2> hzbTex = GET_TEXTURE2D(hzbTexture);

    float4 row0 = float4(
        hzbTex.mips[hzbMip][int2(xCoords.x, yCoords.x)].x,
        hzbTex.mips[hzbMip][int2(xCoords.y, yCoords.x)].x,
        hzbTex.mips[hzbMip][int2(xCoords.z, yCoords.x)].x,
        hzbTex.mips[hzbMip][int2(xCoords.w, yCoords.x)].x);

    float4 row1 = float4(
        hzbTex.mips[hzbMip][int2(xCoords.x, yCoords.y)].x,
        hzbTex.mips[hzbMip][int2(xCoords.y, yCoords.y)].x,
        hzbTex.mips[hzbMip][int2(xCoords.z, yCoords.y)].x,
        hzbTex.mips[hzbMip][int2(xCoords.w, yCoords.y)].x);

    float4 row2 = float4(
        hzbTex.mips[hzbMip][int2(xCoords.x, yCoords.z)].x,
        hzbTex.mips[hzbMip][int2(xCoords.y, yCoords.z)].x,
        hzbTex.mips[hzbMip][int2(xCoords.z, yCoords.z)].x,
        hzbTex.mips[hzbMip][int2(xCoords.w, yCoords.z)].x);

    float4 row3 = float4(
        hzbTex.mips[hzbMip][int2(xCoords.x, yCoords.w)].x,
        hzbTex.mips[hzbMip][int2(xCoords.y, yCoords.w)].x,
        hzbTex.mips[hzbMip][int2(xCoords.z, yCoords.w)].x,
        hzbTex.mips[hzbMip][int2(xCoords.w, yCoords.w)].x);

    float4 minByCol = min(min(min(row0, row1), row2), row3);
    float minOccluderDepth = min(min(min(minByCol.x, minByCol.y), minByCol.z), minByCol.w);

    // In reversed-Z: clipMax.z is the nearest point of the bounding box to the camera.
    return (clipMax.z + DEPTH_EPSILON >= minOccluderDepth);
}

// Evaluates screen-space geometric error for meshlet DAG refinement
bool EvaluateLODDetailSufficient(float objectError, float3 sphereCenter, float sphereRadius, float3 cameraPos, float proj11, float screenHeight, float errorThreshold)
{
    float dist = max(length(sphereCenter - cameraPos) - sphereRadius, 0.001f);
    float pixelError = (objectError * proj11 * screenHeight) / (2.0f * dist);
    return pixelError <= errorThreshold;
}

// Evaluates orthographic texel-space geometric error for directional shadow meshlet DAG refinement
bool EvaluateOrthoLODDetailSufficient(float objectError, float proj11, float screenHeight, float errorThreshold)
{
    float pixelError = objectError * proj11 * screenHeight * 0.5f;
    return pixelError <= errorThreshold;
}

#define SW_MAX_EDGE_PIXELS 32.0f

// Evaluates whether a meshlet should be rasterized via software rasterizer using worst-case projected edge length
// (Matches UE5 Nanite GetProjectedEdgeScales + EdgeLength check, falling back to HW near the near plane)
bool IsSoftwareMeshlet(float3 clusterCenterRWS, float clusterRadius, float maxWorldEdgeLength, float3 viewForward, float nearClip, float proj11, float screenHeight, float maxEdgePixels)
{
    float z = dot(viewForward, clusterCenterRWS);
    if (z - clusterRadius <= nearClip)
    {
        return false;
    }

    float distSq = dot(clusterCenterRWS, clusterCenterRWS);
    float x = sqrt(max(0.0f, distSq - z * z));
    float distToTSq = distSq - clusterRadius * clusterRadius;
    float distToT = sqrt(max(0.0f, distToTSq));
    float ty = (-clusterRadius * x + distToT * z) * rcp(max(distSq, 1e-6f));

    if (distToTSq < 0.0f || ty * distToT < nearClip)
    {
        float tx = x + sqrt(max(0.0f, clusterRadius * clusterRadius - (nearClip - z) * (nearClip - z)));
        ty = nearClip * rsqrt(tx * tx + nearClip * nearClip);
    }

    float projectedEdgeScale = (z - clusterRadius) * ty;
    float viewToPixels = proj11 * screenHeight * 0.5f;
    float projectedMaxEdgePx = (maxWorldEdgeLength * viewToPixels) / max(projectedEdgeScale, 1e-6f);
    return (projectedMaxEdgePx < maxEdgePixels);
}

// Radial overload for perspective shadow passes without a single view-forward vector
bool IsSoftwareMeshlet(float3 clusterCenterToView, float clusterRadius, float maxWorldEdgeLength, float proj11, float screenOrTileHeight, float maxEdgePixels)
{
    float dist = length(clusterCenterToView);
    if (dist <= clusterRadius + 0.001f)
    {
        return false;
    }

    float projectedMaxEdgePx = (maxWorldEdgeLength * proj11 * screenOrTileHeight * 0.5f) / (dist - clusterRadius);
    return (projectedMaxEdgePx < maxEdgePixels);
}

#endif // GHOST_CULL_COMMON_HLSL
