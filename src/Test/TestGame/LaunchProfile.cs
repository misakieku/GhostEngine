using Ghost.Core;
using Ghost.Engine;
using Ghost.Engine.Input;
using Ghost.Engine.RenderPipeline;
using Ghost.Engine.Streaming;
using Ghost.Engine.Systems;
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

    // Swap between RenderingTestScene, PhysicsTestScene, or any new ITestScene implementation here.
    private readonly ITestScene _scene = new PhysicsTestScene();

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

        engine.SetupDefaultSystemGroups(_world, physicsConfig: _scene.PhysicsConfig);
        _world.SystemManager.GetSystem<PreSimulationSystemGroup>().AddSystem<InputEvaluationSystem>();
        _world.SystemManager.GetSystem<SimulationSystemGroup>().AddSystem<FirstPersonCameraSystem>();

        _scene.Setup(engine, _world);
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
            else
            {
                _scene.OnKeyDown(_engine, _world, e.key.key);
            }
        }
    }

    public void OnEngineShutdown(EngineCore engine)
    {
        World.Destroy(_world);
        _scene.Dispose();
    }
}
