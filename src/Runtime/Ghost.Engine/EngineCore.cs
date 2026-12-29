using Ghost.Core;
using Ghost.Engine.Animation;
using Ghost.Engine.Audio;
using Ghost.Engine.Components;
using Ghost.Engine.Core;
using Ghost.Engine.Input;
using Ghost.Engine.Physics;
using Ghost.Engine.RenderPipeline;
using Ghost.Engine.Streaming;
using Ghost.Engine.Systems;
using Ghost.Entities;
using Ghost.Graphics;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.Jobs;
using Misaki.HighPerformance.LowLevel.Buffer;
using System.Diagnostics;

namespace Ghost.Engine;

public struct EngineDesc
{
    public required AllocationManagerDesc AllocationManagerDesc
    {
        get; set;
    }

    public required WindowDesc WindowDesc
    {
        get; set;
    }

    public required JobSchedulerDesc JobSchedulerDesc
    {
        get; set;
    }

    public AnimationConfig? AnimationConfig
    {
        get; set;
    }
}

public struct GraphicsDesc
{
    public required uint FrameBufferCount
    {
        get; set;
    }

    public required IGraphicsEngine GraphicsEngine
    {
        get; set;
    }

    public required IRenderPipelineSettings RenderPipelineSettings
    {
        get; set;
    }

    public StreamingSettings? StreamingSettings
    {
        get; set;
    }

    public string? ShaderCacheDirectory
    {
        get; set;
    }

    public IShaderCompilationBridge? ShaderCompilationBridge
    {
        get; set;
    }

    public IRenderLoopCommand[]? PreRenderLoopCommands
    {
        get; set;
    }

    public IRenderLoopCommand[]? PostRenderLoopCommands
    {
        get; set;
    }
}

public sealed partial class EngineCore : IDisposable
{
    private readonly IContentProvider _contentProvider;
    private IRenderPipelineSettings _renderPipelineSettings;

    private readonly JobScheduler _jobScheduler;
    private readonly ResourceStreamingProcessor _streamingProcessor;
    private readonly RenderEngine _renderEngine;
    private readonly AssetManager _assetManager;
    private readonly RawInputManager _inputManager;
    private readonly AnimationService _animationService;
    private readonly PhysicsService _physicsService;
    private readonly AudioService _audioService;

    private readonly Stopwatch _stopwatch;
    private float _lastFrameTime;
    private int _frameIndex;

    public JobScheduler JobScheduler => _jobScheduler;
    public RenderEngine RenderEngine => _renderEngine;
    public IRenderPipelineSettings RenderPipelineSettings => _renderPipelineSettings;

    public AssetManager AssetManager => _assetManager;
    public RawInputManager InputManager => _inputManager;
    public AnimationService AnimationService => _animationService;
    public PhysicsService PhysicsService => _physicsService;
    public AudioService AudioService => _audioService;

    public int FrameIndex => _frameIndex;

    public EngineCore(in JobSchedulerDesc jobSchedulerDesc, in GraphicsDesc renderDesc, IContentProvider contentProvider, AnimationConfig? animationConfig = null)
    {
        _contentProvider = contentProvider;
        _renderPipelineSettings = renderDesc.RenderPipelineSettings;

        var resolvedJobDesc = jobSchedulerDesc;
#if GHOST_ENABLE_PROFILING && MHP_ENABLE_PROFILING
        resolvedJobDesc.Profiler ??= Ghost.Core.Profiling.EngineJobProfiler.Instance;
#endif
        _jobScheduler = new JobScheduler(in resolvedJobDesc);

        var renderingDesc = new RenderEngineDesc
        {
            GraphicsEngine = renderDesc.GraphicsEngine,
            FrameBufferCount = renderDesc.FrameBufferCount,
            ShaderCacheDirectory = renderDesc.ShaderCacheDirectory,
            ShaderCompilationBridge = renderDesc.ShaderCompilationBridge,
        };

        _renderEngine = new RenderEngine(renderingDesc);
        _streamingProcessor = new ResourceStreamingProcessor();

        _assetManager = new AssetManager(_renderEngine, _contentProvider, _streamingProcessor, _jobScheduler, renderingDesc.FrameBufferCount, renderDesc.StreamingSettings);

        var pipeline = renderDesc.RenderPipelineSettings.CreatePipeline(_renderEngine, _assetManager, _jobScheduler);
        _renderEngine.SetRenderPipeline(pipeline);

        _inputManager = new RawInputManager();
        _animationService = new AnimationService(_assetManager.AnimationAssets, animationConfig ?? AnimationConfig.Default, _jobScheduler.WorkerCount);
        _physicsService = new PhysicsService(_jobScheduler);
        _audioService = new AudioService(AudioConfig.Default, _assetManager);
        _stopwatch = new Stopwatch();

        _renderEngine.AddPreRenderLoopCommand(new StreamingCommand(_streamingProcessor), new MeshletStreamingPreCommand(_assetManager.MeshletStreamingManager), new VirtualTexturePreCommand(_assetManager.VirtualTextureStreamingManager));
        _renderEngine.AddPostRenderLoopCommand(new MeshletStreamingPostCommand(_assetManager.MeshletStreamingManager), new VirtualTexturePostCommand(_assetManager.VirtualTextureStreamingManager));

        if (renderDesc.PreRenderLoopCommands is { Length: > 0 } preCommands)
        {
            _renderEngine.AddPreRenderLoopCommand(preCommands);
        }

        if (renderDesc.PostRenderLoopCommands is { Length: > 0 } postCommands)
        {
            _renderEngine.AddPostRenderLoopCommand(postCommands);
        }
    }

    /// <summary>
    /// Registers the 4 parallel DAG frame-phase system groups (<see cref="PreSimulationSystemGroup"/>, <see cref="SimulationSystemGroup"/>,
    /// <see cref="PostSimulationSystemGroup"/>, <see cref="RenderSystemGroup"/>) on <paramref name="world"/> and populates them with essential engine and render pipeline systems.
    /// Pass a non-null <paramref name="physicsConfig"/> to enable physics (e.g., <see cref="PhysicsConfig.Default"/>)
    /// and a non-null <paramref name="audioConfig"/> to enable audio (e.g., <see cref="AudioConfig.Default"/>).
    /// </summary>
    public void SetupDefaultSystemGroups(World world, bool includeStaticTransforms = false, PhysicsConfig? physicsConfig = null, AudioConfig? audioConfig = null)
    {
        var preSim = new PreSimulationSystemGroup();
        var sim = new SimulationSystemGroup();
        var postSim = new PostSimulationSystemGroup();
        var render = new RenderSystemGroup();

        if (physicsConfig is { } resolvedPhysicsConfig)
        {
            _physicsService.RegisterWorld(world, in resolvedPhysicsConfig);
            if (!world.HasService<PhysicsService>())
            {
                world.AddService(_physicsService);
            }

            preSim.AddSystem<PhysicsCleanupSystem>();
            preSim.AddSystem<PhysicsBuildSystem>();
            preSim.AddSystem<PhysicsStepSystem>();
        }

        if (!world.HasService<AnimationService>())
        {
            world.AddService(_animationService);
        }

        postSim.AddSystem<AnimationCleanupSystem>();
        postSim.AddSystem<AnimationBuildSystem>();
        postSim.AddSystem<AnimationEvaluateSystem>();
        postSim.AddSystem<AnimationPostSystem>();
        postSim.AddSystem(new TransformSystem(includeStaticTransforms));

        if (audioConfig is { } resolvedAudioConfig)
        {
            if (!_audioService.IsInitialized)
            {
                _audioService.Initialize(in resolvedAudioConfig);
            }

            if (!world.HasService<AudioService>())
            {
                world.AddService(_audioService);
            }

            postSim.AddSystem<AudioCleanupSystem>();
            postSim.AddSystem<AudioSourceSystem>();
            postSim.AddSystem<AudioListenerSystem>();
            postSim.AddSystem<AudioUpdateSystem>();
        }

        _renderPipelineSettings.AddSystemsToGroup(render);

        world.SystemManager.AddSystem(preSim);
        world.SystemManager.AddSystem(sim);
        world.SystemManager.AddSystem(postSim);
        world.SystemManager.AddSystem(render);
    }

    public void Start()
    {
        _renderEngine.Start();
        _stopwatch.Start();

        EngineProfiler.Stopwatch = _stopwatch;

        foreach (var world in World.GetWorldEnumerator())
        {
            world.AddService(_inputManager);
            if (!world.HasService<AssetManager>())
            {
                world.AddService(_assetManager);
            }
            if (!world.HasService<AnimationService>())
            {
                world.AddService(_animationService);
            }
            if (!world.HasService<PhysicsService>())
            {
                world.AddService(_physicsService);
            }
            if (_audioService.IsInitialized && !world.HasService<AudioService>())
            {
                world.AddService(_audioService);
            }

            world.SystemManager.InitializeAll();
        }
    }

    /// <summary>
    /// Advances the engine by one frame, blocking until the GPU is ready for the current frame slot.
    /// </summary>
    public void Tick()
    {
        EngineProfiler.BeginFrame((ulong)_frameIndex);
        try
        {
            using (EngineProfiler.Scope("EngineCore.WaitForGPUReady"))
            {
                RenderEngine.WaitForGPUReady(_frameIndex);
            }

            TickBody();
        }
        finally
        {
            EngineProfiler.EndFrame();
        }
    }

    /// <summary>
    /// Attempts to advance the engine by one frame without blocking if the current GPU frame slot is still busy.
    /// </summary>
    /// <returns>True if a frame tick was executed, false if the GPU slot was not ready.</returns>
    public bool TryTick()
    {
        if (!RenderEngine.WaitForGPUReady(_frameIndex, 0))
        {
            return false;
        }

        EngineProfiler.BeginFrame((ulong)_frameIndex);
        try
        {
            TickBody();
        }
        finally
        {
            EngineProfiler.EndFrame();
        }

        return true;
    }

    private void TickBody()
    {
        RenderEngine.GetCurrentFramePayload(_frameIndex).BeginRecord();

        var currentTime = (float)_stopwatch.Elapsed.TotalSeconds;
        var deltaTime = currentTime - _lastFrameTime;
        _lastFrameTime = currentTime;

        var time = new TimeData
        {
            FrameIndex = _frameIndex,
            DeltaTime = deltaTime,
            ElapsedTime = currentTime,
        };

        using (EngineProfiler.Scope("EngineCore.SystemsUpdate"))
        {
            foreach (var world in World.GetWorldEnumerator())
            {
                world.SystemManager.UpdateAll(time);
            }
        }

        RenderEngine.SignalCPUReady(_frameIndex++);

        using (EngineProfiler.Scope("EngineCore.PlaybackECB"))
        {
            foreach (var world in World.GetWorldEnumerator())
            {
                world.PlaybackEntityCommandBuffers();
            }
        }

        using (EngineProfiler.Scope("EngineCore.InputEndFrame"))
        {
            _inputManager.EndFrame();
        }

        using (EngineProfiler.Scope("EngineCore.ResetTempAllocators"))
        {
            AllocationManager.ResetTempAllocator();
            TempJobAllocatorManager.AdvanceFrame();
        }
    }

    /// <summary>
    /// Waits for the GPU to go idle, disposes the current render pipeline and per-frame payloads,
    /// swaps in a new pipeline created from <paramref name="newSettings"/>, and resets ECS GPU handles
    /// on all loaded worlds so existing entities re-register automatically on the next frame.
    /// Does NOT destroy scenes or call <see cref="Stop"/>.
    /// </summary>
    public void SwapRenderPipeline(IRenderPipelineSettings newSettings)
    {
        ArgumentNullException.ThrowIfNull(newSettings);

        var newPipeline = newSettings.CreatePipeline(_renderEngine, _assetManager, _jobScheduler);
        _renderEngine.SetRenderPipeline(newPipeline);
        _renderPipelineSettings = newSettings;

        var instanceEntities = new List<Entity>();
        var viewEntities = new List<Entity>();
        var animatorEntities = new List<(Entity Entity, Handle<AnimatorRuntimeSlot> Slot)>();

        foreach (var world in World.GetWorldEnumerator())
        {
            instanceEntities.Clear();
            viewEntities.Clear();
            animatorEntities.Clear();

            var em = world.EntityManager;
            var cm = world.ComponentManager;

            var instQueryId = QueryBuilder.New().WithAll<GPUInstanceRef>().Build(world);
            ref var instQuery = ref cm.GetEntityQueryReference(instQueryId);
            foreach (var chunk in instQuery.GetChunkIterator())
            {
                var refs = chunk.GetComponentData<GPUInstanceRef>();
                var entities = chunk.GetEntities();
                for (var i = 0; i < chunk.EntityCount; i++)
                {
                    _renderEngine.ResourceManager.ReleaseMaterialPalette(refs[i].materialPalette);
                    instanceEntities.Add(entities[i]);
                }
            }

            var viewQueryId = QueryBuilder.New().WithAll<GPUViewRef>().Build(world);
            ref var viewQuery = ref cm.GetEntityQueryReference(viewQueryId);
            foreach (var chunk in viewQuery.GetChunkIterator())
            {
                var entities = chunk.GetEntities();
                for (var i = 0; i < chunk.EntityCount; i++)
                {
                    viewEntities.Add(entities[i]);
                }
            }

            var animQueryId = QueryBuilder.New().WithAll<AnimatorRef>().Build(world);
            ref var animQuery = ref cm.GetEntityQueryReference(animQueryId);
            foreach (var chunk in animQuery.GetChunkIterator())
            {
                var refs = chunk.GetComponentData<AnimatorRef>();
                var entities = chunk.GetEntities();
                for (var i = 0; i < chunk.EntityCount; i++)
                {
                    var slotHandle = refs[i].runtimeSlotGeneration != 0
                        ? new Handle<AnimatorRuntimeSlot>(refs[i].runtimeSlotId, refs[i].runtimeSlotGeneration)
                        : Handle<AnimatorRuntimeSlot>.Invalid;
                    animatorEntities.Add((entities[i], slotHandle));
                }
            }

            for (var i = 0; i < instanceEntities.Count; i++)
            {
                em.RemoveComponent<GPUInstanceRef>(instanceEntities[i]);
            }

            for (var i = 0; i < viewEntities.Count; i++)
            {
                em.RemoveComponent<GPUViewRef>(viewEntities[i]);
            }

            for (var i = 0; i < animatorEntities.Count; i++)
            {
                var (entity, slotHandle) = animatorEntities[i];
                _animationService.ReleaseEntitySlot(world, entity, slotHandle);
                em.RemoveComponent<AnimatorRef>(entity);
            }
        }
    }

    public void Stop()
    {
        _stopwatch.Stop();
        _renderEngine.Stop();

        foreach (var world in World.GetWorldEnumerator())
        {
            SceneManager.DestroyAllScenesInWorld(world);
            world.SystemManager.CleanupAll();
        }
    }

    public void Dispose()
    {
        TempJobAllocatorManager.Dispose();
        EngineProfiler.Stopwatch = null;

        _renderEngine.ReleasePipeline();

        _audioService.Dispose();
        _animationService.Dispose();
        _physicsService.Dispose();
        _inputManager.Dispose();
        _assetManager.Dispose();
        _renderEngine.Dispose();
        _jobScheduler.Dispose();
    }
}
