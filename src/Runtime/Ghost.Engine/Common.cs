using Misaki.HighPerformance.Mathematics;
using System.Runtime.InteropServices;

namespace Ghost.Engine;

public enum SceneLoadingType
{
    Single = 0,
    Additive = 1,
}

public enum ShadowCastingMode : uint
{
    On,
    Off,
    ShadowsOnly
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct MeshData
{
    public float3 worldBoundsMin;
    public uint globalPageTableOffset;
    public float3 worldBoundsMax;
    public uint pageCount;

    public uint rawBuffer;
    public uint meshletBufferOffset;
    public uint meshletVerticesBufferOffset;
    public uint hierarchyNodeBonesBufferOffset; // byte offset to SkinnedMeshletBones[] in rawBuffer, or 0 when static
    public uint meshletGroupBufferOffset;
    public uint meshletHierarchyBufferOffset;
    public uint meshletCount;
    public uint meshletGroupCount;
    public uint lodLevelCount;
    public uint materialSlotCount;     // number of material slots baked into this mesh's meshlets
    public float positionQuantStep;    // uniform object-space grid step for cluster-local quantized positions
    public uint meshFlags;             // Ghost.Core.Graphics.MeshFlags (bit 0: Skinned, bit 1: Skin16BitBones, bit 2: HasSkinnedBoneInfluences)
};
