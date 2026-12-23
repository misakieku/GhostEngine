using Ghost.Core;
using Ghost.Engine;
using Ghost.Engine.Components;
using Ghost.Engine.Input;
using Ghost.Engine.Physics;
using Ghost.Engine.Streaming;
using Ghost.Engine.Utilities;
using Ghost.Engine.Volumes;
using Ghost.Entities;
using Ghost.Graphics.Core;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.Mathematics;
using SDL;

namespace TestGame.Scenes;

internal sealed class PhysicsTestScene : ITestScene
{
    private IAssetEntry? _cubePrefab;
    private IAssetEntry? _skyAsset;

    public int EntityCapacity => 256;
    public PhysicsConfig? PhysicsConfig => Ghost.Engine.Physics.PhysicsConfig.Default;

    public void Setup(EngineCore engine, World world)
    {
        var em = world.EntityManager;

        em.CreateEntity(
            new Camera
            {
                swapChainIndex = 0,
                depthTarget = Handle<GPUTexture>.Invalid,
                nearClipPlane = 0.01f,
                farClipPlane = 1000.0f,
                focalLength = 24.0f,
                sensorSize = new float2(36.0f, 24.0f),
                iso = 100.0f,
                shutterSpeed = 1.0f / 125.0f,
                aperture = 8.0f,
                gateFit = GateFit.Vertical,
                renderingLayerMask = RenderingLayerMask.All,
            },
            new LocalToWorld
            {
                matrix = float4x4.TRS(new float3(0.0f, 4.0f, -14.0f), quaternion.EulerXYZ(math.radians(new float3(12.0f, 0.0f, 0.0f))), float3.one)
            },
            FirstPersonCamera.Default,
            new InputReceiver(InputProfileDatabase.FIRST_PERSON_CAMERA_PROFILE_ID, true),
            default(ActionState));

        _cubePrefab = engine.AssetManager.ResolveAsset("Meshes/cube");

        // Static floor: cube.obj spans [-1, 1], so scale (20, 0.5, 20) at y = -0.5 puts the top surface at y = 0.
        var floorResult = PrefabUtility.Instantiate(world, _cubePrefab, new float3(0.0f, -0.5f, 0.0f), quaternion.identity, new float3(20.0f, 0.5f, 20.0f));
        if (floorResult.IsSuccess)
        {
            em.AddComponent(floorResult.Value, PhysicsCollider.Box(float3.one, layer: PhysicsLayer.Static));
            em.AddComponent(floorResult.Value, default(StaticTransform));
        }

        // Stack a small pyramid of dynamic cubes.
        const int baseWidth = 5;
        const float halfSize = 0.5f;
        const float spacing = 1.05f;

        for (var row = 0; row < baseWidth; row++)
        {
            var countInRow = baseWidth - row;
            var startX = -((countInRow - 1) * spacing) * 0.5f;
            var y = halfSize + row * (halfSize * 2.0f + 0.02f);

            for (var col = 0; col < countInRow; col++)
            {
                SpawnDynamicCube(world, new float3(startX + col * spacing, y, 0.0f), quaternion.identity, new float3(halfSize));
            }
        }

        // Drop one rotated cube from above to knock the stack on startup.
        SpawnDynamicCube(world, new float3(0.0f, 8.0f, 0.0f), quaternion.EulerXYZ(new float3(0.3f, 0.5f, 0.2f)), new float3(0.75f), mass: 4.0f);

        em.CreateEntity(
            DirectionalLight.Default with
            {
                color = new float3(1.0f, 0.95f, 0.85f),
                sunDiskAngularDiameter = math.radians(0.53f),
                intensity = 100_000.0f,
                shadowResolution = 2048,
                contactShadow = true,
                renderingLayerMask = RenderingLayerMask.All,
            },
            new LocalToWorld
            {
                matrix = float4x4.TRS(new float3(0.0f, 50.0f, 0.0f), quaternion.EulerXYZ(math.radians(new float3(45.0f, 225.0f, 0.0f))), float3.one)
            });

        _skyAsset = engine.AssetManager.ResolveAsset("Textures/resting_place_4k");
        var skyboxHandle = default(Handle<GPUTexture>);
        _skyAsset.ReadAssetData(ref skyboxHandle);

        var volumeData = new RenderVolumeDataContainer(64);
        volumeData.Set(new EnvironmentSettings { skyType = SkyType.HDRI });
        volumeData.Set(new HDRISettings
        {
            intensity = 2500.0f,
            tint = float3.one,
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

        em.CreateEntity(
            new RenderVolume { renderingLayerMask = RenderingLayerMask.All, isGlobal = true, weight = 1.0f, priority = 1 },
            volumeData);
    }

    public void OnKeyDown(EngineCore engine, World world, SDL_Keycode key)
    {
        if (key == SDL_Keycode.SDLK_SPACE && _cubePrefab != null)
        {
            var jitterX = (Random.Shared.NextSingle() - 0.5f) * 2.0f;
            var jitterZ = (Random.Shared.NextSingle() - 0.5f) * 2.0f;
            var rot = quaternion.EulerXYZ(new float3(Random.Shared.NextSingle() * math.PI, Random.Shared.NextSingle() * math.PI, 0.0f));
            SpawnDynamicCube(world, new float3(jitterX, 10.0f, jitterZ), rot, new float3(0.5f), mass: 2.0f);
        }
    }

    private void SpawnDynamicCube(World world, float3 position, quaternion rotation, float3 scale, float mass = 1.0f)
    {
        if (_cubePrefab == null)
        {
            return;
        }

        var result = PrefabUtility.Instantiate(world, _cubePrefab, position, rotation, scale);
        if (result.IsFailure)
        {
            return;
        }

        var em = world.EntityManager;
        var entity = result.Value;
        em.AddComponent(entity, PhysicsCollider.Box(float3.one, layer: PhysicsLayer.Dynamic));
        em.AddComponent(entity, PhysicsBody.Dynamic(mass: mass));
        em.AddComponent(entity, default(PhysicsVelocity));
    }

    public void Dispose()
    {
        _cubePrefab?.Release();
        _skyAsset?.Release();
    }
}
