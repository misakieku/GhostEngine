#ifndef GHOST_MATERIALUTILITY_HLSL
#define GHOST_MATERIALUTILITY_HLSL

// Flips ctx.normalWS (tangentToWorld[2]) towards the viewer for double-sided materials
void ApplyDoubleSidedFlipOrMirror(inout MaterialContext ctx, float4 doubleSidedConstants)
{
    if (doubleSidedConstants.w > 0.0f && !ctx.isFrontFace)
    {
        ctx.normalWS *= doubleSidedConstants.z;
    }
}

// Transforms a Tangent-Space normal map to World Space with double-sided Flip/Mirror support
float3 TransformTangentToWorldDoubleSided(float3 normalTS, MaterialContext ctx, float4 doubleSidedConstants)
{
    float3 N = ctx.normalWS; // Already flipped by ApplyDoubleSidedFlipOrMirror
    float3 T = ctx.tangentWS.xyz;
    float3 B = cross(N, T) * ctx.tangentWS.w;

    if (doubleSidedConstants.w > 0.0f && !ctx.isFrontFace)
    {
        normalTS.xy *= doubleSidedConstants.xy;
        // Restore B to the unflipped tangent frame so only normalTS.xy and N are affected by doubleSidedConstants
        B *= doubleSidedConstants.z;
    }

    return normalize(normalTS.x * T + normalTS.y * B + normalTS.z * N);
}

template<typename T>
T LoadMaterialData(uint byteOffset)
{
    ByteAddressBuffer buf = GET_BUFFER(g_FrameData.materialBuffer);
    return buf.Load<T>(byteOffset);
}

#endif // GHOST_MATERIALUTILITY_HLSL
