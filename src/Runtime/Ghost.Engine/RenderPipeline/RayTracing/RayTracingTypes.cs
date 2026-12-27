using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Engine.Utilities;
using Ghost.Graphics.Core;
using Ghost.Graphics.RenderGraphModule;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;
using Misaki.HighPerformance.Mathematics;
using Misaki.HighPerformance.Mathematics.Geometry;

namespace Ghost.Engine.RenderPipeline;

public enum RayTracingBackendMode : uint
{
    Hardware,
    Software,
}

[Flags]
public enum RTInstanceFlags : byte
{
    None = 0,
    NonOpaque = (byte)RTConstants.RT_INSTANCE_FLAG_NON_OPAQUE,
    DisableTriangleCulling = (byte)RTConstants.RT_INSTANCE_FLAG_DISABLE_CULL,
    FrontCounterClockwise = (byte)RTConstants.RT_INSTANCE_FLAG_FRONT_CCW,
}

public struct RTInstanceDesc
{
    public float4x4 localToWorld;
    public AABB dynamicLocalBounds;
    public Handle<Mesh> mesh;
    public Identifier<MaterialPalette> materialPalette;
    public uint instanceMask;
    public uint skinInstanceIndex;
    public RTInstanceFlags flags;
    public byte hasDynamicBounds;
}

internal struct SkinnedBlasUpdate
{
    public uint instanceId;
    public Handle<Mesh> mesh;
    public Handle<GPUBuffer> skinnedVertexBuffer;
    public uint vertexCount;
    public byte forceRebuild;
}

public struct RTSceneBuildSettings
{
    public Frustum frustum;
    public float3 cameraPosition;
    public quaternion cameraRotation;
    public Volumes.RayTracingCullMode cullMode;
    public float sphereCullDistance;
    public float solidAngleThreshold;
}

internal readonly struct RTCullingParams
{
    public readonly float3 cameraPosition;
    public readonly Volumes.RayTracingCullMode cullMode;
    public readonly OBB extendedFrustum;
    public readonly float sphereCullDistance;
    public readonly float solidAngle;

    public RTCullingParams(in RTSceneBuildSettings settings)
    {
        cameraPosition = settings.cameraPosition;
        cullMode = settings.cullMode;
        sphereCullDistance = settings.sphereCullDistance;
        solidAngle = math.square(math.tan(settings.solidAngleThreshold * 0.5f));
        var obb = settings.frustum.GetOBB(settings.cameraRotation);
        obb.Extents = new float3(obb.Extents.xy, obb.Extents.z * 2.0f);
        obb.Center = float3.zero;
        extendedFrustum = obb;
    }
}

[GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/RayTracingTypes.hlsl")]
public struct RTConstants
{
    public const uint RT_CLUSTER_ID_INVALID = 0xFFFFFFFFu;
    public const uint RT_INSTANCE_FLAG_NON_OPAQUE = 1u << 0;
    public const uint RT_INSTANCE_FLAG_DISABLE_CULL = 1u << 1;
    public const uint RT_INSTANCE_FLAG_FRONT_CCW = 1u << 2;
    public const uint RT_ALPHA_MASK_CHANNEL_MASK = 0x3u;
    public const uint RT_ALPHA_MASK_FLAG_POINT_SAMPLE = 1u << 2;
    public const uint RT_ALPHA_MASK_FLAG_INVERT = 1u << 3;
    public const uint RT_ALPHA_MASK_FLAG_CLAMP = 1u << 4;
    public const uint RT_INSTANCE_META_FLAG_HAS_ALPHA_MASK = 1u << 0;
    public const uint RT_PROXY_INDEX_STRIDE_BYTES = 12u;
    public const uint RT_PROXY_UV_STRIDE_BYTES = 4u;
}

[GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/RayTracingTypes.hlsl")]
public struct RTInstanceMeta
{
    public uint meshBufferSrv;
    public uint proxyIndexByteOffset;
    public uint proxyUvByteOffset;
    public uint proxyMatSlotByteOffset;
    public uint alphaMaskBaseIndex;
    public uint materialSlotCount;
    public uint flags;
    public uint _pad0;
}

[GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/RayTracingTypes.hlsl")]
public struct RTAlphaMaskGpuData
{
    public uint textureSrv;
    public uint flagsAndChannel;
    public float cutoff;
    public uint _pad0;
    public float4 uvScaleOffset;
}

public struct RTSceneResources
{
    public RayTracingBackendMode activeBackend;
    public Identifier<RGBuffer> hwTlas;
    public Identifier<RGBuffer> swTopBvh;
    public Identifier<RGBuffer> swInstanceInfos;
    public Identifier<RGBuffer> swBottomBvhs;
    public Identifier<RGBuffer> swBottomBvhLeaves;
    public Identifier<RGBuffer> swTraceStack;
    public uint maxTraceRayCount;

    public readonly bool IsValid => activeBackend == RayTracingBackendMode.Hardware ? hwTlas.IsValid : swTopBvh.IsValid;
}

[GenerateHLSL(PackingRules.Exact, "EngineResources/Shaders/Generated/RayTracingTypes.hlsl")]
public struct RTSceneParams
{
    public uint hwTlasSrv;
    public uint swTopBvhSrv;
    public uint swBottomBvhsSrv;
    public uint swBottomBvhLeavesSrv;
    public uint swInstanceInfosSrv;
    public uint swTraceStackUav;
    public uint swMaxRayCount;
    public uint rtInstanceMetaSrv;
    public uint rtAlphaMaskBufferSrv;
    public uint hasNonOpaqueInstances;
    public uint _pad0;
    public uint _pad1;
}
