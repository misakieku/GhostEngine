using Ghost.Core;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Engine.Audio.Backend;

/// <summary>
/// No-op <see cref="IAudioBackend"/> used when audio is disabled or no native audio backend is configured.
/// </summary>
public sealed class NullAudioBackend : IAudioBackend
{
    public bool IsInitialized => false;

    public Result Initialize() => Result.Success();

    public Handle<AudioVoice> Play(Handle<AudioClip> clipHandle, in AudioPlayDesc desc, Guid lazyAssetId = default) => Handle<AudioVoice>.Invalid;

    public void Stop(Handle<AudioVoice> handle, float fadeOutSeconds = 0.0f) { }

    public void StopAll(float fadeOutSeconds = 0.0f) { }

    public void StopBus(AudioBus bus, float fadeOutSeconds = 0.0f) { }

    public AudioVoiceState GetVoiceState(Handle<AudioVoice> handle) => AudioVoiceState.Stopped;

    public bool IsPlaying(Handle<AudioVoice> handle) => false;

    public void SetPaused(Handle<AudioVoice> handle, bool paused) { }

    public void SetVolume(Handle<AudioVoice> handle, float volume) { }

    public void SetPitch(Handle<AudioVoice> handle, float pitch) { }

    public void SetDistance(Handle<AudioVoice> handle, float minDistance, float maxDistance) { }

    public void SetTransform(Handle<AudioVoice> handle, float3 position, float3 velocity = default) { }

    public void SetLooping(Handle<AudioVoice> handle, bool loop) { }

    public void SetPlaybackTime(Handle<AudioVoice> handle, float seconds) { }

    public float GetPlaybackTime(Handle<AudioVoice> handle) => 0.0f;

    public bool TryGetClipLength(Handle<AudioClip> clipHandle, out float seconds)
    {
        seconds = 0.0f;
        return false;
    }

    public void SetBusVolume(AudioBus bus, float volume) { }

    public float GetBusVolume(AudioBus bus) => 0.0f;

    public void SetBusMuted(AudioBus bus, bool muted) { }

    public bool IsBusMuted(AudioBus bus) => true;

    public void SetBusPaused(AudioBus bus, bool paused) { }

    public void SetBusEq(AudioBus bus, in AudioBusEq eq) { }

    public void ClearBusEq(AudioBus bus) { }

    public void SetBusLowPass(AudioBus bus, float cutoffHz, float resonance = 1.0f) { }

    public void ClearBusLowPass(AudioBus bus) { }

    public void SetVoiceLowPass(Handle<AudioVoice> handle, float cutoffHz, float resonance = 1.0f) { }

    public void ClearVoiceLowPass(Handle<AudioVoice> handle) { }

    public void SetListenerTransform(float3 position, float3 forward, float3 up, float3 velocity = default) { }

    public void PreloadSound(Handle<AudioClip> clipHandle) { }

    public void ReleaseSound(Handle<AudioClip> clipHandle) { }

    public void Update(float deltaTime) { }

    public void Dispose() { }
}
