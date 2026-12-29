using Ghost.Core;
using Ghost.Engine.Streaming;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Engine.Audio.Backend;

/// <summary>
/// Abstraction over the low-level audio engine backend (buses, DSPs, voice pool, streaming, and 3D listener).
/// </summary>
public interface IAudioBackend : IDisposable
{
    bool IsInitialized { get; }

    Result Initialize();

    Handle<AudioVoice> Play(Handle<AudioClip> clipHandle, in AudioPlayDesc desc, Guid lazyAssetId = default);

    void Stop(Handle<AudioVoice> handle, float fadeOutSeconds = 0.0f);

    void StopAll(float fadeOutSeconds = 0.0f);

    void StopBus(AudioBus bus, float fadeOutSeconds = 0.0f);

    AudioVoiceState GetVoiceState(Handle<AudioVoice> handle);

    bool IsPlaying(Handle<AudioVoice> handle);

    void SetPaused(Handle<AudioVoice> handle, bool paused);

    void SetVolume(Handle<AudioVoice> handle, float volume);

    void SetPitch(Handle<AudioVoice> handle, float pitch);

    void SetDistance(Handle<AudioVoice> handle, float minDistance, float maxDistance);

    void SetTransform(Handle<AudioVoice> handle, float3 position, float3 velocity = default);

    void SetLooping(Handle<AudioVoice> handle, bool loop);

    void SetPlaybackTime(Handle<AudioVoice> handle, float seconds);

    float GetPlaybackTime(Handle<AudioVoice> handle);

    bool TryGetClipLength(Handle<AudioClip> clipHandle, out float seconds);

    void SetBusVolume(AudioBus bus, float volume);

    float GetBusVolume(AudioBus bus);

    void SetBusMuted(AudioBus bus, bool muted);

    bool IsBusMuted(AudioBus bus);

    void SetBusPaused(AudioBus bus, bool paused);

    void SetBusEq(AudioBus bus, in AudioBusEq eq);

    void ClearBusEq(AudioBus bus);

    void SetBusLowPass(AudioBus bus, float cutoffHz, float resonance = 1.0f);

    void ClearBusLowPass(AudioBus bus);

    void SetVoiceLowPass(Handle<AudioVoice> handle, float cutoffHz, float resonance = 1.0f);

    void ClearVoiceLowPass(Handle<AudioVoice> handle);

    void SetListenerTransform(float3 position, float3 forward, float3 up, float3 velocity = default);

    void PreloadSound(Handle<AudioClip> clipHandle);

    void ReleaseSound(Handle<AudioClip> clipHandle);

    void Update(float deltaTime);
}

/// <summary>
/// Factory delegate creating an <see cref="IAudioBackend"/> instance for <see cref="AudioService"/>.
/// </summary>
public delegate IAudioBackend AudioBackendFactory(in AudioConfig config, AudioAssetStore assetStore, IAsyncPageReader? pageReader, Action<Guid>? onLazyVoiceFinished);
