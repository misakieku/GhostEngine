using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.Miniaudio;

/// <summary>
/// Engine initialization descriptor passed to <see cref="MiniaudioApi.gm_engine_create"/>.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct GmEngineDesc
{
    public int bus_count;
    public int enable_master_limiter;
    public float limiter_ceiling_db;
    public float limiter_release_ms;
    public int no_device;
}

/// <summary>
/// Three-band EQ descriptor passed to <see cref="MiniaudioApi.gm_bus_set_eq"/>.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct GmBusEq
{
    public float low_gain_db;
    public float mid_gain_db;
    public float high_gain_db;
    public float low_crossover_hz;
    public float high_crossover_hz;
}

/// <summary>
/// NativeAOT-safe bindings for the <c>miniaudio.dll</c> shim.
/// </summary>
public static unsafe partial class MiniaudioApi
{
    private const string LIB_NAME = "miniaudio";

    static MiniaudioApi()
    {
        NativeLibrary.SetDllImportResolver(Assembly.GetExecutingAssembly(), static (libraryName, _, _) =>
        {
            var platform = OperatingSystem.IsWindows() ? "win" :
                            OperatingSystem.IsLinux() ? "linux" :
                            OperatingSystem.IsMacOS() ? "osx" : "unknown";
            var ext = OperatingSystem.IsWindows() ? ".dll" :
                        OperatingSystem.IsLinux() ? ".so" :
                        OperatingSystem.IsMacOS() ? ".dylib" : "";

            var arch = Environment.Is64BitProcess ? "x64" : "x86";
            var nativeDllPath = Path.Combine(AppContext.BaseDirectory, "runtimes", platform + "-" + arch, "native", libraryName + ext);
            return File.Exists(nativeDllPath) ? NativeLibrary.Load(nativeDllPath) : nint.Zero;
        });
    }

    [LibraryImport(LIB_NAME)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial nint gm_engine_create(GmEngineDesc* desc);

    [LibraryImport(LIB_NAME)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void gm_engine_destroy(nint engine);

    [LibraryImport(LIB_NAME)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial uint gm_engine_get_sample_rate(nint engine);

    [LibraryImport(LIB_NAME)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial uint gm_engine_get_channels(nint engine);

    [LibraryImport(LIB_NAME)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void gm_engine_set_listener(nint engine, float px, float py, float pz, float fx, float fy, float fz, float ux, float uy, float uz, float vx, float vy, float vz);

    [LibraryImport(LIB_NAME)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void gm_bus_set_volume(nint engine, int bus_index, float volume);

    [LibraryImport(LIB_NAME)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void gm_bus_set_paused(nint engine, int bus_index, int paused);

    [LibraryImport(LIB_NAME)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void gm_bus_set_eq(nint engine, int bus_index, GmBusEq* eq);

    [LibraryImport(LIB_NAME)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void gm_bus_clear_eq(nint engine, int bus_index);

    [LibraryImport(LIB_NAME)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void gm_bus_set_low_pass(nint engine, int bus_index, float cutoff_hz, float q);

    [LibraryImport(LIB_NAME)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void gm_bus_clear_low_pass(nint engine, int bus_index);

    [LibraryImport(LIB_NAME)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial nint gm_sound_create_from_memory(nint engine, void* data, nuint data_size, int bus_index, int spatialize, int preload_pcm);

    [LibraryImport(LIB_NAME)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial nint gm_sound_create_from_callbacks(nint engine, delegate* unmanaged[Cdecl]<void*, void*, nuint, nuint*, int> on_read, delegate* unmanaged[Cdecl]<void*, long, int, int> on_seek, delegate* unmanaged[Cdecl]<void*, long*, int> on_tell, void* user_data, int bus_index, int spatialize);

    [LibraryImport(LIB_NAME)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void gm_sound_destroy(nint sound);

    [LibraryImport(LIB_NAME)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int gm_sound_start(nint sound);

    [LibraryImport(LIB_NAME)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int gm_sound_stop(nint sound);

    [LibraryImport(LIB_NAME)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int gm_sound_is_at_end(nint sound);

    [LibraryImport(LIB_NAME)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void gm_sound_set_volume(nint sound, float volume);

    [LibraryImport(LIB_NAME)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void gm_sound_set_pitch(nint sound, float pitch);

    [LibraryImport(LIB_NAME)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void gm_sound_set_looping(nint sound, int loop, uint loop_start_samples, uint loop_end_samples);

    [LibraryImport(LIB_NAME)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void gm_sound_set_spatialization(nint sound, int enabled, int attenuation_model, float min_distance, float max_distance, float rolloff);

    [LibraryImport(LIB_NAME)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void gm_sound_set_position(nint sound, float x, float y, float z);

    [LibraryImport(LIB_NAME)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void gm_sound_set_velocity(nint sound, float x, float y, float z);

    [LibraryImport(LIB_NAME)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int gm_sound_seek_seconds(nint sound, float seconds);

    [LibraryImport(LIB_NAME)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial float gm_sound_get_cursor_seconds(nint sound);

    [LibraryImport(LIB_NAME)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial float gm_sound_get_length_seconds(nint sound);

    [LibraryImport(LIB_NAME)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void gm_sound_set_low_pass(nint sound, float cutoff_hz, float q);

    [LibraryImport(LIB_NAME)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void gm_sound_clear_low_pass(nint sound);
}
