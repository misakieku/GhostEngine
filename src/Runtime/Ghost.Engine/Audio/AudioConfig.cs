using Ghost.Core;
using Ghost.Engine.Audio.Backend;

namespace Ghost.Engine.Audio;

/// <summary>
/// Configuration parameters for initializing <see cref="AudioService"/> and its internal lazy clip cache.
/// </summary>
public struct AudioConfig
{
    public int maxChannels;
    public int maxRealChannels;
    public int streamBufferSizeBytes;
    public long sampleCacheBudgetBytes;
    public float sampleIdleTtlSeconds;
    public float streamIdleTtlSeconds;
    public bool rightHanded;
    public float dopplerScale;
    public float distanceFactor;
    public float rolloffScale;
    public bool enableMasterLimiter;
    public bool enableLiveUpdate;
    [HideInInspector]
    public AudioBackendFactory? backendFactory;

    /// <summary>
    /// Default configuration matching GhostEngine's left-handed coordinate basis (+X right, +Y up, +Z forward).
    /// </summary>
    public static AudioConfig Default => new()
    {
        maxChannels = 512,
        maxRealChannels = 32,
        streamBufferSizeBytes = 64 * 1024,
        sampleCacheBudgetBytes = 64L * 1024L * 1024L,
        sampleIdleTtlSeconds = 20.0f,
        streamIdleTtlSeconds = 5.0f,
        rightHanded = false,
        dopplerScale = 1.0f,
        distanceFactor = 1.0f,
        rolloffScale = 1.0f,
        enableMasterLimiter = true,
        enableLiveUpdate = false,
    };
}
