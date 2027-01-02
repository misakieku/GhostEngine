using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Engine.Streaming;
using Ghost.Engine.Utilities;
using Ghost.Engine.Volumes;
using Ghost.Graphics;
using Ghost.Graphics.Core;
using Ghost.Graphics.RenderGraphModule;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.Jobs;
using Misaki.HighPerformance.Mathematics;
using Misaki.HighPerformance.Mathematics.Geometry;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.Engine.RenderPipeline;

internal unsafe partial class GhostRenderPipeline : IRenderPipeline
{
    [GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/GhostRenderPipeline.hlsl")]
    private struct PipelineConstants
    {
        public const uint DWORDS_PER_TILE = 32u;
        public const uint MAX_LIGHTS_PER_TILE = 63u;
        public const uint CLUSTER_SLICE_COUNT = 24u;
        public const uint MAX_CLUSTER_LIGHT_INDICES = 4u * 1024u * 1024u;
        public const uint MAX_CLUSTER_DECAL_INDICES = 2u * 1024u * 1024u;
    }

    private struct HardwareFeatureSettings
    {
        public bool useRayTracing;
        public RayTracingBackendMode rtBackend;
    }

    private struct FrameBufferDesc
    {
        public uint frameIndex;
        public uint sceneBuffer;
        public uint punctualLightsBuffer;
        public uint punctualLightCount;
        public uint areaLightCount;
        public uint directionalLightBuffer;
        public uint directionalLightCount;
        public int primaryDirectionalLightIndex;
        public uint pagePoolBuffer;
        public uint pageTableBuffer;
        public uint vtTableBuffer;
        public uint vtTableCount;
        public uint vtIndirectionBuffer;
        public uint vtIndirectionCount;
        public uint vtMinMipBuffer;
        public uint vtTouchedBitmaskUav;
        public uint activeInstanceIndicesBuffer;
        public uint skinInstanceBuffer;
        public uint bonePaletteBuffer;
        public uint decalsBuffer;
        public uint decalCount;
    }

    private ref struct ViewBufferDesc
    {
        public uint2 screenSize;
        public float4 scaleBias;

        public float4x4 viewMatrix;
        public float4x4 projMatrix;
        public float4x4 viewProjMatrix;
        public float4x4 unjitteredViewProjMatrix;
        public Frustum frustum;
        public float2 currentJitterUV;
        public uint renderingLayerMask;
        public float4 heightFogParams;

        public ref float4x4 prevVP;
        public ref float3 prevCameraPos;
        public ref float2 prevJitterUV;
    }

    private struct HzbContext
    {
        public Identifier<RGTexture> texture;
        public uint2 size;
        public uint mipCount;
    }

    private static readonly PipelineKeyword s_kwDirectLightingStandard = PipelineKeywordRegistry.GetOrRegister("_DIRECTLIGHTING_STANDARD");
    private static readonly PipelineKeyword s_kwDirectLightingStochastic = PipelineKeywordRegistry.GetOrRegister("_DIRECTLIGHTING_STOCHASTIC");
    private static readonly PipelineKeyword s_kwShadowShadowMapLow = PipelineKeywordRegistry.GetOrRegister("_SHADOW_SHADOWMAP_LOW");
    private static readonly PipelineKeyword s_kwShadowShadowMapHigh = PipelineKeywordRegistry.GetOrRegister("_SHADOW_SHADOWMAP_HIGH");
    private static readonly PipelineKeyword s_kwShadowRayTraced = PipelineKeywordRegistry.GetOrRegister("_SHADOW_RAYTRACED");
    private static readonly PipelineKeyword s_kwShadowVirtualShadowMap = PipelineKeywordRegistry.GetOrRegister("_SHADOW_VIRTUALSHADOWMAP");
    private static readonly PipelineKeyword s_kwColoredShadow = PipelineKeywordRegistry.GetOrRegister("COLORED_SHADOW");
    private static readonly PipelineKeyword s_kwRtBackendHw = PipelineKeywordRegistry.GetOrRegister("_RT_BACKEND_HW");
    private static readonly PipelineKeyword s_kwRtBackendSw = PipelineKeywordRegistry.GetOrRegister("_RT_BACKEND_SW");

    private readonly RenderEngine _renderEngine;
    private readonly AssetManager _assetManager;
    private readonly JobScheduler _jobScheduler;
    private readonly GhostRenderPipelineSettings _settings;

    private readonly GPUSceneResource _gpuSceneResource;
    private readonly MeshPipelineResource _meshPipelineResource;
    private readonly MaterialPipelineResource _materialPipelineResource;
    private readonly LightingPipelineResource _lightingPipelineResource;
    private readonly PostProcessPipelineResource _postProcessPipelineResource;
    private readonly OitPipelineResource _oitPipelineResource;
    private readonly VsmPipelineResource _vsmPipelineResource;
    private readonly RayTracingPipelineResource _rayTracingPipelineResource;

    private readonly GPUScene _gpuScene;
    private readonly GPUSkinManager _gpuSkinManager;
    private readonly GPUViewManager _gpuViewManager;
    private readonly RayTracingManager _rayTracingManager;
    private readonly PunctualShadowCache _punctualShadowCache;
    private readonly List<Handle<Graphics.Core.Mesh>> _streamedMeshesScratch = new();

    private HardwareFeatureSettings _hardwareFeatures;

    private bool _disposed;
    private int _lastRenderRequestCount = -1;
    private uint _lastInstanceCount = uint.MaxValue;

    public GPUScene GPUScene => _gpuScene;
    internal GPUSkinManager GPUSkinManager => _gpuSkinManager;
    public GPUViewManager GPUViewManager => _gpuViewManager;
    internal GhostRenderPipelineSettings Settings => _settings;

    public GhostRenderPipeline(RenderEngine renderEngine, AssetManager assetManager, JobScheduler jobScheduler, GhostRenderPipelineSettings settings)
    {
        _renderEngine = renderEngine;
        _assetManager = assetManager;
        _jobScheduler = jobScheduler;
        _settings = settings;

        _hardwareFeatures = ValidateRequiredGPUFeatures(renderEngine.GraphicsEngine.Device);

        _gpuSceneResource = new GPUSceneResource(assetManager);
        _meshPipelineResource = new MeshPipelineResource(assetManager);
        _materialPipelineResource = new MaterialPipelineResource(assetManager);
        _lightingPipelineResource = new LightingPipelineResource(assetManager);
        _postProcessPipelineResource = new PostProcessPipelineResource(assetManager);
        _oitPipelineResource = new OitPipelineResource(assetManager);
        _vsmPipelineResource = new VsmPipelineResource(assetManager);
        _rayTracingPipelineResource = new RayTracingPipelineResource(assetManager);

        _gpuScene = new GPUScene(renderEngine.GraphicsEngine.ResourceAllocator, renderEngine.GraphicsEngine.ResourceDatabase, settings.MaxVisibleMeshletsOnScreen / 64);
        _gpuSkinManager = new GPUSkinManager(renderEngine.GraphicsEngine.ResourceAllocator, renderEngine.GraphicsEngine.ResourceDatabase);
        _gpuViewManager = new GPUViewManager(renderEngine.GraphicsEngine.ResourceAllocator, renderEngine.GraphicsEngine.ResourceDatabase, renderEngine.GraphicsEngine.PipelineLibrary, renderEngine.ResourceManager, renderEngine.ShaderLibrary);

        IRayTracingBackend rtBackend = _hardwareFeatures.rtBackend == RayTracingBackendMode.Hardware
            ? new HardwareRayTracingBackend(renderEngine.GraphicsEngine.Device, renderEngine.GraphicsEngine.ResourceAllocator, renderEngine.GraphicsEngine.ResourceDatabase, renderEngine.ResourceManager, jobScheduler)
            : new SoftwareRayTracingBackend(renderEngine.GraphicsEngine.ResourceAllocator, renderEngine.GraphicsEngine.ResourceDatabase, renderEngine.ResourceManager, jobScheduler, _rayTracingPipelineResource);
        _rayTracingManager = new RayTracingManager(rtBackend, renderEngine.GraphicsEngine.ResourceAllocator, renderEngine.GraphicsEngine.ResourceDatabase, renderEngine.ResourceManager, _rayTracingPipelineResource);

        _punctualShadowCache = new PunctualShadowCache(renderEngine.GraphicsEngine.ResourceAllocator, renderEngine.GraphicsEngine.ResourceDatabase, settings.ShadowAtlasResolution);

        _gpuSceneResource.Resolve();
        _meshPipelineResource.Resolve();
        _materialPipelineResource.Resolve();
        _lightingPipelineResource.Resolve();
        _postProcessPipelineResource.Resolve();
        _oitPipelineResource.Resolve();
        _vsmPipelineResource.Resolve();
        _rayTracingPipelineResource.Resolve();

        InitializeCulling(renderEngine, assetManager);
        InitializeVisibility(renderEngine, assetManager);
        InitializeClassification(renderEngine, assetManager);
        InitializeDeferredTexturing(renderEngine);
        InitializeOit();
        InitializeDebugViews();
#if GHOST_EDITOR
        InitializePicking(assetManager);
        InitializeGizmos(assetManager);
#endif
    }

    private HardwareFeatureSettings ValidateRequiredGPUFeatures(IRenderDevice renderDevice)
    {
        var settings = new HardwareFeatureSettings
        {
            useRayTracing = _settings.EnableRayTracing
        };

        var supported = renderDevice.DeviceFeture.SupportedFeatures;
        if (!supported.HasFlag(FeatureSupport.MeshShaders))
        {
            throw new PlatformNotSupportedException("Mesh shaders are not supported on this device. GhostRenderPipeline requires mesh shader support.");
        }

        if (!supported.HasFlag(FeatureSupport.BindlessResources))
        {
            throw new PlatformNotSupportedException("Bindless resources are not supported on this device. GhostRenderPipeline requires bindless resource support.");
        }

        if (!supported.HasFlag(FeatureSupport.Int64Atomics))
        {
            throw new PlatformNotSupportedException("Int64 atomics are not supported on this device. GhostRenderPipeline requires Int64 atomics support.");
        }

        if (!supported.HasFlag(FeatureSupport.Int64AtomicsOnTypedResources))
        {
            throw new PlatformNotSupportedException("Int64 atomics on typed resources are not supported on this device. GhostRenderPipeline requires Int64 atomics on typed resources support.");
        }

        if (!supported.HasFlag(FeatureSupport.WorkGraphs))
        {
            throw new PlatformNotSupportedException("Work graphs are not supported on this device. GhostRenderPipeline requires work graphs support.");
        }

        if (_settings.EnableRayTracing)
        {
            if (_settings.ForceSoftwareRayTracing)
            {
                Logger.Info("Ray tracing backend forced to Software (SW HLBVH).");
                settings.rtBackend = RayTracingBackendMode.Software;
            }
            else if (supported.HasFlag(FeatureSupport.RayTracing))
            {
                settings.rtBackend = RayTracingBackendMode.Hardware;
            }
            else
            {
                Logger.Warning("Hardware ray tracing is not supported on this device. Falling back to Software (SW HLBVH) ray tracing.");
                settings.rtBackend = RayTracingBackendMode.Software;
            }
        }
        else
        {
            settings.rtBackend = RayTracingBackendMode.Hardware;
        }

        return settings;
    }

    public IRenderPayload CreatePayload()
    {
        return new GhostRenderPayload(this);
    }


    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool IsRTEnabled(in ShadowSettings shadowSettings)
    {
        if (!_hardwareFeatures.useRayTracing)
        {
            return false;
        }

#pragma warning disable Ghsot501 // Type is for evaluation purposes only and is subject to change or removal in future updates. Suppress this diagnostic to proceed.
        return _settings.DirectLightingMode == DirectLightingMode.Stochastic ||
            shadowSettings.shadowMode == ShadowMode.RayTraced;
#pragma warning restore Ghsot501 // Type is for evaluation purposes only and is subject to change or removal in future updates. Suppress this diagnostic to proceed.
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool AnyViewUsesRT(GhostRenderPayload ghostPayload)
    {
        if (!_hardwareFeatures.useRayTracing)
        {
            return false;
        }

#pragma warning disable Ghsot501 // Type is for evaluation purposes only and is subject to change or removal in future updates. Suppress this diagnostic to proceed.
        if (_settings.DirectLightingMode == DirectLightingMode.Stochastic)
        {
            return true;
        }
#pragma warning restore Ghsot501 // Type is for evaluation purposes only and is subject to change or removal in future updates. Suppress this diagnostic to proceed.

        var requests = ghostPayload.RenderRequests;
        for (var i = 0; i < requests.Length; i++)
        {
            var shadowSettings = ghostPayload.GetViewVolumeData<ShadowSettings>(requests[i].viewId);
            ModifyVolumeSettings(ref shadowSettings);
            if (shadowSettings.shadowMode == ShadowMode.RayTraced)
            {
                return true;
            }
        }

        return false;
    }

    public void RecordPrelude(scoped in RenderContext ctx, ICommandBuffer commandBuffer, int frameIndex, IRenderPayload payload)
    {
        var ghostPayload = (GhostRenderPayload)payload;

        ctx.ResourceManager.UploadMaterials(ctx, commandBuffer);
        ctx.ResourceManager.UploadMaterialPaletteData(ctx, commandBuffer);

        // Update GPU scene instance buffer and double-buffered skinning palettes once per frame prelude
        UpdateGPUScene(ctx, commandBuffer, ghostPayload);
        _gpuSkinManager.UploadSkinUpdates(commandBuffer, ctx.ResourceManager, ghostPayload);

        _streamedMeshesScratch.Clear();
        _assetManager.MeshletStreamingManager.ConsumeUploadedMeshes(_streamedMeshesScratch);
        if (_streamedMeshesScratch.Count > 0)
        {
            _punctualShadowCache.OnMeshesStreamed(ctx.ResourceManager, CollectionsMarshal.AsSpan(_streamedMeshesScratch));
        }

        if (_hardwareFeatures.useRayTracing)
        {
            _streamedMeshesScratch.Clear();
            _assetManager.MeshletStreamingManager.ConsumeInvalidatedMeshes(_streamedMeshesScratch);
            if (_streamedMeshesScratch.Count > 0)
            {
                _rayTracingManager.OnMeshesInvalidated(CollectionsMarshal.AsSpan(_streamedMeshesScratch));
            }

            // Do zero RT work when no view uses ray tracing; pending static BLASes stay queued and build within per-frame budget once RT is enabled.
            if (AnyViewUsesRT(ghostPayload))
            {
                _rayTracingManager.PrepareInstanceMetadata(in ctx, commandBuffer);
                _rayTracingManager.BuildPendingBlas(in ctx, commandBuffer);
                _rayTracingManager.UpdateSkinnedBlas(in ctx, commandBuffer, _gpuSkinManager);
            }
        }
    }

    private Identifier<RGTexture> AddCullingAndVbufferPasses(RenderGraph rg, uint instanceCount, HzbContext hzbContext, uint sceneBuffer, Identifier<RGBuffer> streamingRequests, Identifier<RGBuffer> streamingRequestsBitmask, Identifier<RGBuffer> residencyTouchBitmask)
    {
        var currentVisBuffer = Identifier<RGTexture>.Invalid;

        // Pass 1: Early-Z Hierarchical Meshlet Culling

        AddMeshletCullPass1(rg, hzbContext, instanceCount, streamingRequests, streamingRequestsBitmask, residencyTouchBitmask,
            out var unbinnedMeshlets0, out var occludedMeshlets, out var counterBuffer);

        AddPrepareIndirectArgsPass(rg, counterBuffer, 0, out var indirectArg0, out var binOffsets0, out var binScatterCounters0);
        var visibleMeshlets0 = AddScatterMeshletsPass(rg, unbinnedMeshlets0, binScatterCounters0, counterBuffer, indirectArg0, 0);
        AddVisibilityBufferPass(rg, visibleMeshlets0, binOffsets0, indirectArg0, 0, sceneBuffer, ref currentVisBuffer);
        AddSoftwareRasterizerPass(rg, visibleMeshlets0, binOffsets0, indirectArg0, currentVisBuffer);
        AddBuildHZBPasses(rg, currentVisBuffer, hzbContext);

        // Pass 2: Late-Z Meshlet Culling

        var unbinnedMeshlets1 = AddMeshletCullPass2(rg, occludedMeshlets, counterBuffer, indirectArg0, hzbContext);

        AddPrepareIndirectArgsPass(rg, counterBuffer, 1, out var indirectArg1, out var binOffsets1, out var binScatterCounters1);
        var visibleMeshlets1 = AddScatterMeshletsPass(rg, unbinnedMeshlets1, binScatterCounters1, counterBuffer, indirectArg1, 1);
        AddVisibilityBufferPass(rg, visibleMeshlets1, binOffsets1, indirectArg1, 1, sceneBuffer, ref currentVisBuffer);

        // Export stable depth ONCE at the end of geometry passes
        var depthtexture = AddExportVisibilityDepthPass(rg, currentVisBuffer);
        AddBuildHZBPasses(rg, currentVisBuffer, hzbContext);

        var visData = new GeometryVisibilityData
        {
            visBuffer = currentVisBuffer,
            visibleMeshlets0 = visibleMeshlets0,
            visibleMeshlets1 = visibleMeshlets1,
            binOffsets0 = binOffsets0,
            indirectArg0 = indirectArg0,
            swArgsOffset = CullCommon.GetPass1SwIndirectOffset(GetMaxCullVariants())
        };

        rg.Blackboard.Add(ref visData);

        return depthtexture;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Halton(uint index, uint radix)
    {
        var result = 0.0f;
        var fraction = 1.0f / radix;
        while (index > 0u)
        {
            result += (index % radix) * fraction;
            index /= radix;
            fraction /= radix;
        }

        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float2 ComputeTaaJitterPixels(ulong frameNumber, in TaaSettings taaSettings)
    {
        var defaults = TaaSettings.Default;
        if (!taaSettings.enabled.GetValueOrDefault(defaults.enabled!.Value))
        {
            return float2.zero;
        }

        var jitterScale = math.clamp(taaSettings.jitterScale.GetValueOrDefault(defaults.jitterScale!.Value), 0.0f, 1.0f);
        if (jitterScale <= 0.0f)
        {
            return float2.zero;
        }

        var sampleIdx = (uint)(frameNumber % 16ul) + 1u;
        return new float2(Halton(sampleIdx, 2u) - 0.5f, Halton(sampleIdx, 3u) - 0.5f) * jitterScale;
    }

    public Result ExecuteGraph(scoped in ResourceContext ctx, int frameIndex, ulong frameNumber, IRenderPayload payload, in RenderGraphExecutionContext executionContext)
    {
        var ghostPayload = (GhostRenderPayload)payload;
        if (_lastRenderRequestCount != ghostPayload.RenderRequests.Length || _lastInstanceCount != ghostPayload.InstanceCount)
        {
            _lastRenderRequestCount = ghostPayload.RenderRequests.Length;
            _lastInstanceCount = ghostPayload.InstanceCount;
        }

        if (ghostPayload.RenderRequests.Length == 0)
        {
            return Result.Success();
        }

        using var frameData = SetUpFrame(ctx, ghostPayload, (uint)frameIndex);

        _punctualShadowCache.BeginFrame(frameNumber);
        BeginVsmFrame();

        for (var requestIndex = 0; requestIndex < ghostPayload.RenderRequests.Length; requestIndex++)
        {
            ref readonly var request = ref ghostPayload.RenderRequests[requestIndex];
            using var renderView = new RenderViewData(_renderEngine.SwapChainManager, ctx.ResourceDatabase, in request, new ResourceBarrierData(BarrierLayout.Common, BarrierAccess.Common, BarrierSync.AllShading));

            // View setup

            // TODO: Dynamic resolution. For now, we just use the render view's screen size as the viewport size.
            var viewPort = new ViewportState(renderView.ScreenSize.x, renderView.ScreenSize.y, renderView.ScreenSize.x, renderView.ScreenSize.y);
            var viewContext = _gpuViewManager.GetView(request.viewId);
            viewContext.Initialize(viewPort.Size);

            // Upload ViewData (Reversed-Z: near=1.0, far=0.0)
            ref readonly var taaSettings = ref ghostPayload.GetViewVolumeData<TaaSettings>(request.viewId);
            var taaEnabled = _postProcessPipelineResource.taaResolveShader.IsValid && taaSettings.enabled.GetValueOrDefault(TaaSettings.Default.enabled!.Value);
            var pcssJitterFrameIndex = taaEnabled ? (uint)frameNumber : 0u;
            var jitterPixels = _postProcessPipelineResource.taaResolveShader.IsValid
                ? ComputeTaaJitterPixels(frameNumber, in taaSettings)
                : float2.zero;
            var currentJitterUV = new float2(jitterPixels.x / viewPort.Size.x, jitterPixels.y / viewPort.Size.y);

            RenderPipelineUtility.GetVPMatricesReversedZ(in request, viewPort.Size, jitterPixels, out var viewMatrix, out var projMatrix, out var unjitteredProjMatrix);

            var viewProjMatrix = math.mul(projMatrix, viewMatrix);
            var unjitteredViewProjMatrix = math.mul(unjitteredProjMatrix, viewMatrix);
            var frustum = Frustum.Create(unjitteredViewProjMatrix, float3.zero, request.view.localToWorld.c2.xyz, request.view.nearClipPlane, request.view.farClipPlane);

            var shadowSettings = ghostPayload.GetViewVolumeData<ShadowSettings>(request.viewId);
            ModifyVolumeSettings(ref shadowSettings);

            var enableColoredShadow = IsColoredShadowActive(ghostPayload, in shadowSettings);
            var viewKeywords = BuildViewKeywords(shadowSettings, enableColoredShadow);

#if GHOST_EDITOR
            PollCompletedPickingForView(viewContext, request.viewId, frameIndex);
#endif

            var renderGraph = viewContext.RenderGraph;

            renderGraph.BeginRecord(viewKeywords);

            _meshPipelineResource.EnsureWorkGraphProgram(_renderEngine, _assetManager, viewKeywords);
            if (shadowSettings.shadowMode == ShadowMode.VirtualShadowMap)
            {
                _vsmPipelineResource.EnsureWorkGraphProgram(_renderEngine, _assetManager, viewKeywords);
            }

            var colorTarget = renderGraph.ImportTexture(renderView.ColorTexture, renderView.Barrier, renderView.Barrier, hasSideEffects: true);
            var hzbHistory = viewContext.GetOrCreateResource<HzbViewResource, HzbViewResource.Desc>(new HzbViewResource.Desc
            {
                renderSize = viewPort.ActualSize
            });

            var historyHzb = renderGraph.ImportTexture(hzbHistory.Texture, ResourceBarrierData.Common, ResourceBarrierData.Common);
            var streamingRequests = renderGraph.ImportBuffer(_assetManager.MeshletStreamingManager.StreamingRequestsGpuBuffer, ResourceBarrierData.UnorderedAccess, ResourceBarrierData.UnorderedAccess);
            var streamingRequestsBitmask = renderGraph.ImportBuffer(_assetManager.MeshletStreamingManager.StreamingRequestsBitmaskGpuBuffer, ResourceBarrierData.UnorderedAccess, ResourceBarrierData.UnorderedAccess);
            var residencyTouchBitmask = renderGraph.ImportBuffer(_assetManager.MeshletStreamingManager.ResidencyTouchBitmaskGpuBuffer, ResourceBarrierData.UnorderedAccess, ResourceBarrierData.UnorderedAccess);

            var hzbContext = new HzbContext
            {
                texture = historyHzb,
                size = hzbHistory.HzbSize,
                mipCount = hzbHistory.HzbMipCount
            };

            // Render Graph Passes

            RTSceneResources rtScene = new RTSceneResources { activeBackend = _hardwareFeatures.rtBackend };
            if (IsRTEnabled(shadowSettings))
            {
                ref readonly var rtBuildVolume = ref ghostPayload.GetViewVolumeData<RayTracingSettings>(request.viewId);
                var buildSettings = new RTSceneBuildSettings
                {
                    frustum = frustum,
                    cameraPosition = request.view.localToWorld.c3.xyz,
                    cameraRotation = request.view.localToWorld.GetRotation(),
                    cullMode = rtBuildVolume.cullMode.GetValueOrDefault(),
                    sphereCullDistance = rtBuildVolume.sphereCullDistance.GetValueOrDefault(),
                    solidAngleThreshold = rtBuildVolume.solidAngleThreshold.GetValueOrDefault()
                };
                var maxTraceRayCount = viewPort.Size.x * viewPort.Size.y;
                rtScene = _rayTracingManager.AddBuildTLASPass(renderGraph, in buildSettings, ghostPayload.InstanceCount, maxTraceRayCount);
            }

            // Geometry & Visibility passes
            var depthTexture = AddCullingAndVbufferPasses(renderGraph, ghostPayload.InstanceCount, hzbContext, _gpuScene.SceneBufferSrvIndex, streamingRequests, streamingRequestsBitmask, residencyTouchBitmask);
            AddTransparentCullingPasses(renderGraph, hzbContext, ghostPayload.InstanceCount, streamingRequests, streamingRequestsBitmask, residencyTouchBitmask);
#if GHOST_EDITOR
            AddPickingPassesIfRequested(renderGraph, viewContext, ghostPayload, request.viewId, frameIndex, _renderEngine.MaxFrameLatency, depthTexture, viewPort.Size);
#endif

            // Tile Classification & Deferred Texturing
            AddTileClassificationPass(renderGraph, viewPort.Size);
            AddClusterDecalCullingPass(renderGraph, viewPort.Size);
            var gbuffer = AddDeferredTexturingPass(renderGraph);
            var tileLightList = AddTileLightCullingPass(renderGraph, depthTexture, viewPort.Size);
            AddClusterLightCullingPass(renderGraph, viewPort.Size);
            var gbufferData = new GBufferPassData
            {
                gbuffer = gbuffer,
                tileLightList = tileLightList
            };

            renderGraph.Blackboard.Add(ref gbufferData);

            // Screen-Space Indirect Lighting (GTAO)
            AddScreenSpaceAoPasses(renderGraph, viewContext, ghostPayload, request.viewId, depthTexture, viewPort.Size, (uint)frameNumber);

            // Exposure & Sky Preparation
            var persistentViewStateBuffer = renderGraph.ImportBuffer(_gpuViewManager.PersistentViewStateBuffer, ResourceBarrierData.Common, ResourceBarrierData.Common);
            var exposureHistoryValid = viewContext.isExposureInitialized;
            var exposureMode = AddPrepareExposurePass(renderGraph, viewContext, in request, ghostPayload, persistentViewStateBuffer);

            // Shadow Passes
            var screenSpaceDirectionalShadow = Identifier<RGTexture>.Invalid;
#pragma warning disable Ghsot501 // Type is for evaluation purposes only and is subject to change or removal in future updates. Suppress this diagnostic to proceed.
            if (_hardwareFeatures.useRayTracing && _settings.DirectLightingMode == DirectLightingMode.Stochastic)
#pragma warning restore Ghsot501 // Type is for evaluation purposes only and is subject to change or removal in future updates. Suppress this diagnostic to proceed.
            {
                var desc = new RisViewResource.Desc
                {
                    renderSize = viewPort.ActualSize
                };

                var risHistory = viewContext.GetOrCreateResource<RisViewResource, RisViewResource.Desc>(in desc);
                ref readonly var rtSettings = ref ghostPayload.GetViewVolumeData<RayTracingSettings>(request.viewId);
                ref readonly var contactShadowSettings = ref ghostPayload.GetViewVolumeData<ContactShadowSettings>(request.viewId);
                AddRisPasses(renderGraph, risHistory, depthTexture, hzbContext, in rtScene, persistentViewStateBuffer, viewPort.Size,
                    (uint)frameNumber, request.viewId, in rtSettings, in contactShadowSettings);
            }
            else // FPTL
            {
                AddShadowPasses(renderGraph, ctx, in request, in frustum, in projMatrix, ghostPayload, frameData.punctualLights, shadowSettings, depthTexture, viewPort.Size.y, enableColoredShadow, pcssJitterFrameIndex, streamingRequests, streamingRequestsBitmask, residencyTouchBitmask);
                VsmViewResource? vsmResource = null;
                if (shadowSettings.shadowMode == ShadowMode.VirtualShadowMap)
                {
                    var vsmDesc = new VsmViewResource.Desc
                    {
                        maxPhysicalPages = _settings.VsmMaxPhysicalPages,
                        clipmapLevelCount = _settings.VsmClipmapLevelCount,
                        enableSeparateStaticDynamic = _settings.VsmEnableSeparateStaticDynamic,
                        enableReceiverMask = _settings.VsmEnableReceiverMask
                    };

                    vsmResource = viewContext.GetOrCreateResource<VsmViewResource, VsmViewResource.Desc>(in vsmDesc);
                    AddVsmPasses(renderGraph, ctx, in request, ghostPayload, vsmResource, depthTexture, shadowSettings, pcssJitterFrameIndex, streamingRequests, streamingRequestsBitmask, residencyTouchBitmask);
                }

                screenSpaceDirectionalShadow = AddScreenSpaceDirectionalShadowPass(renderGraph, ghostPayload, depthTexture, hzbContext, request.viewId, enableColoredShadow, vsmResource, viewPort.Size, (uint)frameNumber);
            }

            // Sky, SSR & Lighting
            AddSsrPasses(renderGraph, viewContext, ghostPayload, request.viewId, hzbContext, depthTexture, persistentViewStateBuffer, viewPort.Size, (uint)frameNumber);
            var skyContext = PrepareSky(renderGraph, viewContext, in request, ghostPayload, persistentViewStateBuffer);
            AddVolumetricFogPasses(renderGraph, viewContext, in request, ghostPayload, persistentViewStateBuffer, hzbContext, (uint)frameNumber, viewPort.Size);
            var litColor = AddDeferredLightingPass(renderGraph, ghostPayload, in skyContext, persistentViewStateBuffer, hzbContext, depthTexture,
                screenSpaceDirectionalShadow, request.viewId);

            AddSkyPass(renderGraph, in skyContext, litColor, depthTexture, request.viewId);
            var fogTransmittance = AddVolumetricFogCompositePass(renderGraph, in skyContext, persistentViewStateBuffer, request.viewId, litColor, depthTexture);
            AddBuildLitColorPyramidPass(renderGraph, ghostPayload, request.viewId, litColor, fogTransmittance.IsValid);
            AddVolumetricFogMultipleScatteringPass(renderGraph, litColor, fogTransmittance);
            var postProcessDepth = AddOitPasses(renderGraph, request.viewId, ghostPayload, in skyContext, persistentViewStateBuffer, litColor, depthTexture, hzbContext,
                gbuffer.MotionVectors, viewPort.Size);
            AddExtractPrevHdrColorPass(renderGraph, viewContext, ghostPayload, request.viewId, litColor, viewPort.Size);
            AddExtractPrevSsrDepthAndHzbPasses(renderGraph, viewContext, ghostPayload, request.viewId, postProcessDepth, depthTexture, viewPort.Size);

            // Auto Exposure & Post-Processing
            if (exposureMode == ExposureMode.AutomaticHistogram)
            {
                AddAutoExposurePasses(renderGraph, ghostPayload, persistentViewStateBuffer, litColor, request.viewId, exposureHistoryValid);
            }

            viewContext.isExposureInitialized = true;

            var needsDither = request.swapChainIndex >= 0
                || renderView.ColorFormat is TextureFormat.B8G8R8A8_UNorm or TextureFormat.R8G8B8A8_UNorm or TextureFormat.R8G8B8A8_SRGB;

            var post = AddPostProcessPass(renderGraph, viewContext, in request, ghostPayload, viewPort.Size, request.viewId, litColor, postProcessDepth,
                gbuffer.MotionVectors, persistentViewStateBuffer, frameNumber, needsDither);

            post = AddDebugViewPass(renderGraph, post, depthTexture, viewPort.Size);

            // Presentation
            var blitDitherScale = needsDither ? 1.0f / 255.0f : 0.0f;
            renderGraph.AddBlitPass(post, colorTarget, _meshPipelineResource.blitShader, false, blitDitherScale, (uint)frameNumber);

#if GHOST_EDITOR
            AddSelectionOutlinePasses(renderGraph, ctx, ghostPayload, colorTarget, depthTexture);
            if (ghostPayload.EnableGizmos)
            {
                AddEditorGizmosPasses(renderGraph, ctx, ghostPayload, colorTarget, depthTexture, in unjitteredViewProjMatrix);
            }
#endif

            var compileResult = renderGraph.Compile(viewPort, RGFlags.Default);
            if (compileResult.IsFailure)
            {
                return Result.Failure($"Render graph compilation failed: {compileResult.Error}");
            }

            if (viewContext.prevViewProjMatrix.Equals(float4x4.zero))
            {
                viewContext.prevViewProjMatrix = unjitteredViewProjMatrix;
                viewContext.prevCameraPosition = request.view.localToWorld.c3.xyz;
                viewContext.prevJitterUV = currentJitterUV;
            }

            ref readonly var fogSettings = ref ghostPayload.GetViewVolumeData<VolumetricFogSettings>(request.viewId);
            var heightFogParams = ResolveHeightFogParams(in fogSettings, request.view.nearClipPlane, request.view.farClipPlane);

            var viewBufferDesc = new ViewBufferDesc
            {
                screenSize = viewPort.Size,
                scaleBias = compileResult.Value.ScaleBias,
                viewMatrix = viewMatrix,
                projMatrix = projMatrix,
                viewProjMatrix = viewProjMatrix,
                unjitteredViewProjMatrix = unjitteredViewProjMatrix,
                frustum = frustum,
                currentJitterUV = currentJitterUV,
                renderingLayerMask = request.view.renderingLayerMask,
                heightFogParams = heightFogParams,
                prevCameraPos = ref viewContext.prevCameraPosition,
                prevVP = ref viewContext.prevViewProjMatrix,
                prevJitterUV = ref viewContext.prevJitterUV,
            };

            var viewBuffer = CreateViewDataBuffer(ctx, request, viewBufferDesc);

            renderGraph.SetFrameBuffer(frameData.frameBuffer);
            renderGraph.SetViewBuffer(viewBuffer);

            var executeResult = renderGraph.Execute(executionContext, compileResult.Value, RGFlags.Default);
            if (executeResult.IsFailure)
            {
                return Result.Failure($"Render graph execution failed: {executeResult.Error}");
            }
        }

        EndVsmFrame();
        _gpuViewManager.EndFrame();

        return Result.Success();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        DisposeCulling();
        DisposeVisibility();
        DisposeClassification();
        DisposeDeferredTexturing();
        DisposeOit();
        DisposeVsm();
#if GHOST_EDITOR
        DisposePicking();
        DisposeGizmos();
#endif

        _gpuSceneResource.Dispose();
        _meshPipelineResource.Dispose();
        _materialPipelineResource.Dispose();
        _lightingPipelineResource.Dispose();
        _postProcessPipelineResource.Dispose();
        _oitPipelineResource.Dispose();
        _vsmPipelineResource.Dispose();
        _rayTracingPipelineResource.Dispose();

        _gpuScene.Dispose();
        _gpuSkinManager.Dispose();
        _gpuViewManager.Dispose();
        _rayTracingManager.Dispose();
        _punctualShadowCache.Dispose();
    }
}
