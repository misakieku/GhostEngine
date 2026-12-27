using Ghost.Core;
using Ghost.Engine.Streaming;
using Ghost.Engine.Systems;
using Ghost.Entities;
using Ghost.Graphics;
using Misaki.HighPerformance.Jobs;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;

namespace Ghost.Engine.RenderPipeline;

public enum RenderPipelineDebugMode : uint
{
    None,
    Meshlet,
    TileLightHeatmap,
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
    public RenderPipelineDebugMode DebugMode { get; set; } = RenderPipelineDebugMode.None;

    /// <summary>
    /// Maximum number of visible meshlets on screen. Default is 2,097,152 (2^21). Maximum is 16,777,216 (2^24). Acceptable range is 1,024 to 8,388,608.
    /// </summary>
    /// <remarks>
    /// This value controls the maximum number of meshlets that can be visible on screen at any given time. Adjust this value based on performance and visual quality requirements.
    /// If the number of visible meshlets exceeds this limit, some meshlets may be culled or not rendered and cause visual artifacts. It is recommended to set this value based on the expected scene complexity and the capabilities of the target hardware.
    /// </remarks>
    public uint MaxVisibleMeshletsOnScreen
    {
        get;
        init => field = Math.Clamp(value, 1024u, 8_388_608u);
    } = 2_097_152;

    /// <summary>
    /// Enables or disables ray tracing support in the render pipeline. Default is false.
    /// Automatically selects hardware DXR when supported and falls back to software BVH ray tracing otherwise.
    /// </summary>
    public bool EnableRayTracing
    {
        get;
        init;
    } = false;

    /// <summary>
    /// Forces the software BVH ray tracing backend even when hardware DXR is supported. Intended for parity testing and profiling.
    /// </summary>
    public bool ForceSoftwareRayTracing
    {
        get;
        init;
    } = false;

    /// <summary>
    /// Enables or disables HDR output support in the render pipeline. Default is false.
    /// </summary>
    public bool EnableHDROutput
    {
        get;
        init;
    } = false;

    /// <summary>
    /// Resolution of the shadow atlas for punctual lights (point and spot lights). Default is 4096. Acceptable range is 512 to 8192.
    /// </summary>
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
    public float InstanceCullingThreshold
    {
        get;
        set => field = Math.Clamp(value, 0.1f, 10.0f);
    } = 2.0f;

    /// <summary>
    /// The direct lighting mode to use for rendering. Default is Standard.
    /// </summary>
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
    public ShadowFilteringQuality DirectionalShadowFilteringQuality
    {
        get;
        set;
    } = ShadowFilteringQuality.Low;

    /// <summary>
    /// Enable Adaptive Volumetric Blended Order-Independent Transparency (AVBOIT).
    /// </summary>
    public bool EnableOit
    {
        get;
        set;
    } = true;

    /// <summary>
    /// Physical depth slice count for the OIT 3D extinction and transmittance LUT volumes. Default is 64. Acceptable range is 16 to 256.
    /// </summary>
    public uint OitPhysicalSliceCount
    {
        get;
        set => field = Math.Clamp(value, 16u, 256u);
    } = 64u;

    /// <summary>
    /// Maximum virtual depth slices used before adaptive compaction. Default is 2048. Acceptable range is 512 to 8192.
    /// </summary>
    public uint OitMaxVirtualSliceCount
    {
        get;
        set => field = Math.Clamp(value, 512u, 8192u);
    } = 2048u;

    /// <summary>
    /// Exponential-to-linear curve factor for OIT depth warp mapping in meters. Default is 4.0f. Acceptable range is 0.1f to 10.0f.
    /// </summary>
    public float OitLinearizationFactor
    {
        get;
        set => field = Math.Clamp(value, 0.1f, 10.0f);
    } = 4.0f;

    /// <summary>
    /// Maximum view-space distance (in meters) mapped into the OIT depth warp volume. Default is 500.0f. Acceptable range is 1.0f to 1000.0f.
    /// </summary>
    public float OitFarPlane
    {
        get;
        set => field = Math.Clamp(value, 1.0f, 1000.0f);
    } = 500.0f;

    /// <summary>
    /// Normalized transmittance threshold below which transparent slabs trigger full-res early-Z depth priming. Default is 0.005f. Acceptable range is 0.0f to 0.1f.
    /// </summary>
    public float OitZeroTransmittanceThreshold
    {
        get;
        set => field = Math.Clamp(value, 0.0f, 0.1f);
    } = 0.005f;

    /// <summary>
    /// Sample bias (in physical slices) applied when evaluating transmittance along the depth volume. Default is -2.0f. Acceptable range is -4.0f to 0.0f.
    /// </summary>
    public float OitSampleBias
    {
        get;
        set => field = Math.Clamp(value, -4.0f, 0.0f);
    } = -2.0f;

    /// <summary>
    /// Screen-space pixel size of each volumetric fog froxel cell in X and Y. Default is 8. Acceptable range is 4 to 16.
    /// </summary>
    public uint VolumetricFogTileSize
    {
        get;
        set => field = Math.Clamp(value, 4u, 16u);
    } = 8u;

    /// <summary>
    /// Number of depth slices in the volumetric fog froxel grid. Default is 64. Acceptable range is 32 to 128.
    /// </summary>
    public uint VolumetricFogSliceCount
    {
        get;
        set => field = Math.Clamp(value, 32u, 128u);
    } = 64u;

    /// <summary>
    /// Maximum number of physical 128x128 pages allocated for Virtual Shadow Maps. Default is 4096 (256 MB per R32 layer). Acceptable range is 1024 to 8192.
    /// </summary>
    public uint VsmMaxPhysicalPages
    {
        get;
        set => field = Math.Clamp(value, 1024u, 8192u);
    } = 4096u;

    /// <summary>
    /// Number of directional clipmap levels for Virtual Shadow Maps. Default is 16. Acceptable range is 8 to 22.
    /// </summary>
    public uint VsmClipmapLevelCount
    {
        get;
        set => field = Math.Clamp(value, 8u, 22u);
    } = 16u;

    /// <summary>
    /// World-space extent (in meters) covered by the finest directional clipmap level. Default is 16.0f.
    /// </summary>
    public float VsmClipmapFirstLevelExtent
    {
        get;
        set => field = Math.Clamp(value, 1.0f, 64.0f);
    } = 16.0f;

    /// <summary>
    /// Resolution LOD bias applied during Virtual Shadow Map page marking. Default is 0.0f.
    /// </summary>
    public float VsmResolutionLodBias
    {
        get;
        set => field = Math.Clamp(value, -4.0f, 4.0f);
    } = 0.0f;

    /// <summary>
    /// CLOD geometric error multiplier for Virtual Shadow Map meshlet selection. Values below 1.0 (default 0.5) force finer shadow LODs to prevent main-camera vs. VSM LOD mismatch self-shadowing.
    /// </summary>
    public float VsmLodErrorScale
    {
        get;
        set => field = Math.Clamp(value, 0.1f, 4.0f);
    } = 0.5f;

    /// <summary>
    /// Camera-pixel-scaled receiver normal bias multiplier for Virtual Shadow Maps (default 1.5). Eliminates curved-surface CLOD self-shadowing across clipmap transitions without large constant offsets.
    /// </summary>
    public float VsmNormalBiasScale
    {
        get;
        set => field = Math.Clamp(value, 0.0f, 8.0f);
    } = 1.5f;

    /// <summary>
    /// Length of the UE5-style screen-space smart shadow bias ray (as a fraction of view depth, default 0.015) traced away from the normal-biased receiver before VSM lookup to skip CLOD LOD mismatch without shadowing directly or jumping past thin occluders. Set 0 to disable.
    /// </summary>
    public float VsmScreenRayLength
    {
        get;
        set => field = Math.Clamp(value, 0.0f, 0.25f);
    } = 0.015f;

    /// <summary>
    /// Highest directional VSM clipmap level that tracks per-frame dynamic/animated casters (default 5). Coarser clipmaps above this level treat dynamic/skinned casters as static and skip GPU skinning.
    /// </summary>
    public uint VsmMaxDynamicClipmapLevel
    {
        get;
        set => field = Math.Clamp(value, 0u, 22u);
    } = 5u;

    /// <summary>
    /// Separates static and dynamic geometry into distinct Virtual Shadow Map caching layers. Default is true.
    /// </summary>
    public bool VsmEnableSeparateStaticDynamic
    {
        get;
        set;
    } = true;

    /// <summary>
    /// Tracks per-page camera receiver masks to skip unreceived Virtual Shadow Map invalidations and rasterization. Default is true.
    /// </summary>
    public bool VsmEnableReceiverMask
    {
        get;
        set;
    } = true;

    /// <summary>
    /// Includes entities tagged with <see cref="Components.StaticTransform"/> in GPU instance update sync (intended for editor mode). Default is false.
    /// </summary>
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
        renderSystemGroup.AddSystem<RemoveGPUViewSystem>();
        renderSystemGroup.AddSystem<AddGPUViewSystem>();
        renderSystemGroup.AddSystem<RenderVolumeSystem>();
        renderSystemGroup.AddSystem<CameraRenderSystem>();
    }
}
