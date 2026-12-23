using Ghost.Jolt;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Physics.Backend;

internal struct LayerMaskFilterContext
{
    public uint mask;
}

internal struct IgnoreBodyFilterContext
{
    public uint ignoredBodyId;
}

/// <summary>
/// Registers global proc tables for Jolt query filters so stack-scoped query filters run allocation-free.
/// </summary>
internal static unsafe class JoltQueryFilters
{
    // joltc stores the raw pointers passed to *_SetProcs without copying, so allocate them permanently in native memory.
    private static JPH_ObjectLayerFilter_Procs* s_layerProcs;
    private static JPH_BodyFilter_Procs* s_bodyProcs;

    public static void RegisterGlobalProcs()
    {
        if (s_layerProcs == null)
        {
            s_layerProcs = (JPH_ObjectLayerFilter_Procs*)NativeMemory.Alloc((nuint)sizeof(JPH_ObjectLayerFilter_Procs));
            *s_layerProcs = new JPH_ObjectLayerFilter_Procs
            {
                ShouldCollide = (delegate* unmanaged[Cdecl]<void*, uint, bool>)(delegate* unmanaged[Cdecl]<void*, uint, byte>)&ObjectLayerShouldCollide,
            };
        }

        Api.JPH_ObjectLayerFilter_SetProcs(s_layerProcs);

        if (s_bodyProcs == null)
        {
            s_bodyProcs = (JPH_BodyFilter_Procs*)NativeMemory.Alloc((nuint)sizeof(JPH_BodyFilter_Procs));
            *s_bodyProcs = new JPH_BodyFilter_Procs
            {
                ShouldCollide = (delegate* unmanaged[Cdecl]<void*, uint, bool>)(delegate* unmanaged[Cdecl]<void*, uint, byte>)&BodyShouldCollide,
                ShouldCollideLocked = (delegate* unmanaged[Cdecl]<void*, JPH_Body*, bool>)(delegate* unmanaged[Cdecl]<void*, JPH_Body*, byte>)&BodyShouldCollideLocked,
            };
        }

        Api.JPH_BodyFilter_SetProcs(s_bodyProcs);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte ObjectLayerShouldCollide(void* userData, uint objectLayer)
    {
        if (userData == null || objectLayer >= PhysicsLayer.MAX_LAYERS)
        {
            return 1;
        }

        var ctx = (LayerMaskFilterContext*)userData;
        return (byte)((ctx->mask & (1u << (int)objectLayer)) != 0 ? 1 : 0);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte BodyShouldCollide(void* userData, uint bodyId)
    {
        if (userData == null)
        {
            return 1;
        }

        var ctx = (IgnoreBodyFilterContext*)userData;
        return (byte)(bodyId != ctx->ignoredBodyId ? 1 : 0);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte BodyShouldCollideLocked(void* userData, JPH_Body* body)
    {
        if (userData == null || body == null)
        {
            return 1;
        }

        var ctx = (IgnoreBodyFilterContext*)userData;
        return (byte)(body->GetID() != ctx->ignoredBodyId ? 1 : 0);
    }
}
