using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Engine;
using Ghost.Engine.Components;
using Ghost.Engine.Input;
using Ghost.Engine.ShaderProperties;
using Ghost.Engine.Streaming;
using Ghost.Engine.Utilities;
using Ghost.Engine.Volumes;
using Ghost.Entities;
using Ghost.Graphics.Core;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.Mathematics;
using SDL;

namespace TestGame.Scenes;

internal sealed class RenderingTestScene : ITestScene
{
    private IAssetEntry? _prefab;
    private IAssetEntry? _floorPrefab;
    private IAssetEntry? _skyAsset;
    private IAssetEntry? _decalAlbedoAsset;
    private IAssetEntry? _decalNormalAsset;

    public int EntityCapacity => 1_000;

    private static float RandomFloat(float min, float max)
    {
        return (float)(Random.Shared.NextSingle() * (max - min) + min);
    }

    public void Setup(EngineCore engine, World world)
    {
        const float size = 10.0f;
        const float baseScale = 1.0f;
        const float lightSize = size * 1.0f;
        const int lightCount = 0;

        world.EntityManager.CreateEntity(
            new Camera
            {
                swapChainIndex = 0,
                depthTarget = Handle<GPUTexture>.Invalid,
                nearClipPlane = 0.01f,
                farClipPlane = 1000.0f,
                focalLength = 20.0f,
                sensorSize = new float2(36.0f, 24.0f),
                iso = 100.0f,
                shutterSpeed = 1.0f / 125.0f,
                aperture = 8.0f,
                gateFit = GateFit.Vertical,
                renderingLayerMask = RenderingLayerMask.All,
            },
            new LocalToWorld
            {
                matrix = float4x4.TRS(new float3(0.0f, 0.0f, -10.0f), quaternion.identity, new float3(1.0f, 1.0f, 1.0f))
            },
            FirstPersonCamera.Default,
            new InputReceiver(InputProfileDatabase.FIRST_PERSON_CAMERA_PROFILE_ID, true),
            default(ActionState));

        _prefab = engine.AssetManager.ResolveAsset("Meshes/dragon");
        _floorPrefab = engine.AssetManager.ResolveAsset("Meshes/cube");

        PrefabUtility.Instantiate(world, _floorPrefab, new float3(0.0f, -3.0f, 0.0f), quaternion.identity, new float3(20.0f, 0.25f, 20.0f));

        // Project a textured decal straight down (+Z local) onto the floor cube top face.
        _decalAlbedoAsset = engine.AssetManager.ResolveAsset("Textures/SurfaceImperfections003_2K-JPG_Color");
        _decalNormalAsset = engine.AssetManager.ResolveAsset("Textures/SurfaceImperfections003_2K-JPG_NormalGL");
        var decalAlbedoHandle = default(Handle<GPUTexture>);
        var decalNormalHandle = default(Handle<GPUTexture>);
        _decalAlbedoAsset.ReadAssetData(ref decalAlbedoHandle);
        _decalNormalAsset.ReadAssetData(ref decalNormalHandle);

        world.EntityManager.CreateEntity(
            Decal.Default with
            {
                size = new float3(4.0f, 4.0f, 2.0f),
                flags = DecalFlags.AffectAlbedo | DecalFlags.AffectNormal | DecalFlags.AffectRoughness | DecalFlags.AffectMetallic | DecalFlags.AffectTransparentOpacity,
                baseColor = new float4(1.0f, 1.0f, 1.0f, 0.85f),
                albedoMap = decalAlbedoHandle,
                normalMap = decalNormalHandle,
                normalScale = 1.5f,
                roughnessScale = 0.25f,
                metallicScale = 0.0f,
                drawDistance = 200.0f,
            },
            new LocalToWorld
            {
                matrix = float4x4.TRS(new float3(0.0f, -2.875f, 0.0f), quaternion.EulerXYZ(math.radians(new float3(90.0f, 0.0f, 0.0f))), float3.one)
            });

        var mat = engine.AssetManager.ResolveAsset("Meshes/cube#Materials/Material_0");
        Task.Run(async () =>
        {
            while (!mat.IsLoadingComplete())
            {
                await Task.Delay(10);
            }

            if (mat.State != AssetState.Ready)
            {
                return;
            }

            var matHandle = default(Handle<Material>);
            mat.ReadAssetData(ref matHandle);

            engine.RenderEngine.ResourceManager.SetMaterialProperty(matHandle, new GhostStandardLitShaderProperties
            {
                baseColor = float3.one,
                roughness = 0.08f,
                metallic = 0.0f,
                opacity = 0.75f,
                surfaceType = (uint)MaterialSurfaceType.Transparent,
                chromaticTransmittance = 1u,
                transmittanceColor = new float3(0.92f, 0.12f, 0.12f),
            });

            mat.Release();
        });

        for (var i = 0; i < EntityCapacity; i++)
        {
            var position = new float3(RandomFloat(-size, size), RandomFloat(-size, size), RandomFloat(-size, size));
            var rotation = quaternion.EulerXYZ(new float3(RandomFloat(0.0f, math.PI2), RandomFloat(0.0f, math.PI2), RandomFloat(0.0f, math.PI2)));
            var scale = new float3(RandomFloat(baseScale, baseScale * 2.0f), RandomFloat(baseScale, baseScale * 2.0f), RandomFloat(baseScale, baseScale * 2.0f));

            PrefabUtility.Instantiate(world, _prefab, position, rotation, scale);
        }

        world.EntityManager.CreateEntity(
            DirectionalLight.Default with
            {
                color = new float3(1.0f, 0.95f, 0.85f),
                sunDiskAngularDiameter = math.radians(0.53f),
                intensity = 100_000.0f,
                shadowResolution = 2048,
                lightingDimmer = 1.0f,
                shadowDimmer = 1.0f,
                diffuseDimmer = 1.0f,
                specularDimmer = 1.0f,
                normalBias = 0.75f,
                depthBias = 0.75f,
                shadowLodErrorScale = 3.0f,
                contactShadow = true,
                renderingLayerMask = RenderingLayerMask.All,
            },
            new LocalToWorld
            {
                matrix = float4x4.TRS(new float3(0.0f, 50.0f, 0.0f), quaternion.EulerXYZ(math.radians(new float3(45.0f, 225.0f, 0.0f))), new float3(1.0f, 1.0f, 1.0f))
            });

        for (var i = 0; i < lightCount; i++)
        {
            var pos = new float3(RandomFloat(-lightSize, lightSize), RandomFloat(-lightSize, lightSize), RandomFloat(-lightSize, lightSize));
            var color = new float3(RandomFloat(0.3f, 1.0f), RandomFloat(0.3f, 1.0f), RandomFloat(0.3f, 1.0f));

            world.EntityManager.CreateEntity(
                new PunctualLight
                {
                    type = PunctualLightType.Point,
                    unit = PunctualLightUnit.Lumen,
                    color = color,
                    shadowResolution = 256,
                    intensity = 55000.0f,
                    range = 15.0f,
                    innerSpotAngle = math.radians(15.0f),
                    outerSpotAngle = math.radians(40.0f),
                    nearPlane = 0.1f,
                    normalBias = 0.75f,
                    depthBias = 0.5f,
                    shadowLodErrorScale = 1.0f,
                    fadeDistance = 1000.0f,
                    shadowFadeDistance = 1000.0f,
                    sourceRadius = 0.025f,
                    lightingDimmer = 1.0f,
                    diffuseDimmer = 1.0f,
                    specularDimmer = 1.0f,
                    shadowDimmer = 1.0f,
                    renderingLayerMask = RenderingLayerMask.All,
                },
                new LocalToWorld
                {
                    matrix = float4x4.TRS(pos, quaternion.EulerXYZ(new float3(RandomFloat(-60.0f, 60.0f), RandomFloat(0.0f, 360.0f), 0.0f)), float3.one)
                });
        }

        _skyAsset = engine.AssetManager.ResolveAsset("Textures/resting_place_4k");
        var skyboxHandle = default(Handle<GPUTexture>);
        _skyAsset.ReadAssetData(ref skyboxHandle);

        var volumeData = new RenderVolumeDataContainer(64);
        volumeData.Set(new EnvironmentSettings { skyType = SkyType.HDRI });
        volumeData.Set(new HDRISettings
        {
            intensity = 2500.0f,
            tint = new float3(1.0f, 1.0f, 1.0f),
            texture = skyboxHandle,
        });
        volumeData.Set(new ExposureSettings
        {
            mode = ExposureMode.AutomaticHistogram,
            fixedExposure = 12.0f,
        });
        volumeData.Set(new ShadowSettings
        {
            shadowMode = ShadowMode.ShadowMap,
            maxDistance = 50.0f,
        });
        volumeData.Set(new RayTracingSettings
        {
            cullMode = RayTracingCullMode.ExtendedFrustum,
            solidAngleThreshold = math.radians(4.0f),
            rayBias = 0.02f,
            distanceRayBias = 0.05f,
        });
        volumeData.Set(new VolumetricFogSettings { enabled = true });

        world.EntityManager.CreateEntity(
            new RenderVolume { renderingLayerMask = RenderingLayerMask.All, isGlobal = true, weight = 1.0f, priority = 1 },
            volumeData);
    }

    public void OnKeyDown(EngineCore engine, World world, SDL_Keycode key)
    {
    }

    public void Dispose()
    {
        _prefab?.Release();
        _floorPrefab?.Release();
        _skyAsset?.Release();
        _decalAlbedoAsset?.Release();
        _decalNormalAsset?.Release();
    }
}
