using Ghost.Core;
using Ghost.Engine.Components;
using Ghost.Engine.RenderPipeline;
using Ghost.Entities;
using Ghost.Graphics;
using Misaki.HighPerformance.Jobs;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Engine.Systems;

[RenderPipelineSystem<GhostRenderPipelineSettings>]
[UpdateAfter<CameraRenderSystem>]
internal class LightGatherSystem : ISystem
{
    private struct GatherPunctualLightJob : IJobChunk
    {
        public GhostRenderPayload payload;

        private static float ConvertPunctualIntensityToShaderUnits(in PunctualLight light, float width, float height)
        {
            if (light.type == PunctualLightType.Rectangle)
            {
                switch (light.unit)
                {
                    case PunctualLightUnit.Nits:
                        return light.intensity;
                    case PunctualLightUnit.Ev100:
                        return 2.5f * math.exp2(light.intensity);
                    case PunctualLightUnit.Lumen:
                    default:
                        return light.intensity / math.max(width * height * math.PI, 1e-4f);
                }
            }

            if (light.type == PunctualLightType.Tube)
            {
                switch (light.unit)
                {
                    case PunctualLightUnit.Nits:
                        return light.intensity;
                    case PunctualLightUnit.Ev100:
                        return 2.5f * math.exp2(light.intensity);
                    case PunctualLightUnit.Lumen:
                    default:
                        return light.intensity / math.max(width * 4.0f * math.PI, 1e-4f);
                }
            }

            switch (light.unit)
            {
                case PunctualLightUnit.Candela:
                case PunctualLightUnit.Nits:
                    return light.intensity;
                case PunctualLightUnit.Ev100:
                    return 2.5f * math.exp2(light.intensity);
                case PunctualLightUnit.Lumen:
                default:
                    if (light.type == PunctualLightType.Spot)
                    {
                        var outerAngle = math.clamp(math.max(light.innerSpotAngle, light.outerSpotAngle), 1e-4f, math.PI);
                        var solidAngle = 2.0f * math.PI * (1.0f - math.cos(outerAngle));
                        return light.intensity / math.max(solidAngle, 1e-4f);
                    }

                    return light.intensity / (4.0f * math.PI);
            }
        }

        public void Execute(ChunkView chunk, ref readonly JobExecutionContext ctx)
        {
            var entities = chunk.GetEntities();
            var lights = chunk.GetComponentData<PunctualLight>();
            var transforms = chunk.GetComponentData<LocalToWorld>();

            for (var i = 0; i < chunk.EntityCount; i++)
            {
                var entity = entities[i];
                var entityKey = (uint)entity.ID | ((ulong)(uint)entity.Generation << 32);
                ref readonly var light = ref lights[i];
                ref readonly var transform = ref transforms[i];

                if (light.range <= 0.0001f || light.intensity <= 0.0f)
                {
                    continue;
                }

                var posWS = transform.matrix.c3.xyz;
                var rightRaw = transform.matrix.c0.xyz;
                var upRaw = transform.matrix.c1.xyz;
                var forward = transform.matrix.c2.xyz;
                var dirWS = math.lengthsq(forward) > 1e-6f ? math.normalize(forward) : new float3(0.0f, 0.0f, 1.0f);
                var rightWS = math.lengthsq(rightRaw) > 1e-6f ? math.normalize(rightRaw) : new float3(1.0f, 0.0f, 0.0f);
                var upWS = math.lengthsq(upRaw) > 1e-6f ? math.normalize(upRaw) : new float3(0.0f, 1.0f, 0.0f);
                var invRangeSq = 1.0f / (light.range * light.range);

                var spotAngleScale = 0.0f;
                var spotAngleOffset = 0.0f;
                if (light.type == PunctualLightType.Spot)
                {
                    var inner = math.min(light.innerSpotAngle, light.outerSpotAngle);
                    var outer = math.max(light.innerSpotAngle, light.outerSpotAngle);
                    var cosInner = math.cos(inner);
                    var cosOuter = math.cos(outer);
                    spotAngleScale = 1.0f / math.max(0.001f, cosInner - cosOuter);
                    spotAngleOffset = -cosOuter * spotAngleScale;
                }

                var isArea = light.type == PunctualLightType.Rectangle || light.type == PunctualLightType.Tube;
                var areaWidth = math.max(light.areaSize.x, 0.001f);
                var areaHeight = light.type == PunctualLightType.Tube ? 0.0f : math.max(light.areaSize.y, 0.001f);
                var effectiveShadowRes = light.type == PunctualLightType.Tube ? 0u : light.shadowResolution;

                var flags = ((uint)light.type & 0xFu) | ((effectiveShadowRes & 0xFFFFu) << 4);
                var t = light.sourceRadius * (light.sourceRadius + 0.2f);
                var minRoughness = isArea ? 0.0f : math.saturate(1.15f * t / (t + 1.02f));
                var diffuseDimmer = math.saturate(light.diffuseDimmer);
                var specularDimmer = math.saturate(light.specularDimmer);
                var lightDimmer = (diffuseDimmer == 0 && specularDimmer == 0) ? 0 : math.saturate(light.lightingDimmer);

                var radianceOrCandela = ConvertPunctualIntensityToShaderUnits(in light, areaWidth, areaHeight);
                var sizeVec = isArea
                    ? new float4(areaWidth, areaHeight, math.cos(math.clamp(light.barnDoorAngle, 0.0f, math.PI * 0.5f)), math.max(light.barnDoorLength, 0.0f))
                    : new float4(light.sourceRadius * light.sourceRadius, 0.0f, 0.0f, 0.0f);

                var gpuLight = new GPUPunctualLight
                {
                    positionWS = posWS,
                    range = light.range,
                    color = light.color * radianceOrCandela,
                    lightTypeAndShadowSize = flags,
                    directionWS = dirWS,
                    spotAngleScale = spotAngleScale,
                    rightWS = rightWS,
                    contactShadow = light.contactShadow ? 1u : 0u,
                    upWS = upWS,
                    renderingLayerMask = light.renderingLayerMask,
                    size = sizeVec,
                    spotAngleOffset = spotAngleOffset,
                    invRangeSq = invRangeSq,
                    minRoughness = minRoughness * minRoughness,
                    lightDimmer = lightDimmer,
                    diffuseDimmer = diffuseDimmer,
                    specularDimmer = specularDimmer,
                    shadowDimmer = effectiveShadowRes > 0 ? math.saturate(light.shadowDimmer) : 0.0f,
                    fadeDistance = light.fadeDistance,
                    volumetricScattering = math.max(light.volumetricScattering, 0.0f),
                };

                var coneAngle = light.areaLightShadowCone > 0.0f ? math.clamp(light.areaLightShadowCone, math.radians(10.0f), math.radians(179.0f)) : math.radians(120.0f);
                var shadowData = new ShadowData
                {
                    nearPlane = light.nearPlane,
                    fadeDistance = light.shadowFadeDistance,
                    lodErrorScale = light.shadowLodErrorScale,
                    normalBias = light.normalBias,
                    depthBias = light.depthBias,
                    renderingLayerMask = light.useShadowLayerMask ? light.shadowLayerMask : light.renderingLayerMask,
                    areaSize = new float2(areaWidth, areaHeight),
                    upWS = upWS,
                    shadowConeAngle = coneAngle,
                    evsmExponent = light.evsmExponent > 0.0f ? math.clamp(light.evsmExponent, 1.0f, 40.0f) : 15.0f,
                    evsmLightLeakBias = math.saturate(light.evsmLightLeakBias),
                    evsmVarianceBias = math.max(light.evsmVarianceBias, 1e-7f),
                    evsmBlurPasses = Math.Min(light.evsmBlurPasses, 4u),
                };

                payload.AddPunctualLight(new PunctualLightRequest { entityKey = entityKey, light = gpuLight, shadowData = shadowData });
            }
        }
    }

    private RenderEngine _renderEngine = null!;
    private Identifier<EntityQuery> _directionalLightQueryID;
    private Identifier<EntityQuery> _punctualLightQueryID;

    public void Initialize(scoped in SystemAPI systemAPI)
    {
        _renderEngine = systemAPI.World.GetService<RenderEngine>();

        var builder = QueryBuilder.New();

        _directionalLightQueryID = builder
            .WithAll<DirectionalLight, LocalToWorld>()
            .Build(systemAPI.World, false);

        builder.Reset();

        _punctualLightQueryID = builder
            .WithAll<PunctualLight, LocalToWorld>()
            .Build(systemAPI.World);
    }

    public void Update(scoped in SystemUpdateAPI systemAPI)
    {
        var payload = (GhostRenderPayload)_renderEngine.GetCurrentFramePayload(systemAPI.Time.FrameIndex);
        GatherDirectionalLight(systemAPI, payload);
        GatherPunctualLights(systemAPI, payload);
    }

    private void GatherDirectionalLight(scoped in SystemUpdateAPI systemAPI, GhostRenderPayload payload)
    {
        ref var dirQuery = ref systemAPI.World.ComponentManager.GetEntityQueryReference(_directionalLightQueryID);
        if (!dirQuery.HasMatchingEntity())
        {
            return;
        }

        var bestScore = -1.0f;
        var primaryIndex = -1;

        foreach (var chunk in dirQuery.GetChunkIterator())
        {
            var lights = chunk.GetComponentData<DirectionalLight>();
            var transforms = chunk.GetComponentData<LocalToWorld>();

            for (var i = 0; i < chunk.EntityCount; i++)
            {
                ref readonly var light = ref lights[i];
                ref readonly var transform = ref transforms[i];

                if (light.intensity <= 0.0f)
                {
                    continue;
                }

                var forward = math.normalize(transform.matrix.c2.xyz);

                var diffuseDimmer = math.saturate(light.diffuseDimmer);
                var specularDimmer = math.saturate(light.specularDimmer);
                var lightDimmer = (diffuseDimmer == 0 && specularDimmer == 0) ? 0 : math.saturate(light.lightingDimmer);
                var isCaster = light.shadowResolution > 0;

                var gpuLight = new GPUDirectionalLight
                {
                    directionWS = forward,
                    castShadows = isCaster ? 1u : 0u,
                    color = light.color * light.intensity,
                    angularDiameter = light.sunDiskAngularDiameter,
                    lightDimmer = lightDimmer,
                    shadowDimmer = isCaster ? math.saturate(light.shadowDimmer) : 0.0f,
                    diffuseDimmer = diffuseDimmer,
                    specularDimmer = specularDimmer,
                    contactShadow = light.contactShadow ? 1u : 0u,
                    renderingLayerMask = light.renderingLayerMask,
                    volumetricScattering = math.max(light.volumetricScattering, 0.0f),
                };

                var shadowData = new ShadowData
                {
                    nearPlane = 0.05f,
                    fadeDistance = 0.0f,
                    lodErrorScale = light.shadowLodErrorScale > 0.0f ? light.shadowLodErrorScale : 1.0f,
                    normalBias = light.normalBias,
                    depthBias = light.depthBias,
                    renderingLayerMask = light.useShadowLayerMask ? light.shadowLayerMask : light.renderingLayerMask,
                };

                var dirRequest = new DirectionalLightRequest
                {
                    light = gpuLight,
                    shadowData = shadowData,
                    shadowSize = light.shadowResolution,
                    pcssBlockerSampleCount = math.clamp(light.pcssBlockerSampleCount, 1u, 64u),
                    pcssFilterSampleCount = math.clamp(light.pcssFilterSampleCount, 1u, 64u),
                    pcssMaxPenumbraSize = math.max(light.pcssMaxPenumbraSize, 0.0f),
                    pcssMaxSamplingDistance = math.max(light.pcssMaxSamplingDistance, 0.0f),
                    pcssMinFilterSizeTexels = math.max(light.pcssMinFilterSizeTexels, 0.0f)
                };

                var addedIndex = (int)payload.AddDirectionalLight(in dirRequest);

                // Luminance calculation: standard Rec. 709 coefficients
                var luminance = (light.color.x * 0.2126f + light.color.y * 0.7152f + light.color.z * 0.0722f) * light.intensity;
                // Shadow casters get priority; among casters, pick highest luminance
                var score = luminance + (isCaster ? 10000.0f : 0.0f);

                if (isCaster && score > bestScore)
                {
                    bestScore = score;
                    primaryIndex = addedIndex;
                }
            }
        }

        payload.SetPrimaryDirectionalLightIndex(primaryIndex);
    }

    private void GatherPunctualLights(scoped in SystemUpdateAPI systemAPI, GhostRenderPayload payload)
    {
        ref var punctualQuery = ref systemAPI.World.ComponentManager.GetEntityQueryReference(_punctualLightQueryID);
        if (!punctualQuery.HasMatchingEntity())
        {
            return;
        }

        var job = new GatherPunctualLightJob
        {
            payload = payload
        };

        punctualQuery.ScheduleChunkParallel(job, 1, parentJob: systemAPI.SelfJobHandle);
    }

    public void Cleanup(scoped in SystemAPI systemAPI)
    {
    }
}
