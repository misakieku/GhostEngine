using Ghost.Engine.RenderPipeline;
using Ghost.Entities;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Components;

/// <summary>
/// Transient cleanup component holding the persistent GPU skinning slot and latest evaluated model-space bounds for an animated entity.
/// </summary>
[TransientComponent]
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct AnimatorRef : ICleanupComponent
{
    public uint skinInstanceIndex;
    public uint boneBaseOffset;
    public int runtimeSlotId;
    public int runtimeSlotGeneration;
    public float3 dynamicBoundsMin;
    public float3 dynamicBoundsMax;
    public ushort boneCount;
    public byte activeBufferParity;
    public byte initialized;

    public static AnimatorRef Invalid => new()
    {
        skinInstanceIndex = GPUSkinManager.INVALID_SKIN_INSTANCE,
        runtimeSlotId = -1,
        runtimeSlotGeneration = 0,
    };
}
