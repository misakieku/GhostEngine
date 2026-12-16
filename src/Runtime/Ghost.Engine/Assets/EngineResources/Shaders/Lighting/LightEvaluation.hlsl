#ifndef GHOST_LIGHT_EVALUATION_HLSL
#define GHOST_LIGHT_EVALUATION_HLSL

#include "EngineResources/Shaders/Generated/GPULightData.hlsl"
#include "EngineResources/Shaders/Lighting/AreaLighting.hlsl"

struct PunctualLightVector
{
    float4 distance; // {d, d^2, 1/d, d_proj}
    float3 L;
};

// distances = {d, d^2, 1/d, d_proj}
void ModifyDistancesForFillLighting(inout float4 distances, float lightSqRadius)
{
    // Apply the sphere light hack to soften the core of the punctual light.
    // It is not physically plausible (using max() is more correct, but looks worse).
    // See https://www.desmos.com/calculator/otqhxunqhl
    // We only modify 1/d for performance reasons.
    float sqDist = distances.y;
    distances.z = rsqrt(sqDist + lightSqRadius); // Recompute 1/d
}

PunctualLightVector GetPunctualLightVector(float3 positionRWS, GPUPunctualLight light, float3 lightPositionRWS)
{
    PunctualLightVector vector = (PunctualLightVector)0;

    float3 lightToSurface = positionRWS - lightPositionRWS;
    float3 unL = -lightToSurface;
    float distSq = dot(unL, unL);
    float distRcp = rsqrt(distSq);
    float dist = distSq * distRcp;

    vector.L = unL * distRcp;
    float4 distance = float4(dist, distSq, distRcp, dot(lightToSurface, light.directionWS));

    ModifyDistancesForFillLighting(distance, light.size.x);
    vector.distance = distance;
    
    return vector;
}

float4 EvaluateLight_Punctual(GPUPunctualLight light, float3 L, float4 distance)
{
    float4 color = float4(light.color, 1.0f);

    float factor = distance.y * light.invRangeSq;
    float smoothFactor = saturate(1.0f - factor * factor);
    float distAtten = min(distance.z, 100.0f) * smoothFactor;
    float attenuation = distAtten * distAtten;

    uint lightType = light.lightTypeAndShadowSize & 0xFu;
    if (lightType == GPULIGHT_TYPE_SPOT) // Spot = 1
    {
        // Spot cone attenuation
        float cosAngle = dot(-L, light.directionWS);
        float spotAtten = saturate(cosAngle * light.spotAngleScale + light.spotAngleOffset);
        attenuation *= spotAtten * spotAtten;
    }

    color.a = attenuation;

    // TODO: Height fog.

    return color;
}

float EvaluateLTC_Area(bool isRectLight, float3 center, float3 right, float3 up, float halfLength, float halfHeight, float3x3 invM)
{
    float3 ortho = cross(center, right);
    float orthoSq = dot(ortho, ortho);

    bool quit = (orthoSq == 0.0f);
    quit = quit || (center.z + halfLength * abs(right.z) + halfHeight * abs(up.z) <= 0.0f);

    float ltcIrradiance = 0.0f;
    if (!quit)
    {
        float3 C = mul(invM, center);
        float3 A = mul(invM, right);
        float3 B = mul(invM, up);

        if (C.z + halfLength * abs(A.z) + halfHeight * abs(B.z) > 0.0f)
        {
            if (isRectLight)
            {
                float4x3 lightVerts;
                lightVerts[0] = C - halfLength * A - halfHeight * B;
                lightVerts[1] = lightVerts[0] + (2.0f * halfHeight) * B;
                lightVerts[2] = lightVerts[1] + (2.0f * halfLength) * A;
                lightVerts[3] = lightVerts[2] - (2.0f * halfHeight) * B;

                float3 formFactor;
                ltcIrradiance = PolygonIrradiance(lightVerts, formFactor);
            }
            else
            {
                float w = ComputeLineWidthFactor(invM, ortho, orthoSq);
                ltcIrradiance = I_diffuse_line(C, A, halfLength) * w;
            }
        }
    }

    return ltcIrradiance;
}

void RectangularLightApplyBarnDoor(inout GPUPunctualLight light, inout float3 lightPosRWS, float3 pointPositionRWS)
{
    if (light.size.z > 0.017f && light.size.w > 0.05f)
    {
        float halfWidth = light.size.x * 0.5f;
        float halfHeight = light.size.y * 0.5f;

        float3 lightRelativePointPos = pointPositionRWS - lightPosRWS;
        float3 pointLS = float3(dot(lightRelativePointPos, light.rightWS), dot(lightRelativePointPos, light.upWS), dot(lightRelativePointPos, light.directionWS));

        float pointDepth = min(pointLS.z, light.size.z * light.size.w);
        float pointDepthRatio = pointDepth / (light.size.z * light.size.w);
        float sinTheta = sqrt(1.0f - max(0.0f, light.size.z * light.size.z));
        float barnDoorProjection = sinTheta * light.size.w * pointDepthRatio;

        float2 pointSign = sign(pointLS.xy);
        pointLS.xy = pointSign * max(abs(pointLS.xy), float2(halfWidth, halfHeight) + barnDoorProjection.xx);

        float3 closestLightCorner = float3(pointSign.x * (halfWidth + barnDoorProjection), pointSign.y * (halfHeight + barnDoorProjection), pointDepth);
        float3 pointProjection = pointLS - closestLightCorner;
        float cosPhi = max(0.0f, pointProjection.z);
        float2 tanPhi = cosPhi > 0.001f ? abs(pointProjection.xy) / cosPhi : 99999.0f;
        float2 projectionDistance = pointDepth * tanPhi;

        float2 topRight = float2(-halfWidth, halfWidth);
        float2 bottomLeft = float2(-halfHeight, halfHeight);
        topRight += (projectionDistance.x - barnDoorProjection) * float2(max(0.0f, -pointSign.x), -max(0.0f, pointSign.x));
        bottomLeft += (projectionDistance.y - barnDoorProjection) * float2(max(0.0f, -pointSign.y), -max(0.0f, pointSign.y));
        topRight = clamp(topRight, -halfWidth, halfWidth);
        bottomLeft = clamp(bottomLeft, -halfHeight, halfHeight);

        float2 lightCenterOffset = 0.5f * float2(topRight.x + topRight.y, bottomLeft.x + bottomLeft.y);
        light.size.xy = float2(topRight.y - topRight.x, bottomLeft.y - bottomLeft.x);
        lightPosRWS = lightPosRWS + light.rightWS * lightCenterOffset.x + light.upWS * lightCenterOffset.y;
    }
}

#endif // GHOST_LIGHT_EVALUATION_HLSL
