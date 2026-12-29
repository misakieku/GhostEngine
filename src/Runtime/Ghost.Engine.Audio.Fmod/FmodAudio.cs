using Ghost.Engine.Audio;
using Ghost.Engine.Audio.Backend;
using Ghost.Engine.Streaming;

namespace Ghost.Engine.Audio.Fmod;

/// <summary>
/// Entry point for opting into the optional FMOD Core audio backend via <see cref="AudioConfig.backendFactory"/>.
/// </summary>
public static class FmodAudio
{
    /// <summary>
    /// Creates an <see cref="FmodAudioBackend"/> instance for <see cref="AudioService"/>.
    /// </summary>
    public static IAudioBackend CreateBackend(in AudioConfig config, AudioAssetStore assetStore, IAsyncPageReader? pageReader, Action<Guid>? onLazyVoiceFinished)
    {
        return new FmodAudioBackend(in config, assetStore, pageReader, onLazyVoiceFinished);
    }
}
