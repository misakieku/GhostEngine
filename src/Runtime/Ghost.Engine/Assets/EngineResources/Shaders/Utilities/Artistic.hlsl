#ifndef GHOST_ARTISTIC_HLSL
#define GHOST_ARTISTIC_HLSL

float3 NormalStrength(float3 input, float strength)
{
    return float3(input.rg * strength, lerp(1, input.b, saturate(strength)));
}

float3 NormalBlend(float3 a, float3 b)
{
    float3 t = a.xyz + float3(0.0, 0.0, 1.0);
    float3 u = b.xyz * float3(-1.0, -1.0, 1.0);
    return (t / t.z) * dot(t, u) - u;
}

#endif // GHOST_ARTISTIC_HLSL
