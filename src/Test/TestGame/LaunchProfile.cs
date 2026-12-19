using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Engine;
using Ghost.Engine.Components;
using Ghost.Engine.Input;
using Ghost.Engine.RenderPipeline;
using Ghost.Engine.ShaderProperties;
using Ghost.Engine.Streaming;
using Ghost.Engine.Systems;
using Ghost.Engine.Utilities;
using Ghost.Engine.Volumes;
using Ghost.Entities;
using Ghost.Graphics.Core;
using Ghost.Graphics.D3D12;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;
using Misaki.HighPerformance.Jobs;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.Mathematics;
using SDL;
using TestGame.Systems;

namespace TestGame;

internal class LaunchProfile : IEngineLaunchProfile, IInputHandler
{
    private World _world = null!;
    private IAssetEntry _prefab = null!;
    private IAssetEntry _floorPrefab = null!;
    private IAssetEntry _skyAsset = null!;
    private Entity _globalVolumeEntity;
    private ExposureMode _exposureMode = ExposureMode.AutomaticHistogram;
    private bool _enableColoredShadows = true;
    private bool _enableFullPostProcess = false;
    private Handle<Material> _dragonMaterialHandle;
    private ResourceManager _resourceManager = null!;

    private readonly GhostRenderPipelineSettings _renderPipelineSettings = new GhostRenderPipelineSettings
    {
        EnableRayTracing = true,
        MaxVisibleMeshletsOnScreen = 2_097_152,
        MeshletLodErrorThreshold = 1.0f,
        InstanceCullingThreshold = 2.0f,
        DirectionalShadowFilteringQuality = ShadowFilteringQuality.High,
        DebugMode = RenderPipelineDebugMode.None,
    };

    public EngineDesc GetEngineDesc()
    {
        return new EngineDesc
        {
            AllocationManagerDesc = AllocationManagerDesc.Default,
            WindowDesc = new WindowDesc
            {
                Width = 2560,
                Height = 1440,
                Title = "TestGame"
            },
            JobSchedulerDesc = new JobSchedulerDesc
            {
                ThreadCount = Environment.ProcessorCount - 2,
                ThreadPriority = ThreadPriority.Normal,
                DependencyChainCapacity = 16384,
            }
        };
    }

    public GraphicsDesc GetGraphicsDesc()
    {
        IGraphicsEngine graphicsEngine;
#if DEBUG
        var enableDebugLayer = true;
#else
        var enableDebugLayer = false;
#endif

        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041, 0))
        {
            graphicsEngine = D3D12GraphicsEngineFactory.Create(new GraphicsEngineDesc(), enableDebugLayer);
        }
        else
        {
            throw new PlatformNotSupportedException("Direct3D 12 is only supported on Windows 10 version 19041 or later.");
        }

        return new GraphicsDesc
        {
            FrameBufferCount = 2,
            GraphicsEngine = graphicsEngine,
            RenderPipelineSettings = _renderPipelineSettings,
        };
    }

    public IContentProvider GetContentProvider()
    {
        return new RuntimeContentProvider("Assets/manifest.json");
    }

    private static float RandomFloat(float min, float max)
    {
        return (float)(Random.Shared.NextSingle() * (max - min) + min);
    }

    public void OnEngineInitialized(EngineCore engine)
    {
        const int entityCapacity = 100;
        const float size = 3.0f;
        const float baseScale = 1.0f;
        const float lightSize = size * 1.0f;
        const int lightCount = 1;

        // Logger.LogFilePath = "C:\\Users\\Misaki\\Downloads\\TestGame.log";

        _world = World.Create(engine.JobScheduler, entityCapacity);
        _resourceManager = engine.RenderEngine.ResourceManager;

        using var scope = AllocationManager.CreateStackScope();
        _world.EntityManager.CreateEntity(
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

        PrefabUtility.Instantiate(_world, _floorPrefab, new float3(0.0f, -3.0f, 0.0f), quaternion.identity, new float3(20.0f, 0.25f, 20.0f));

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
            _dragonMaterialHandle = matHandle;

            engine.RenderEngine.ResourceManager.SetMaterialProperty(matHandle, new GhostStandardLitShaderProperties
            {
                baseColor = float3.one, // new float3(0.95f, 0.2f, 0.2f),
                roughness = 0.08f,
                metallic = 0.0f,
                opacity = 0.75f,
                surfaceType = (uint)MaterialSurfaceType.Opaque,
                chromaticTransmittance = 1u,
                transmittanceColor = new float3(0.92f, 0.12f, 0.12f),
            });

            mat.Release();
        });

        //var dmat = engine.AssetManager.ResolveAsset("Meshes/dragon#Materials/Material_0");

        //Task.Run(async () =>
        //{
        //    while (!dmat.IsLoadingComplete())
        //    {
        //        await Task.Delay(10);
        //    }

        //    if (dmat.State != AssetState.Ready)
        //    {
        //        return;
        //    }

        //    var matHandle = default(Handle<Material>);
        //    dmat.ReadAssetData(ref matHandle);
        //    _dragonMaterialHandle = matHandle;

        //    engine.RenderEngine.ResourceManager.SetMaterialProperty(matHandle, new GhostStandardLitShaderProperties
        //    {
        //        baseColor = float3.one, // new float3(0.95f, 0.2f, 0.2f),
        //        roughness = 0.08f,
        //        metallic = 0.0f,
        //        opacity = 0.75f,
        //        surfaceType = (uint)MaterialSurfaceType.TransparentDepth,
        //        chromaticTransmittance = 1u,
        //        transmittanceColor = new float3(0.92f, 0.12f, 0.12f),
        //    });

        //    dmat.Release();
        //});

        for (var i = 0; i < entityCapacity; i++)
        {
            var position = new float3(RandomFloat(-size, size), RandomFloat(-size, size), RandomFloat(-size, size));
            var rotation = quaternion.EulerXYZ(new float3(RandomFloat(0.0f, math.PI2), RandomFloat(0.0f, math.PI2), RandomFloat(0.0f, math.PI2)));
            var scale = new float3(RandomFloat(baseScale, baseScale * 2.0f), RandomFloat(baseScale, baseScale * 2.0f), RandomFloat(baseScale, baseScale * 2.0f));

            PrefabUtility.Instantiate(_world, _prefab, position, rotation, scale);
        }

        //PrefabUtility.Instantiate(_world, _prefab);

        _world.EntityManager.CreateEntity(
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
            var isSpot = i % 3 != 0;

            _world.EntityManager.CreateEntity(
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
        volumeData.Set(new EnvironmentSettings
        {
            skyType = SkyType.HDRI
        });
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
        volumeData.Set(new VolumetricFogSettings
        {
            enabled = true,
        });

        _globalVolumeEntity = _world.EntityManager.CreateEntity(
            new RenderVolume { renderingLayerMask = RenderingLayerMask.All, isGlobal = true, weight = 1.0f, priority = 1 },
            volumeData);

        _world.AddService<InputProfileDatabase>();

        _world.SystemManager.AddSystem<InputEvaluationSystem>();
        _world.SystemManager.AddSystem<FirstPersonCameraSystem>();
        _world.SystemManager.AddSystem<RenderSystemGroup>();

        _world.AddService(engine.RenderEngine);

        engine.InputManager.RelativeMouseMode = true;
    }

    public void ProcessEvent(SDL_Event e)
    {
        if (e.Type == SDL_EventType.SDL_EVENT_KEY_DOWN && !e.key.repeat)
        {
            if (e.key.key == SDL_Keycode.SDLK_F1)
            {
                _renderPipelineSettings.DebugMode = _renderPipelineSettings.DebugMode == RenderPipelineDebugMode.TileLightHeatmap
                    ? RenderPipelineDebugMode.None
                    : RenderPipelineDebugMode.TileLightHeatmap;
                Logger.Info($"[TestGame] Toggled DebugMode: {_renderPipelineSettings.DebugMode}");
            }
            else if (e.key.key == SDL_Keycode.SDLK_F2)
            {
#pragma warning disable Ghsot501 // Type is for evaluation purposes only and is subject to change or removal in future updates. Suppress this diagnostic to proceed.
                _renderPipelineSettings.DirectLightingMode = _renderPipelineSettings.DirectLightingMode == DirectLightingMode.Standard
                    ? DirectLightingMode.Stochastic
                    : DirectLightingMode.Standard;
#pragma warning restore Ghsot501 // Type is for evaluation purposes only and is subject to change or removal in future updates. Suppress this diagnostic to proceed.
                Logger.Info($"[TestGame] Toggled DirectLightingMode: {_renderPipelineSettings.DirectLightingMode}");
            }
            else if (e.key.key == SDL_Keycode.SDLK_F3)
            {
                _exposureMode = _exposureMode switch
                {
                    ExposureMode.AutomaticHistogram => ExposureMode.Fixed,
                    ExposureMode.Fixed => ExposureMode.UsePhysicalCamera,
                    _ => ExposureMode.AutomaticHistogram,
                };
                ref var volData = ref _world.EntityManager.GetComponent<RenderVolumeDataContainer>(_globalVolumeEntity);
                var settings = ExposureSettings.Default;
                settings.mode = _exposureMode;
                settings.fixedExposure = 12.0f;
                volData.Set(settings);
                Logger.Info($"[TestGame] Toggled ExposureMode: {_exposureMode}");
            }
            else if (e.key.key == SDL_Keycode.SDLK_F4)
            {
                _enableColoredShadows = !_enableColoredShadows;
                ref var volData = ref _world.EntityManager.GetComponent<RenderVolumeDataContainer>(_globalVolumeEntity);
                volData.Set(new ShadowSettings
                {
                    shadowMode = ShadowMode.ShadowMap,
                    maxDistance = 50.0f,
                    enableColoredShadows = _enableColoredShadows,
                });
                Logger.Info($"[TestGame] Toggled EnableColoredShadows: {_enableColoredShadows}");
            }
            else if (e.key.key == SDL_Keycode.SDLK_F5)
            {
                _enableFullPostProcess = !_enableFullPostProcess;
                ref var volData = ref _world.EntityManager.GetComponent<RenderVolumeDataContainer>(_globalVolumeEntity);

                var dof = DepthOfFieldSettings.Default;
                dof.enabled = _enableFullPostProcess;
                dof.mode = DepthOfFieldMode.Manual;
                dof.nearStart = 0.1f;
                dof.nearEnd = 0.8f;
                dof.farStart = 12.0f;
                dof.farEnd = 45.0f;
                volData.Set(dof);

                var mb = MotionBlurSettings.Default;
                mb.enabled = _enableFullPostProcess;
                volData.Set(mb);

                var flare = ScreenSpaceLensFlareSettings.Default;
                flare.enabled = _enableFullPostProcess;
                volData.Set(flare);

                var grading = ColorGradingSettings.Default;
                grading.enabled = _enableFullPostProcess;
                if (_enableFullPostProcess)
                {
                    grading.contrast = 15.0f;
                    grading.temperature = 10.0f;
                    grading.saturation = 10.0f;
                }
                volData.Set(grading);

                var ca = ChromaticAberrationSettings.Default;
                ca.intensity = _enableFullPostProcess ? 0.35f : 0.0f;
                volData.Set(ca);

                var vig = VignetteSettings.Default;
                vig.intensity = _enableFullPostProcess ? 0.35f : 0.0f;
                volData.Set(vig);

                var grain = FilmGrainSettings.Default;
                grain.intensity = _enableFullPostProcess ? 0.25f : 0.0f;
                volData.Set(grain);

                if (_dragonMaterialHandle.IsValid)
                {
                    _resourceManager.SetMaterialSurfaceType(_dragonMaterialHandle, _enableFullPostProcess ? MaterialSurfaceType.TransparentDepth : MaterialSurfaceType.Transparent);
                }

                Logger.Info($"[TestGame] Toggled FullPostProcess (DoF/MB/Flare/LUT/CA/Vignette/Grain/TransparentDepth): {_enableFullPostProcess}");
            }
        }
    }

    public void OnEngineShutdown(EngineCore engine)
    {
        World.Destroy(_world);

        _prefab.Release();
        _floorPrefab.Release();
        _skyAsset.Release();
    }
}
