// ============================================================
// GhostEngine Unified Transparent Shadow Pass (Lit / Unlit)
// Multi-view directional shadow rasterization accumulating Beer-Lambert extinction.
// ============================================================

#ifndef GHOST_TEMPLATE_TRANSPARENT_SHADOW
#define GHOST_TEMPLATE_TRANSPARENT_SHADOW

#include "EngineResources/Shaders/Generated/GhostRenderPipeline.hlsl"

cbuffer PassProperties : register(b3, space0)
{
    TransparentShadowShaderProperties g_Properties;
};

#if defined(GHOST_TEMPLATE_LIT)
#include "Lit/Lit_Common.template.hlsl"
#elif defined(GHOST_TEMPLATE_UNLIT)
#include "Unlit/Unlit_Common.template.hlsl"
#else
#error "Unsupported template type for transparent shadow."
#endif

#include "EngineResources/Shaders/Mesh.hlsl"
#include "EngineResources/Shaders/Properties.hlsl"
#include "EngineResources/Shaders/Utilities/MaterialUtility.hlsl"
#include "EngineResources/Shaders/Utilities/CullCommon.hlsl"
#include "EngineResources/Shaders/Utilities/SpaceTransforms.hlsl"
#include "EngineResources/Shaders/MaterialPipeline/MaterialEncoding.hlsl"
#include "EngineResources/Shaders/Generated/GPULightData.hlsl"
#include "EngineResources/Shaders/Oit/OitCommon.hlsl"

struct TransparentShadowPixelInput
{
    float4 position : SV_POSITION;
    float4 clipDistances : SV_ClipDistance0;
    float3 positionRWS : TEXCOORD0;
    float3 normalWS : TEXCOORD1;
    float2 uv : TEXCOORD2;
    nointerpolation uint instanceIndex : INSTANCE_ID;
    nointerpolation uint materialBufferIndex : CBUFFER_ID;
    nointerpolation uint chromatic : CHROMATIC_FLAG;
};

struct TransparentShadowPrimitiveOutput
{
    bool cullPrim : SV_CullPrimitive;
};

#define TRANSPARENT_SHADOW_MS_THREADS 64

struct SharedTransparentShadowState
{
    float4x4 localToRWS;
    float4x4 localToWorld;
    float4x4 worldViewProj;
    float4 tileOffsetScale;
    float3 worldBoundsMin;
    float positionQuantStep;
    uint pageBufferIndex;
    uint pageBase;
    uint vertexOffset;
    uint triangleOffset;
    uint packedQuantOrigin0;
    uint packedQuantOrigin1;
    uint packedFormat;
    uint vertexCount;
    uint triangleCount;
    uint instanceIndex;
    uint materialBufferIndex;
    uint chromatic;
    float doubleSided;
};

groupshared SharedTransparentShadowState s_ShadowMeshlet;
groupshared float4 g_VertexPositions[MAX_VERTICES_PER_MESHLET];

[numthreads(TRANSPARENT_SHADOW_MS_THREADS, 1, 1)]
[outputtopology("triangle")]
void MSMain(
    uint groupID : SV_GroupID,
    uint groupThreadID : SV_GroupThreadID,
    out vertices TransparentShadowPixelInput outVerts[MAX_VERTICES_PER_MESHLET],
    out indices uint3 outTris[MAX_TRIANGLES_PER_MESHLET],
    out primitives TransparentShadowPrimitiveOutput outPrims[MAX_TRIANGLES_PER_MESHLET])
{
    if (groupThreadID == 0)
    {
        ByteAddressBuffer matBuf = GET_BUFFER(g_FrameData.materialBuffer);
        ByteAddressBuffer binOffsetsBuffer = GET_BUFFER(g_Properties.binOffsetsBufferIndex);
        uint binStartOffset = binOffsetsBuffer.Load(g_PushConstantData.userData0 * 4u);
        uint binnedSlot = binStartOffset + groupID;

        StructuredBuffer<UnbinnedMeshletEntry> visibleMeshlets = GET_BUFFER(g_Properties.visibleMeshletsBufferIndex);
        UnbinnedMeshletEntry visible = visibleMeshlets[binnedSlot];

        uint shadowViewIndex = visible.variantIndex & 0xFFFFu;
        GPUShadowSamplingData shadowCull = LoadDataAtOffset<GPUShadowSamplingData>(g_Properties.shadowViewsBufferSrv, sizeof(GPUShadowViewData) * shadowViewIndex + sizeof(GPUShadowCullingData));

        InstanceData instanceData = LoadData<InstanceData>(g_FrameData.sceneBuffer, visible.instanceIndex);
        MeshData meshData = LoadData<MeshData>(instanceData.meshBuffer, 0);
        Meshlet meshlet = LoadMeshlet(visible.meshletIndex, meshData);

        uint vertexCount = meshlet.packedCounts & 0xFFu;
        uint triangleCount = (meshlet.packedCounts >> 8u) & 0xFFu;
        uint localMaterialIndex = (meshlet.packedCounts >> 16u) & 0xFFu;

        uint packedMaterial = LoadMaterialBindlessIndex(g_FrameData.paletteOffsetBuffer, g_FrameData.materialIndexBuffer, instanceData.materialPaletteIndex, localMaterialIndex);
        uint materialBufferIndex = UnpackMaterialByteOffset(packedMaterial);
        uint chromatic = UnpackMaterialChromaticTransmittance(packedMaterial);
        float doubleSided = asfloat(matBuf.Load(materialBufferIndex + 12u));

        float4x4 localToRWS = ApplyCameraTranslationToMatrix(instanceData.localToWorld);
        float4x4 worldViewProj = mul(shadowCull.shadowViewProj, localToRWS);

        BYTE_ADDRESS_BUFFER pageBufferIndex;
        uint pageBase;
        GetMeshletPageBufferAndBase(meshData, UnpackMeshletPageIndex(meshlet.pageIndex), pageBufferIndex, pageBase);

        s_ShadowMeshlet.localToRWS = localToRWS;
        s_ShadowMeshlet.localToWorld = instanceData.localToWorld;
        s_ShadowMeshlet.worldViewProj = worldViewProj;
        s_ShadowMeshlet.tileOffsetScale = shadowCull.tileOffsetScale;
        s_ShadowMeshlet.worldBoundsMin = meshData.worldBoundsMin;
        s_ShadowMeshlet.positionQuantStep = meshData.positionQuantStep;
        s_ShadowMeshlet.pageBufferIndex = pageBufferIndex;
        s_ShadowMeshlet.pageBase = pageBase;
        s_ShadowMeshlet.vertexOffset = meshlet.vertexOffset;
        s_ShadowMeshlet.triangleOffset = meshlet.triangleOffset;
        s_ShadowMeshlet.packedQuantOrigin0 = meshlet.packedQuantOrigin0;
        s_ShadowMeshlet.packedQuantOrigin1 = meshlet.packedQuantOrigin1;
        s_ShadowMeshlet.packedFormat = meshlet.packedFormat;
        s_ShadowMeshlet.vertexCount = vertexCount;
        s_ShadowMeshlet.triangleCount = triangleCount;
        s_ShadowMeshlet.instanceIndex = visible.instanceIndex;
        s_ShadowMeshlet.materialBufferIndex = materialBufferIndex;
        s_ShadowMeshlet.chromatic = chromatic;
        s_ShadowMeshlet.doubleSided = doubleSided;
    }

    GroupMemoryBarrierWithGroupSync();

    SetMeshOutputCounts(s_ShadowMeshlet.vertexCount, s_ShadowMeshlet.triangleCount);

    if (groupThreadID < s_ShadowMeshlet.vertexCount)
    {
        ByteAddressBuffer pageBuffer = GET_BUFFER(s_ShadowMeshlet.pageBufferIndex);

        float3 pos = UnpackMeshletPosition(pageBuffer, s_ShadowMeshlet.pageBase, s_ShadowMeshlet.vertexOffset, s_ShadowMeshlet.packedQuantOrigin0, s_ShadowMeshlet.packedQuantOrigin1, s_ShadowMeshlet.packedFormat, s_ShadowMeshlet.worldBoundsMin, s_ShadowMeshlet.positionQuantStep, groupThreadID);

        bool hasColor = HasMeshletVertexColor(s_ShadowMeshlet.packedFormat);
        uint attrStride = hasColor ? 12u : 8u;
        uint attrOffset = GetMeshletAttributeBase(s_ShadowMeshlet.pageBase, s_ShadowMeshlet.packedFormat) + groupThreadID * attrStride;
        uint2 rawAttr = pageBuffer.Load2(attrOffset);

        float3 localNormal = UnpackOctahedralNormal(rawAttr.x);
        float2 uv = UnpackHalf2(rawAttr.y);

        float3 posRWS = mul(s_ShadowMeshlet.localToRWS, float4(pos, 1.0f)).xyz;
        float3 normalWS = normalize(mul((float3x3)s_ShadowMeshlet.localToWorld, localNormal));
        float4 origClipPos = mul(s_ShadowMeshlet.worldViewProj, float4(pos, 1.0f));

        outVerts[groupThreadID].clipDistances = float4(
            origClipPos.w + origClipPos.x,
            origClipPos.w - origClipPos.x,
            origClipPos.w + origClipPos.y,
            origClipPos.w - origClipPos.y
        );

        float4 clipPos = origClipPos;
        clipPos.x = clipPos.x * s_ShadowMeshlet.tileOffsetScale.z + (2.0f * s_ShadowMeshlet.tileOffsetScale.x + s_ShadowMeshlet.tileOffsetScale.z - 1.0f) * clipPos.w;
        clipPos.y = clipPos.y * s_ShadowMeshlet.tileOffsetScale.w + (1.0f - (2.0f * s_ShadowMeshlet.tileOffsetScale.y + s_ShadowMeshlet.tileOffsetScale.w)) * clipPos.w;

        g_VertexPositions[groupThreadID] = clipPos;

        outVerts[groupThreadID].position = clipPos;
        outVerts[groupThreadID].positionRWS = posRWS;
        outVerts[groupThreadID].normalWS = normalWS;
        outVerts[groupThreadID].uv = uv;
        outVerts[groupThreadID].instanceIndex = s_ShadowMeshlet.instanceIndex;
        outVerts[groupThreadID].materialBufferIndex = s_ShadowMeshlet.materialBufferIndex;
        outVerts[groupThreadID].chromatic = s_ShadowMeshlet.chromatic;
    }

    GroupMemoryBarrierWithGroupSync();

    [unroll(2)]
    for (uint primId = groupThreadID; primId < s_ShadowMeshlet.triangleCount; primId += TRANSPARENT_SHADOW_MS_THREADS)
    {
        ByteAddressBuffer pageBuffer = GET_BUFFER(s_ShadowMeshlet.pageBufferIndex);
        uint3 indices = UnpackMeshletTriangleIndices(pageBuffer, s_ShadowMeshlet.pageBase, s_ShadowMeshlet.triangleOffset, primId);

        float4 v0 = g_VertexPositions[indices.x];
        float4 v1 = g_VertexPositions[indices.y];
        float4 v2 = g_VertexPositions[indices.z];

        outTris[primId] = indices;

        bool isCulled = false;
        if (s_ShadowMeshlet.doubleSided == 0.0f)
        {
            isCulled = !IsTriangleFrontFacing(v0, v1, v2);
        }

        if (!isCulled)
        {
            isCulled = IsTriangleOutsideFrustum(v0, v1, v2);
        }

        outPrims[primId].cullPrim = isCulled;
    }
}

float4 PSMain(TransparentShadowPixelInput input, bool isFrontFace : SV_IsFrontFace) : SV_Target0
{
    if (IS_VALID_TEXTURE(g_Properties.directionalShadowAtlasSrv) && g_Properties.opaqueAtlasResolution > 0u)
    {
        float fragDepth = saturate(input.position.z);
        uint2 halfPx = (uint2)input.position.xy;
        uint scale = max(1u, g_Properties.opaqueAtlasResolution / max(1u, g_Properties.transAtlasResolution));
        uint2 fullBase = halfPx * scale;
        uint2 fullMax = uint2(g_Properties.opaqueAtlasResolution - 1u, g_Properties.opaqueAtlasResolution - 1u);

        Texture2D<float> opaqueAtlas = GET_TEXTURE2D(g_Properties.directionalShadowAtlasSrv);
        float d00 = opaqueAtlas[min(fullBase + uint2(0u, 0u), fullMax)];
        float d10 = opaqueAtlas[min(fullBase + uint2(1u, 0u), fullMax)];
        float d01 = opaqueAtlas[min(fullBase + uint2(0u, 1u), fullMax)];
        float d11 = opaqueAtlas[min(fullBase + uint2(1u, 1u), fullMax)];
        float minOpaqueDepth = min(min(d00, d10), min(d01, d11));

        if (fragDepth <= minOpaqueDepth)
        {
            discard;
        }
    }

    MaterialContext ctx = (MaterialContext)0;
    ctx.instanceIndex = input.instanceIndex;
    ctx.materialIndex = input.materialBufferIndex;
    ctx.positionRWS = input.positionRWS;
    ctx.normalWS = normalize(input.normalWS);
    ctx.tangentWS = float4(1.0f, 0.0f, 0.0f, 1.0f);
    ctx.uv = input.uv;
    ctx.ddx_uv = ddx(input.uv);
    ctx.ddy_uv = ddy(input.uv);
    ctx.isFrontFace = isFrontFace;

    MaterialProperties matProps = LoadMaterialData<MaterialProperties>(input.materialBufferIndex);
    TRANSPARENCY_STRATEGY strategy = TRANSPARENCY_STRATEGY::Create();
    TransparencyData tData = strategy.GetTransparencyData(ctx, matProps);

    if (tData.opacity <= 0.001f)
    {
        discard;
    }

    if (IS_VALID_TEXTURE(g_Properties.directionalTransmittanceDepthUav))
    {
        uint2 halfPx = (uint2)input.position.xy;
        uint depthInt = asuint(saturate(input.position.z));
        RWTexture2D<uint> transDepthUav = GET_TEXTURE2D(g_Properties.directionalTransmittanceDepthUav);
        if (depthInt > transDepthUav[halfPx])
        {
            InterlockedMax(transDepthUav[halfPx], depthInt);
        }
    }

    float3 alphaRGB = (input.chromatic == 0u)
        ? float3(tData.opacity, tData.opacity, tData.opacity)
        : saturate(tData.opacity * (1.0f - saturate(tData.transmittanceColor)));

    return float4(OitAlphaToRawExtinction(alphaRGB), 1.0f);
}

#endif // GHOST_TEMPLATE_TRANSPARENT_SHADOW
