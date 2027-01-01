using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Engine.Streaming;
using Ghost.Engine.Systems;
using Ghost.Entities;
using Ghost.Graphics;
using Misaki.HighPerformance.Jobs;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;

namespace Ghost.Engine.RenderPipeline;

[GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/GhostRenderPipeline.hlsl")]
public enum RenderPipelineDebugMode : uint
{
    None,
    // Visibility & Geometry stage
    Meshlet,
    MeshletLod,
    Primitive,
    InstanceId,
    HwVsSwRaster,
    EarlyZVsLateZ,
    Depth,
    // Classification stage
    TileClassification,
    // Light grid stage
    TileLightHeatmap,
    ClusterLightHeatmap,
    // GBuffer stage
    Albedo,
    WorldNormal,
    Roughness,
    Metallic,
    MaterialAO,
    Emissive,
    ShadingModel,
    MotionVectors,
    // Screen-space stage
    ScreenSpaceAO,
    Ssr,
    // VSM post-process overlays
    VsmPageStateHeatmap,
    VsmClipmapLevels,
    VsmStaticDynamicLayer,
    VsmReceiverMask,
    VsmInvalidation,
}

public enum DirectLightingMode : uint
{
    /// <summary>
    /// Standard direct lighting mode using FPTL.
    /// </summary>
    Standard,
    /// <summary>
    /// Stochastic direct lighting mode using RIS.
    /// </summary>
    /// <remarks>
    /// Experimental: This mode is currently under development and may not be stable. It is not recommended for production use.
    /// Currently this only work on opque surfaces with no alpha clipping.
    /// </remarks>
    [Experimental("Ghsot501", Message = "Stochastic direct lighting current still in development and should not be used in production.")]
    // Stochastic lighting currently works so bad on alpha clipped surfaces and transparent surfaces.
    // For alpha clipped surfaces, we can use the alpha data from gbuffer to skip the first hit and continue tracing.
    // But for those alpha clipped surfaces outside the screen, the only solution is to trace the first hit using inline ray tracing and evaluate the alpha using ahs.
    // For transparent surfaces, there is no clean solution yet. Voxelized the transparent surfaces cause bad shading and no specular highlight.
    // Using world probes to store the sh and light direction can give use the approximated lighting and a single specular highlight.
    // For volumetric fog, we can use a voxel grid probes to store the sh and sample when evaluating the fog.
    // And as we can see, opaque, alpha clipped, transparent and volumetric fog all have different solutions. There is no clean general solution that can handle all of them.
    // So we will only support opaque surfaces for now plus alpha clipped surfaces in the future. Leaving the transparent surfaces and volumetric fog to standard direct lighting mode.
    Stochastic,
}

public enum ShadowFilteringQuality : uint
{
    /// <summary>
    /// Standard PCF 5x5 shadow filtering.
    /// </summary>
    Low,
    /// <summary>
    /// High-quality PCSS directional shadow filtering with distance-dependent penumbra.
    /// </summary>
    High,
}

public class GhostRenderPipelineSettings : IRenderPipelineSettings
{
    [HideInInspector]
    public RenderPipelineDebugMode DebugMode { get; set; } = RenderPipelineDebugMode.None;

    /// <summary>
    /// Maximum number of visible meshlets on screen. Default is 2,097,152 (2^21). Maximum is 16,777,216 (2^24). Acceptable range is 1,024 to 8,388,608.
    /// </summary>
    /// <remarks>
    /// This value controls the maximum number of meshlets that can be visible on screen at any given time. Adjust this value based on performance and visual quality requirements.
    /// If the number of visible meshlets exceeds this limit, some meshlets may be culled or not rendered and cause visual artifacts. It is recommended to set this value based on the expected scene complexity and the capabilities of the target hardware.
    /// </remarks>
    [InspectorGroup("Virtual Geometry")]
    [Min(1024)]
    [Max(8_388_608)]
    [Tooltip("Maximum number of visible meshlets on screen (1,024 to 8,388,608).")]
    public uint MaxVisibleMeshletsOnScreen
    {
        get;
        init => field = Math.Clamp(value, 1024u, 8_388_608u);
    } = 2_097_152;

    /// <summary>
    /// Enables or disables ray tracing support in the render pipeline. Default is false.
    /// Automatically selects hardware DXR when supported and falls back to software BVH ray tracing otherwise.
    /// </summary>
    [InspectorGroup("Ray Tracing")]
    [Tooltip("Enables ray tracing (hardware DXR with software BVH fallback).")]
    public bool EnableRayTracing
    {
        get;
        init;
    } = false;

    /// <summary>
    /// Forces the software BVH ray tracing backend even when hardware DXR is supported. Intended for parity testing and profiling.
    /// </summary>
    [InspectorGroup("Ray Tracing")]
    [Tooltip("Forces the software BVH ray tracing backend even when hardware DXR is supported.")]
    public bool ForceSoftwareRayTracing
    {
        get;
        init;
    } = false;

    /// <summary>
    /// Enables or disables HDR output support in the render pipeline. Default is false.
    /// </summary>
    [InspectorGroup("Output")]
    [Tooltip("Enables HDR output support (WIP).")]
    public bool EnableHDROutput // TODO: Currently do nothing.
    {
        get;
        init;
    } = false;

    /// <summary>
    /// Resolution of the shadow atlas for punctual lights (point and spot lights). Default is 4096. Acceptable range is 512 to 8192.
    /// </summary>
    [InspectorGroup("Lighting & Shadows")]
    [Min(512)]
    [Max(8192)]
    [Tooltip("Shadow atlas resolution for point and spot lights (rounded up to power of two, 512 to 8192).")]
    public uint ShadowAtlasResolution
    {
        get;
        set => field = Math.Clamp(BitOperations.RoundUpToPowerOf2(value), 512u, 8192u); // Clamp between 512 and 8192
    } = 4096;

    /// <summary>
    /// Target screen-space pixel error threshold for meshlet DAG LOD refinement. Default is 2.0f. Acceptable range is 0.5f to 10.0f.
    /// </summary>
    /// <remarks>
    /// This value controls the level of detail for meshlet rendering. A lower value results in higher detail (more meshlets), while a higher value results in lower detail (fewer meshlets). Adjust this value based on performance and visual quality requirements.
    /// </remarks>
    [InspectorGroup("Virtual Geometry")]
    [Slider(0.5, 10.0)]
    [Tooltip("Target screen-space pixel error threshold for meshlet DAG LOD refinement.")]
    public float MeshletLodErrorThreshold
    {
        get;
        set => field = Math.Clamp(value, 0.5f, 10.0f);
    } = 2.0f;

    /// <summary>
    /// The screen percentage threshold for instance culling. Default is 2.0f. Acceptable range is 0.1f to 10.0f.
    /// </summary>
    /// <remarks>
    /// This value controls the threshold for culling instances based on their size in screen-percentage. A higher value results in more aggressive culling (fewer instances rendered), while a lower value results in less aggressive culling (more instances rendered). Adjust this value based on performance and visual quality requirements.
    /// </remarks>
    
    // TODO: Maybe we can replace the culled instance with voxel or billboard rather than dissapearing them completely.
    [InspectorGroup("Virtual Geometry")]
    [Slider(0.1, 10.0)]
    [Tooltip("Screen percentage threshold for culling small instances.")]
    public float InstanceCullingThreshold
    {
        get;
        set => field = Math.Clamp(value, 0.1f, 10.0f);
    } = 2.0f;

    /// <summary>
    /// The direct lighting mode to use for rendering. Default is Standard.
    /// </summary>
    [InspectorGroup("Lighting & Shadows")]
    [Tooltip("Direct lighting evaluation mode (Stochastic requires Ray Tracing).")]
    public DirectLightingMode DirectLightingMode
    {
        get;
        set
        {
#pragma warning disable Ghsot501 // Type is for evaluation purposes only and is subject to change or removal in future updates. Suppress this diagnostic to proceed.
            if (!EnableRayTracing && value == DirectLightingMode.Stochastic)
            {
                Logger.Warning("DirectLightingMode is set to Stochastic, but ray tracing is disabled. Skipping.");
                return;
            }
#pragma warning restore Ghsot501 // Type is for evaluation purposes only and is subject to change or removal in future updates. Suppress this diagnostic to proceed.

            field = value;
        }
    } = DirectLightingMode.Standard;

    /// <summary>
    /// Shadow filtering quality for directional shadow maps. Default is Low (PCF 5x5).
    /// </summary>
    [InspectorGroup("Lighting & Shadows")]
    [Tooltip("Filtering quality for directional shadow maps (Low = PCF 5x5, High = PCSS).")]
    public ShadowFilteringQuality DirectionalShadowFilteringQuality
    {
        get;
        set;
    } = ShadowFilteringQuality.Low;

    /// <summary>
    /// Enable Adaptive Volumetric Blended Order-Independent Transparency (AVBOIT).
    /// </summary>
    [InspectorGroup("Transparency (OIT)")]
    [Tooltip("Enables Adaptive Volumetric Blended Order-Independent Transparency (AVBOIT).")]
    public bool EnableOit
    {
        get;
        set;
    } = true;

    /// <summary>
    /// Physical depth slice count for the OIT 3D extinction and transmittance LUT volumes. Default is 64. Acceptable range is 16 to 256.
    /// </summary>
    [InspectorGroup("Transparency (OIT)")]
    [Slider(16, 256)]
    [Tooltip("Physical depth slice count for the OIT 3D extinction and transmittance LUT volumes.")]
    public uint OitPhysicalSliceCount
    {
        get;
        set => field = Math.Clamp(value, 16u, 256u);
    } = 64u;

    /// <summary>
    /// Maximum virtual depth slices used before adaptive compaction. Default is 2048. Acceptable range is 512 to 8192.
    /// </summary>
    [InspectorGroup("Transparency (OIT)")]
    [Min(512)]
    [Max(8192)]
    [Tooltip("Maximum virtual depth slices used before adaptive compaction (512 to 8192).")]
    public uint OitMaxVirtualSliceCount
    {
        get;
        set => field = Math.Clamp(value, 512u, 8192u);
    } = 2048u;

    /// <summary>
    /// Screen-space pixel size of each volumetric fog froxel cell in X and Y. Default is 8. Acceptable range is 4 to 16.
    /// </summary>
    [InspectorGroup("Volumetric Fog")]
    [Slider(4, 16)]
    [Tooltip("Screen-space pixel size of each volumetric fog froxel cell in X and Y.")]
    public uint VolumetricFogTileSize
    {
        get;
        set => field = Math.Clamp(value, 4u, 16u);
    } = 8u;

    /// <summary>
    /// Number of depth slices in the volumetric fog froxel grid. Default is 64. Acceptable range is 32 to 128.
    /// </summary>
    [InspectorGroup("Volumetric Fog")]
    [Slider(32, 128)]
    [Tooltip("Number of depth slices in the volumetric fog froxel grid.")]
    public uint VolumetricFogSliceCount
    {
        get;
        set => field = Math.Clamp(value, 32u, 128u);
    } = 64u;

    /// <summary>
    /// The screen percentage threshold for animation and skinning culling. Default is 2.0f. Acceptable range is 0.0f to 10.0f (0 disables culling).
    /// </summary>
    [InspectorGroup("Virtual Geometry")]
    [Slider(0.0, 10.0)]
    [Tooltip("Screen percentage threshold for animation and skinning culling (0 disables culling).")]
    public float AnimationCullingThreshold
    {
        get;
        set => field = Math.Clamp(value, 0.0f, 10.0f);
    } = 2.0f;

    /// <summary>
    /// Maximum number of physical 128x128 pages allocated for Virtual Shadow Maps. Default is 4096 (256 MB per R32 layer). Acceptable range is 1024 to 8192.
    /// </summary>
    [InspectorGroup("Virtual Shadow Maps")]
    [Min(1024)]
    [Max(8192)]
    [Tooltip("Maximum physical 128x128 pages allocated for Virtual Shadow Maps (1024 to 8192).")]
    public uint VsmMaxPhysicalPages
    {
        get;
        set => field = Math.Clamp(value, 1024u, 8192u);
    } = 4096u;

    /// <summary>
    /// Number of directional clipmap levels for Virtual Shadow Maps. Default is 16. Acceptable range is 8 to 22.
    /// </summary>
    [InspectorGroup("Virtual Shadow Maps")]
    [Slider(8, 22)]
    [Tooltip("Number of directional clipmap levels for Virtual Shadow Maps.")]
    public uint VsmClipmapLevelCount
    {
        get;
        set => field = Math.Clamp(value, 8u, 22u);
    } = 16u;

    /// <summary>
    /// World-space extent (in meters) covered by the finest directional clipmap level. Default is 16.0f.
    /// </summary>
    [InspectorGroup("Virtual Shadow Maps")]
    [Slider(1.0, 64.0)]
    [Tooltip("World-space extent (in meters) covered by the finest directional clipmap level.")]
    public float VsmClipmapFirstLevelExtent
    {
        get;
        set => field = Math.Clamp(value, 1.0f, 64.0f);
    } = 16.0f;

    /// <summary>
    /// Separates static and dynamic geometry into distinct Virtual Shadow Map caching layers. Default is true.
    /// </summary>
    [InspectorGroup("Virtual Shadow Maps")]
    [Tooltip("Separates static and dynamic geometry into distinct VSM caching layers.")]
    public bool VsmEnableSeparateStaticDynamic
    {
        get;
        set;
    } = true;

    /// <summary>
    /// Tracks per-page camera receiver masks to skip unreceived Virtual Shadow Map invalidations and rasterization. Default is true.
    /// </summary>
    [InspectorGroup("Virtual Shadow Maps")]
    [Tooltip("Tracks per-page camera receiver masks to skip unreceived VSM invalidations and rasterization.")]
    public bool VsmEnableReceiverMask
    {
        get;
        set;
    } = true;

    /// <summary>
    /// Includes entities tagged with <see cref="Components.StaticTransform"/> in GPU instance update sync (intended for editor mode). Default is false.
    /// </summary>
    [HideInInspector]
    public bool IncludeStaticTransforms { get; init; } = false;

    public IRenderPipeline CreatePipeline(RenderEngine renderEngine, AssetManager assetManager, JobScheduler jobScheduler)
    {
        return new GhostRenderPipeline(renderEngine, assetManager, jobScheduler, this);
    }

    public void AddSystemsToGroup(SystemGroup renderSystemGroup)
    {
        renderSystemGroup.AddSystem<RemoveGPUInstanceSystem>();
        renderSystemGroup.AddSystem(new UpdateGPUInstanceSystem(IncludeStaticTransforms));
        renderSystemGroup.AddSystem<AddGPUInstanceSystem>();
        renderSystemGroup.AddSystem<LightGatherSystem>();
        renderSystemGroup.AddSystem<DecalGatherSystem>();
        renderSystemGroup.AddSystem<RemoveGPUViewSystem>();
        renderSystemGroup.AddSystem<AddGPUViewSystem>();
        renderSystemGroup.AddSystem<RenderVolumeSystem>();
        renderSystemGroup.AddSystem<CameraRenderSystem>();
    }
}
