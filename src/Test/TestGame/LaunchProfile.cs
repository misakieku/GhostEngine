using Ghost.Core;
using Ghost.Engine;
using Ghost.Engine.Audio;
using Ghost.Engine.Components;
using Ghost.Engine.Input;
using Ghost.Engine.RenderPipeline;
using Ghost.Engine.Streaming;
using Ghost.Engine.Systems;
using Ghost.Engine.Volumes;
using Ghost.Entities;
using Ghost.Graphics.D3D12;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.Jobs;
using Misaki.HighPerformance.LowLevel.Buffer;
using SDL;
using TestGame.Scenes;
using TestGame.Systems;

namespace TestGame;

internal class LaunchProfile : IEngineLaunchProfile, IInputHandler
{
    private EngineCore _engine = null!;
    private World _world = null!;
    private EngineWindow? _window;
    private Identifier<EntityQuery> _volumeQueryId;
    private ShadowMode _currentShadowMode = ShadowMode.ShadowMap;

    private static readonly RenderPipelineDebugMode[] s_debugModes = Enum.GetValues<RenderPipelineDebugMode>();
    private static readonly ShadowMode[] s_shadowModes = Enum.GetValues<ShadowMode>();

    // Swap between RenderingTestScene, PhysicsTestScene, AnimationTestScene, or any new ITestScene implementation here.
    private readonly ITestScene _scene = new RenderingTestScene();

    private readonly GhostRenderPipelineSettings _renderPipelineSettings = new GhostRenderPipelineSettings
    {
        EnableRayTracing = true,
        MaxVisibleMeshletsOnScreen = 2_097_152 * 2,
        MeshletLodErrorThreshold = 1.0f,
        InstanceCullingThreshold = 1.0f,
        AnimationCullingThreshold = 1.0f,
        DirectionalShadowFilteringQuality = ShadowFilteringQuality.High,
        DebugMode = RenderPipelineDebugMode.None,
        ForceSoftwareRayTracing = true,
#pragma warning disable Ghsot501 // Type is for evaluation purposes only and is subject to change or removal in future updates. Suppress this diagnostic to proceed.
        DirectLightingMode = DirectLightingMode.Standard
#pragma warning restore Ghsot501 // Type is for evaluation purposes only and is subject to change or removal in future updates. Suppress this diagnostic to proceed.
    };

    public EngineDesc GetEngineDesc()
    {
        Logger.LogFilePath = "C:\\Users\\Misaki\\Downloads\\TestGame.log";

        return new EngineDesc
        {
            AllocationManagerDesc = AllocationManagerDesc.Default,
            WindowDesc = new WindowDesc
            {
                Width = 1280,
                Height = 720,
                Title = "TestGame"
            },
            JobSchedulerDesc = new JobSchedulerDesc
            {
                ThreadCount = 1,
                ThreadPriority = ThreadPriority.Normal,
                DependencyChainCapacity = 16384,
            }
        };
    }

    public GraphicsDesc GetGraphicsDesc()
    {
        IGraphicsEngine graphicsEngine;
#if DEBUG
        var enableDebugLayer = false;
#else
        var enableDebugLayer = false;
#endif

        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041, 0))
        {
            graphicsEngine = D3D12GraphicsEngineFactory.Create(new GraphicsEngineDesc(), enableDebugLayer);
        }
        else
        {
            throw new PlatformNotSupportedException("DirectX 12 is only supported on Windows 10 version 19041 or later.");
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

    public void OnEngineInitialized(EngineCore engine)
    {
        _engine = engine;
        _world = World.Create(engine.JobScheduler, _scene.EntityCapacity);
        _world.AddService<InputProfileDatabase>();
        _world.AddService(engine.RenderEngine);

        engine.SetupDefaultSystemGroups(_world, physicsConfig: _scene.PhysicsConfig, audioConfig: AudioConfig.Default);
        _world.SystemManager.GetSystem<PreSimulationSystemGroup>().AddSystem<InputEvaluationSystem>();
        _world.SystemManager.GetSystem<SimulationSystemGroup>().AddSystem<FirstPersonCameraSystem>();

        _scene.Setup(engine, _world);
        engine.InputManager.RelativeMouseMode = true;

        _volumeQueryId = QueryBuilder.New()
            .WithAll<RenderVolume>()
            .WithAllRW<RenderVolumeDataContainer>()
            .Build(_world);

        SyncCurrentShadowModeFromVolume();
        UpdateWindowTitle();
    }

    public void OnWindowCreated(EngineWindow window)
    {
        _window = window;
        UpdateWindowTitle();
    }

    public void ProcessEvent(SDL_Event e)
    {
        if (e.Type == SDL_EventType.SDL_EVENT_KEY_DOWN && !e.key.repeat)
        {
            var isShiftDown = (e.key.mod & SDL_Keymod.SDL_KMOD_SHIFT) != 0;
            if (e.key.key == SDL_Keycode.SDLK_F1)
            {
                CycleDebugMode(isShiftDown ? -1 : 1);
            }
            else if (e.key.key == SDL_Keycode.SDLK_F2)
            {
#pragma warning disable Ghsot501 // Type is for evaluation purposes only and is subject to change or removal in future updates. Suppress this diagnostic to proceed.
                _renderPipelineSettings.DirectLightingMode = _renderPipelineSettings.DirectLightingMode == DirectLightingMode.Standard
                    ? DirectLightingMode.Stochastic
                    : DirectLightingMode.Standard;
#pragma warning restore Ghsot501 // Type is for evaluation purposes only and is subject to change or removal in future updates. Suppress this diagnostic to proceed.
                Logger.Info($"[TestGame] Toggled DirectLightingMode: {_renderPipelineSettings.DirectLightingMode}");
                UpdateWindowTitle();
            }
            else if (e.key.key == SDL_Keycode.SDLK_F3)
            {
                CycleShadowMode(isShiftDown ? -1 : 1);
            }
            else
            {
                _scene.OnKeyDown(_engine, _world, e.key.key);
            }
        }
    }

    private void CycleDebugMode(int direction)
    {
        var currentIndex = Array.IndexOf(s_debugModes, _renderPipelineSettings.DebugMode);
        if (currentIndex < 0)
        {
            currentIndex = 0;
        }

        var nextIndex = (currentIndex + direction + s_debugModes.Length) % s_debugModes.Length;
        _renderPipelineSettings.DebugMode = s_debugModes[nextIndex];
        Logger.Info($"[TestGame] DebugMode: {_renderPipelineSettings.DebugMode}");
        UpdateWindowTitle();
    }

    private void CycleShadowMode(int direction)
    {
        var currentIndex = Array.IndexOf(s_shadowModes, _currentShadowMode);
        if (currentIndex < 0)
        {
            currentIndex = 0;
        }

        var nextIndex = (currentIndex + direction + s_shadowModes.Length) % s_shadowModes.Length;
        _currentShadowMode = s_shadowModes[nextIndex];

        ref var query = ref _world.ComponentManager.GetEntityQueryReference(_volumeQueryId);
        foreach (var chunk in query.GetChunkIterator())
        {
            var volumes = chunk.GetComponentData<RenderVolume>();
            var containers = chunk.GetComponentDataRW<RenderVolumeDataContainer>();
            for (var i = 0; i < chunk.EntityCount; i++)
            {
                if (!volumes[i].isGlobal)
                {
                    continue;
                }

                ref var container = ref containers[i];
                var shadowSettings = container.TryGet<ShadowSettings>(out var existing) ? existing : ShadowSettings.Default;
                shadowSettings.shadowMode = _currentShadowMode;
                container.Set(in shadowSettings);
            }
        }

        Logger.Info($"[TestGame] ShadowMode: {_currentShadowMode}");
        UpdateWindowTitle();
    }

    private void SyncCurrentShadowModeFromVolume()
    {
        ref var query = ref _world.ComponentManager.GetEntityQueryReference(_volumeQueryId);
        foreach (var chunk in query.GetChunkIterator())
        {
            var volumes = chunk.GetComponentData<RenderVolume>();
            var containers = chunk.GetComponentData<RenderVolumeDataContainer>();
            for (var i = 0; i < chunk.EntityCount; i++)
            {
                if (volumes[i].isGlobal && containers[i].TryGet<ShadowSettings>(out var existing) && existing.shadowMode.HasValue)
                {
                    _currentShadowMode = existing.shadowMode.Value;
                    return;
                }
            }
        }
    }

    private void UpdateWindowTitle()
    {
        _window?.SetTitle($"TestGame | Shadow: {_currentShadowMode} | Debug: {_renderPipelineSettings.DebugMode} | Lighting: {_renderPipelineSettings.DirectLightingMode}");
    }

    public void OnEngineShutdown(EngineCore engine)
    {
        World.Destroy(_world);
        _scene.Dispose();

        Logger.Impl.Flush();
    }
}
