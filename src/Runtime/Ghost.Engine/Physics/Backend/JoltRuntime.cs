using Ghost.Core;
using Ghost.Jolt;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Physics.Backend;

/// <summary>
/// Ref-counted process-wide Jolt runtime initialization (factory, types, trace/assert handlers, and global callback proc tables).
/// </summary>
internal static unsafe class JoltRuntime
{
    private static readonly Lock s_lock = new();
    private static int s_refCount;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnTrace(sbyte* message)
    {
        var text = Marshal.PtrToStringUTF8((nint)message);
        if (!string.IsNullOrEmpty(text))
        {
            Logger.Warning($"[Jolt] {text}");
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte OnAssertFailed(sbyte* expression, sbyte* message, sbyte* file, uint line)
    {
        var exprText = Marshal.PtrToStringUTF8((nint)expression) ?? string.Empty;
        var msgText = Marshal.PtrToStringUTF8((nint)message) ?? string.Empty;
        var fileText = Marshal.PtrToStringUTF8((nint)file) ?? string.Empty;
        Logger.Error($"[Jolt Assert] {exprText} ({fileText}:{line}) {msgText}");
        return 0;
    }

    public static void Acquire()
    {
        lock (s_lock)
        {
            if (s_refCount == 0)
            {
                JoltApi.RegisterDefaultAllocator();
                JoltApi.SetTraceHandler(&OnTrace);
                JoltApi.SetAssertFailureHandler((delegate* unmanaged[Cdecl]<sbyte*, sbyte*, sbyte*, uint, bool>)(delegate* unmanaged[Cdecl]<sbyte*, sbyte*, sbyte*, uint, byte>)&OnAssertFailed);
                JoltApi.CreateFactory();
                JoltApi.RegisterTypes();

                JoltEventCollector.RegisterGlobalProcs();
                JoltQueryFilters.RegisterGlobalProcs();
            }

            s_refCount++;
        }
    }

    public static void Release()
    {
        lock (s_lock)
        {
            if (s_refCount <= 0)
            {
                return;
            }

            s_refCount--;
            if (s_refCount == 0)
            {
                JoltApi.SetTraceHandler(null);
                JoltApi.SetAssertFailureHandler(null);
                JoltApi.UnregisterTypes();
                JoltApi.DestroyFactory();
            }
        }
    }
}
