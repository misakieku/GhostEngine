#ifndef GHOST_BARYCENTRICS_HLSL
#define GHOST_BARYCENTRICS_HLSL

#include "EngineResources/Shaders/Common.hlsl"
#include "EngineResources/Shaders/Mesh.hlsl"
#include "EngineResources/Shaders/Properties.hlsl"
#include "EngineResources/Shaders/Utilities/CullCommon.hlsl"
#include "EngineResources/Shaders/MaterialPipeline/MaterialEncoding.hlsl"
#include "EngineResources/Shaders/MaterialPipeline/VisibilityBufferEncoding.hlsl"

struct InterpolatedAttributes
{
    float3 positionRWS;
    float3 normalWS;
    float4 tangentWS;
    float4 color;
    float2 uv;
    float2 ddx_uv;
    float2 ddy_uv;
    float3 ddx_positionRWS;
    float3 ddy_positionRWS;
    float2 motionVectors;
    uint cbufferIndex;
    uint variantIndex;
    bool isFrontFacing;
};

float2 PixelToClipSpace(float2 pixelPos, float2 invViewportSize)
{
    return pixelPos * invViewportSize * float2(2.0f, -2.0f) + float2(-1.0f, 1.0f);
}

InterpolatedAttributes EvaluateBarycentricsAndDerivatives(uint2 pixelCoord, float depth, uint instanceIndex, uint meshletIndex, uint primitiveID, MeshData meshData)
{
    Meshlet meshlet = LoadMeshlet(meshletIndex, meshData);

    ByteAddressBuffer rawBuffer = GET_BUFFER(meshData.rawBuffer);

    uint packedIndices = LoadMeshletTriangle(meshData, meshlet, primitiveID);
    uint3 localIndices = uint3(packedIndices & 0xFFu, (packedIndices >> 8u) & 0xFFu, (packedIndices >> 16u) & 0xFFu);

    PackedVertex v0 = LoadMeshletPackedVertex(localIndices.x, meshData, meshlet);
    PackedVertex v1 = LoadMeshletPackedVertex(localIndices.y, meshData, meshlet);
    PackedVertex v2 = LoadMeshletPackedVertex(localIndices.z, meshData, meshlet);

    InstanceData instanceData = LoadData<InstanceData>(g_FrameData.sceneBuffer, instanceIndex);

    float3 prevPos0 = v0.position;
    float3 prevPos1 = v1.position;
    float3 prevPos2 = v2.position;
    bool isSkinned = (instanceData.skinInstanceIndex != INVALID_SKIN_INSTANCE)
        && ((meshData.meshFlags & MESH_FLAG_SKINNED) != 0u)
        && IS_VALID_BUFFER(g_FrameData.skinInstanceBuffer)
        && IS_VALID_BUFFER(g_FrameData.bonePaletteBuffer);

    if (isSkinned)
    {
        StructuredBuffer<SkinInstanceData> skinBuf = GET_BUFFER(g_FrameData.skinInstanceBuffer);
        SkinInstanceData skinInst = skinBuf[instanceData.skinInstanceIndex];

        BYTE_ADDRESS_BUFFER pageBufferIndex;
        uint pageBase;
        GetMeshletPageBufferAndBase(meshData, UnpackMeshletPageIndex(meshlet.pageIndex), pageBufferIndex, pageBase);
        ByteAddressBuffer pageBuffer = GET_BUFFER(pageBufferIndex);

        uint4 bi0, bi1, bi2;
        float4 bw0, bw1, bw2;
        LoadMeshletSkinWeights(pageBuffer, pageBase, meshlet.packedFormat, meshData.meshFlags, localIndices.x, bi0, bw0);
        LoadMeshletSkinWeights(pageBuffer, pageBase, meshlet.packedFormat, meshData.meshFlags, localIndices.y, bi1, bw1);
        LoadMeshletSkinWeights(pageBuffer, pageBase, meshlet.packedFormat, meshData.meshFlags, localIndices.z, bi2, bw2);

        float3x4 currM0 = ComputeBlendedSkinMatrix(skinInst.currBonePaletteOffset, bi0, bw0);
        float3x4 currM1 = ComputeBlendedSkinMatrix(skinInst.currBonePaletteOffset, bi1, bw1);
        float3x4 currM2 = ComputeBlendedSkinMatrix(skinInst.currBonePaletteOffset, bi2, bw2);

        float3x4 prevM0 = ComputeBlendedSkinMatrix(skinInst.prevBonePaletteOffset, bi0, bw0);
        float3x4 prevM1 = ComputeBlendedSkinMatrix(skinInst.prevBonePaletteOffset, bi1, bw1);
        float3x4 prevM2 = ComputeBlendedSkinMatrix(skinInst.prevBonePaletteOffset, bi2, bw2);

        prevPos0 = mul(prevM0, float4(v0.position, 1.0f));
        prevPos1 = mul(prevM1, float4(v1.position, 1.0f));
        prevPos2 = mul(prevM2, float4(v2.position, 1.0f));

        v0.position = mul(currM0, float4(v0.position, 1.0f));
        v1.position = mul(currM1, float4(v1.position, 1.0f));
        v2.position = mul(currM2, float4(v2.position, 1.0f));

        v0.normal = TransformSkinnedNormal(currM0, v0.normal);
        v1.normal = TransformSkinnedNormal(currM1, v1.normal);
        v2.normal = TransformSkinnedNormal(currM2, v2.normal);
    }

    float4x4 localToRWS = ApplyCameraTranslationToMatrix(instanceData.localToWorld);
    float4x4 worldViewProj = mul(g_ViewData.viewProjectionMatrix, localToRWS);

    // Transform vertices to homogeneous clip space (x, y, z, w)
    float4 p0 = mul(worldViewProj, float4(v0.position, 1.0f));
    float4 p1 = mul(worldViewProj, float4(v1.position, 1.0f));
    float4 p2 = mul(worldViewProj, float4(v2.position, 1.0f));

    // Construct 2D homogeneous line equations in clip space (cross product of p.xyw)
    float3 c0 = cross(p1.xyw, p2.xyw);
    float3 c1 = cross(p2.xyw, p0.xyw);
    float3 c2 = cross(p0.xyw, p1.xyw);

    float det = dot(p0.xyw, c0);

    // Map pixel center to clip space
    float2 pixelPos = float2(pixelCoord) + 0.5f;
    float2 pixelClip = PixelToClipSpace(pixelPos, g_ViewData.screenSize.zw);
    float3 clipP = float3(pixelClip, 1.0f);

    // q = (c0·p, c1·p, c2·p)^T, proportional to (bary / w)
    float3 q = float3(dot(c0, clipP), dot(c1, clipP), dot(c2, clipP));

    float D = q.x + q.y + q.z;
    float invD = (abs(D) > 1e-20f) ? rcp(D) : 0.0f;
    float3 bary = q * invD;

    // Compute dq/dx_pixel and dq/dy_pixel
    // dx_clip / dx_pixel = 2.0 * invScreenSize.x
    // dy_clip / dy_pixel = -2.0 * invScreenSize.y (DirectX viewport Y is flipped)
    float2 dClip_dPixel = g_ViewData.screenSize.zw * float2(2.0f, -2.0f);
    float3 dq_dx = float3(c0.x, c1.x, c2.x) * dClip_dPixel.x;
    float3 dq_dy = float3(c0.y, c1.y, c2.y) * dClip_dPixel.y;

    float dD_dx = dq_dx.x + dq_dx.y + dq_dx.z;
    float dD_dy = dq_dy.x + dq_dy.y + dq_dy.z;

    // UV and analytical screen derivatives via quotient rule
    float2 uv = bary.x * v0.uv + bary.y * v1.uv + bary.z * v2.uv;

    float2 dN_dx = dq_dx.x * v0.uv + dq_dx.y * v1.uv + dq_dx.z * v2.uv;
    float2 dN_dy = dq_dy.x * v0.uv + dq_dy.y * v1.uv + dq_dy.z * v2.uv;

    float2 ddx_uv = (dN_dx - uv * dD_dx) * invD;
    float2 ddy_uv = (dN_dy - uv * dD_dy) * invD;

    // Interpolate vertex attributes in Camera-Relative World Space
    float3 pw0 = mul(localToRWS, float4(v0.position, 1.0f)).xyz;
    float3 pw1 = mul(localToRWS, float4(v1.position, 1.0f)).xyz;
    float3 pw2 = mul(localToRWS, float4(v2.position, 1.0f)).xyz;
    float3 positionRWS = bary.x * pw0 + bary.y * pw1 + bary.z * pw2;

    float3 dP_dx = dq_dx.x * pw0 + dq_dx.y * pw1 + dq_dx.z * pw2;
    float3 dP_dy = dq_dy.x * pw0 + dq_dy.y * pw1 + dq_dy.z * pw2;
    float3 ddx_positionRWS = (dP_dx - positionRWS * dD_dx) * invD;
    float3 ddy_positionRWS = (dP_dy - positionRWS * dD_dy) * invD;

    float3 n0 = mul((float3x3)instanceData.localToWorld, v0.normal);
    float3 n1 = mul((float3x3)instanceData.localToWorld, v1.normal);
    float3 n2 = mul((float3x3)instanceData.localToWorld, v2.normal);
    float3 normalWS = normalize(bary.x * n0 + bary.y * n1 + bary.z * n2);

    float4 tangentWS = DeriveImplicitTangent(pw0, pw1, pw2, v0.uv, v1.uv, v2.uv, normalWS);

    float4 color = bary.x * v0.color + bary.y * v1.color + bary.z * v2.color;

    // Motion Vectors (de-jittered so stationary geometry yields zero motion under TAA jitter)
    float3 prevPositionRWS = positionRWS;
    if (isSkinned)
    {
        float3 prevPw0 = mul(localToRWS, float4(prevPos0, 1.0f)).xyz;
        float3 prevPw1 = mul(localToRWS, float4(prevPos1, 1.0f)).xyz;
        float3 prevPw2 = mul(localToRWS, float4(prevPos2, 1.0f)).xyz;
        prevPositionRWS = bary.x * prevPw0 + bary.y * prevPw1 + bary.z * prevPw2;
    }

    float2 currentScreenUV = pixelPos * g_ViewData.screenSize.zw - g_ViewData.jitterParams.xy;
    float4 prevClip = mul(g_ViewData.preVPMatrix, float4(prevPositionRWS, 1.0f));
    float prevInvW = (abs(prevClip.w) > 1e-7f) ? rcp(prevClip.w) : 0.0f;
    float2 prevScreenUV = float2(prevClip.x * prevInvW * 0.5f + 0.5f, 1.0f - (prevClip.y * prevInvW * 0.5f + 0.5f));
    float2 motionVectors = currentScreenUV - prevScreenUV;

    uint localMaterialIndex = (meshlet.packedCounts >> 16u) & 0xFFu;
    uint packedMaterial = LoadMaterialBindlessIndex(
        g_FrameData.paletteOffsetBuffer, 
        g_FrameData.materialIndexBuffer, 
        instanceData.materialPaletteIndex, 
        localMaterialIndex
    );

    InterpolatedAttributes attrs;
    attrs.positionRWS = positionRWS;
    attrs.normalWS = normalWS;
    attrs.tangentWS = tangentWS;
    attrs.color = color;
    attrs.uv = uv;
    attrs.ddx_uv = ddx_uv;
    attrs.ddy_uv = ddy_uv;
    attrs.ddx_positionRWS = ddx_positionRWS;
    attrs.ddy_positionRWS = ddy_positionRWS;
    attrs.motionVectors = motionVectors;
    attrs.cbufferIndex = UnpackMaterialByteOffset(packedMaterial);
    attrs.variantIndex = UnpackMaterialVariantIndex(packedMaterial);
    // Winding check in clip space (CW is front-facing, matching D3D12 FrontCounterClockwise = false and IsTriangleFrontFacing)
    attrs.isFrontFacing = (det < 0.0f);

    return attrs;
}

#endif // GHOST_BARYCENTRICS_HLSL
