using Ghost.Core;
using Ghost.Engine.Audio.Backend;
using Ghost.Engine.Streaming;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Engine.Audio;

/// <summary>
/// Engine-wide audio service wrapping the internal FMOD Core backend and a bounded TTL/LRU cache
/// for lazily played <see cref="AssetRef{AudioClip}"/> assets.
/// Owned and disposed by <see cref="EngineCore"/>.
/// </summary>
public sealed class AudioService : IDisposable
{
    private sealed class CachedClipEntry
    {
        public readonly Guid assetId;
        public readonly IAssetEntry assetEntry;
        public Handle<AudioClip> clipHandle;
        public AudioLoadMode loadMode;
        public long cachedBytes;
        public int activeVoiceCount;
        public double lastUsedTime;
        public bool isStream;

        public CachedClipEntry(Guid assetId, IAssetEntry assetEntry)
        {
            this.assetId = assetId;
            this.assetEntry = assetEntry;
        }
    }

    private AudioConfig _config;
    private readonly AssetManager _assetManager;
    private IAudioBackend _backend;

    private readonly Lock _cacheLock = new();
    private readonly Dictionary<Guid, CachedClipEntry> _clipCache = new();
    private readonly List<CachedClipEntry> _evictScratch = new();

    private double _elapsedSeconds;
    private long _cachedSampleBytes;
    private bool _disposed;

    public bool IsInitialized => _backend.IsInitialized;
    public bool IsMasterMuted => _backend.IsBusMuted(AudioBus.Master);

    internal AudioService(in AudioConfig config, AssetManager assetManager)
    {
        _config = config;
        _assetManager = assetManager;
        _backend = CreateBackend(in config);
        assetManager.AudioAssets.ClipReleased += HandleAssetStoreClipReleased;
    }

    private IAudioBackend CreateBackend(in AudioConfig config)
    {
        if (config.backendFactory != null)
        {
            return config.backendFactory(in config, _assetManager.AudioAssets, _assetManager.ContentProvider.PageReader, OnLazyVoiceFinished);
        }

        return new MiniaudioBackend(in config, _assetManager.AudioAssets, _assetManager.ContentProvider.PageReader, OnLazyVoiceFinished);
    }

    private void HandleAssetStoreClipReleased(Handle<AudioClip> clipHandle)
    {
        if (!_disposed)
        {
            _backend.ReleaseSound(clipHandle);
        }
    }

    internal Result Initialize(in AudioConfig config)
    {
        if (_backend.IsInitialized)
        {
            return Result.Success();
        }

        _config = config;
        _backend.Dispose();
        _backend = CreateBackend(in config);
        return Initialize();
    }

    internal Result Initialize()
    {
        var result = _backend.Initialize();
        if (result.IsFailure)
        {
            Logger.Warning($"AudioService failed to initialize audio backend (audio disabled): {result.Message}");
        }

        return result;
    }

    public Handle<AudioVoice> PlayOneShot(Handle<AudioClip> clip, float volume = 1.0f, AudioBus bus = AudioBus.SFX, float pitch = 1.0f)
    {
        var desc = AudioPlayDesc.Default;
        desc.bus = bus;
        desc.volume = volume;
        desc.pitch = pitch;
        return Play(clip, in desc);
    }

    public Handle<AudioVoice> PlayOneShotAt(Handle<AudioClip> clip, float3 position, float volume = 1.0f, float minDistance = 1.0f, float maxDistance = 50.0f, AudioBus bus = AudioBus.SFX, float pitch = 1.0f)
    {
        var desc = AudioPlayDesc.Default3D(position, minDistance, maxDistance, bus);
        desc.volume = volume;
        desc.pitch = pitch;
        return Play(clip, in desc);
    }

    public Handle<AudioVoice> PlayOneShot(AssetRef<AudioClip> clip, float volume = 1.0f, AudioBus bus = AudioBus.SFX, float pitch = 1.0f)
    {
        var desc = AudioPlayDesc.Default;
        desc.bus = bus;
        desc.volume = volume;
        desc.pitch = pitch;
        return Play(clip, in desc);
    }

    public Handle<AudioVoice> PlayOneShotAt(AssetRef<AudioClip> clip, float3 position, float volume = 1.0f, float minDistance = 1.0f, float maxDistance = 50.0f, AudioBus bus = AudioBus.SFX, float pitch = 1.0f)
    {
        var desc = AudioPlayDesc.Default3D(position, minDistance, maxDistance, bus);
        desc.volume = volume;
        desc.pitch = pitch;
        return Play(clip, in desc);
    }

    public Handle<AudioVoice> Play(Handle<AudioClip> clip, in AudioPlayDesc desc)
    {
        if (_disposed || !_backend.IsInitialized || clip.IsInvalid)
        {
            return Handle<AudioVoice>.Invalid;
        }

        return _backend.Play(clip, in desc);
    }

    public Handle<AudioVoice> Play(AssetRef<AudioClip> clip, in AudioPlayDesc desc)
    {
        if (_disposed || !_backend.IsInitialized || !clip.IsValid)
        {
            return Handle<AudioVoice>.Invalid;
        }

        var entry = GetOrLoadCachedClip(clip.ID, incrementVoice: true);
        if (entry == null)
        {
            return Handle<AudioVoice>.Invalid;
        }

        var voice = _backend.Play(entry.clipHandle, in desc, entry.assetId);
        if (voice.IsInvalid)
        {
            OnLazyVoiceFinished(entry.assetId);
        }

        return voice;
    }

    public void Stop(Handle<AudioVoice> handle, float fadeOutSeconds = 0.0f) => _backend.Stop(handle, fadeOutSeconds);
    public void StopAll(float fadeOutSeconds = 0.0f) => _backend.StopAll(fadeOutSeconds);
    public void StopBus(AudioBus bus, float fadeOutSeconds = 0.0f) => _backend.StopBus(bus, fadeOutSeconds);

    public AudioVoiceState GetVoiceState(Handle<AudioVoice> handle) => _backend.GetVoiceState(handle);
    public bool IsPlaying(Handle<AudioVoice> handle) => _backend.IsPlaying(handle);
    public void SetPaused(Handle<AudioVoice> handle, bool paused) => _backend.SetPaused(handle, paused);
    public void SetVolume(Handle<AudioVoice> handle, float volume) => _backend.SetVolume(handle, volume);
    public void SetPitch(Handle<AudioVoice> handle, float pitch) => _backend.SetPitch(handle, pitch);
    public void SetTransform(Handle<AudioVoice> handle, float3 position, float3 velocity = default) => _backend.SetTransform(handle, position, velocity);
    public void SetDistance(Handle<AudioVoice> handle, float minDistance, float maxDistance) => _backend.SetDistance(handle, minDistance, maxDistance);
    public void SetLooping(Handle<AudioVoice> handle, bool loop) => _backend.SetLooping(handle, loop);
    public void SetPlaybackTime(Handle<AudioVoice> handle, float seconds) => _backend.SetPlaybackTime(handle, seconds);
    public float GetPlaybackTime(Handle<AudioVoice> handle) => _backend.GetPlaybackTime(handle);

    public bool TryGetClipLength(Handle<AudioClip> clip, out float seconds) => _backend.TryGetClipLength(clip, out seconds);

    public bool TryGetClipLength(AssetRef<AudioClip> clip, out float seconds)
    {
        seconds = 0.0f;
        if (!clip.IsValid)
        {
            return false;
        }

        Handle<AudioClip> handle;
        lock (_cacheLock)
        {
            if (!_clipCache.TryGetValue(clip.ID, out var entry))
            {
                return false;
            }

            handle = entry.clipHandle;
        }

        return _backend.TryGetClipLength(handle, out seconds);
    }

    public void SetBusVolume(AudioBus bus, float volume) => _backend.SetBusVolume(bus, volume);
    public float GetBusVolume(AudioBus bus) => _backend.GetBusVolume(bus);
    public void SetBusMuted(AudioBus bus, bool muted) => _backend.SetBusMuted(bus, muted);
    public bool IsBusMuted(AudioBus bus) => _backend.IsBusMuted(bus);
    public void SetBusPaused(AudioBus bus, bool paused) => _backend.SetBusPaused(bus, paused);

    public void SetBusEq(AudioBus bus, in AudioBusEq eq) => _backend.SetBusEq(bus, in eq);
    public void ClearBusEq(AudioBus bus) => _backend.ClearBusEq(bus);
    public void SetBusLowPass(AudioBus bus, float cutoffHz, float resonance = 1.0f) => _backend.SetBusLowPass(bus, cutoffHz, resonance);
    public void ClearBusLowPass(AudioBus bus) => _backend.ClearBusLowPass(bus);
    public void SetVoiceLowPass(Handle<AudioVoice> handle, float cutoffHz, float resonance = 1.0f) => _backend.SetVoiceLowPass(handle, cutoffHz, resonance);
    public void ClearVoiceLowPass(Handle<AudioVoice> handle) => _backend.ClearVoiceLowPass(handle);

    public void SetMasterMuted(bool muted) => _backend.SetBusMuted(AudioBus.Master, muted);

    public void Preload(AssetRef<AudioClip> clip)
    {
        if (_disposed || !_backend.IsInitialized || !clip.IsValid)
        {
            return;
        }

        var entry = GetOrLoadCachedClip(clip.ID, incrementVoice: false);
        if (entry != null)
        {
            _backend.PreloadSound(entry.clipHandle);
        }
    }

    public void EvictUnusedClips()
    {
        if (_disposed)
        {
            return;
        }

        List<Handle<AudioClip>>? toReleaseSounds = null;
        List<IAssetEntry>? toReleaseAssets = null;

        lock (_cacheLock)
        {
            _evictScratch.Clear();
            foreach (var entry in _clipCache.Values)
            {
                if (entry.activeVoiceCount == 0 && entry.assetEntry.IsLoadingComplete())
                {
                    _evictScratch.Add(entry);
                }
            }

            if (_evictScratch.Count > 0)
            {
                toReleaseSounds = new List<Handle<AudioClip>>(_evictScratch.Count);
                toReleaseAssets = new List<IAssetEntry>(_evictScratch.Count);
                for (var i = 0; i < _evictScratch.Count; i++)
                {
                    CollectEvictedEntryLocked(_evictScratch[i], toReleaseSounds, toReleaseAssets);
                }

                _evictScratch.Clear();
            }
        }

        ReleaseEvictedOutsideLock(toReleaseSounds, toReleaseAssets);
    }

    public void SetListenerTransform(float3 position, float3 forward, float3 up, float3 velocity = default)
    {
        _backend.SetListenerTransform(position, forward, up, velocity);
    }

    public void Update(float deltaTime)
    {
        if (_disposed || !_backend.IsInitialized)
        {
            return;
        }

        _elapsedSeconds += Math.Max(0.0, deltaTime);
        _backend.Update(deltaTime);
        UpdateClipCacheRetention();
    }

    private CachedClipEntry? GetOrLoadCachedClip(Guid assetId, bool incrementVoice)
    {
        lock (_cacheLock)
        {
            if (_clipCache.TryGetValue(assetId, out var existing))
            {
                existing.lastUsedTime = _elapsedSeconds;
                if (incrementVoice)
                {
                    existing.activeVoiceCount++;
                }

                return existing;
            }

            if (!_assetManager.TryResolveAsset(assetId, out var assetEntry) || assetEntry.AssetType != AssetType.Audio)
            {
                assetEntry?.Release();
                return null;
            }

            var clipHandle = Handle<AudioClip>.Invalid;
            assetEntry.ReadAssetData(ref clipHandle);
            if (clipHandle.IsInvalid)
            {
                assetEntry.Release();
                return null;
            }

            var cached = new CachedClipEntry(assetId, assetEntry)
            {
                clipHandle = clipHandle,
                lastUsedTime = _elapsedSeconds,
                activeVoiceCount = incrementVoice ? 1 : 0,
            };

            _clipCache[assetId] = cached;
            return cached;
        }
    }

    private void OnLazyVoiceFinished(Guid assetId)
    {
        lock (_cacheLock)
        {
            if (_clipCache.TryGetValue(assetId, out var entry))
            {
                entry.activeVoiceCount = Math.Max(0, entry.activeVoiceCount - 1);
                entry.lastUsedTime = _elapsedSeconds;
            }
        }
    }

    private void UpdateClipCacheRetention()
    {
        List<Handle<AudioClip>>? toReleaseSounds = null;
        List<IAssetEntry>? toReleaseAssets = null;

        lock (_cacheLock)
        {
            if (_clipCache.Count == 0)
            {
                return;
            }

            _evictScratch.Clear();
            var sampleBudget = Math.Max(0L, _config.sampleCacheBudgetBytes);
            var sampleTtl = Math.Max(0.0, _config.sampleIdleTtlSeconds);
            var streamTtl = Math.Max(0.0, _config.streamIdleTtlSeconds);

            foreach (var entry in _clipCache.Values)
            {
                if (entry.cachedBytes == 0 && _assetManager.AudioAssets.TryGetClipSnapshot(entry.clipHandle, out var data) && data.IsLoaded)
                {
                    entry.loadMode = data.header.loadMode;
                    entry.isStream = data.header.loadMode == AudioLoadMode.Stream;
                    if (!entry.isStream)
                    {
                        entry.cachedBytes = Math.Max(0L, data.DataByteSize);
                        _cachedSampleBytes += entry.cachedBytes;
                    }
                }

                if (entry.activeVoiceCount > 0 || !entry.assetEntry.IsLoadingComplete())
                {
                    continue;
                }

                var ttl = entry.isStream ? streamTtl : sampleTtl;
                if (_elapsedSeconds - entry.lastUsedTime >= ttl)
                {
                    _evictScratch.Add(entry);
                }
            }

            if (_evictScratch.Count > 0)
            {
                toReleaseSounds ??= new List<Handle<AudioClip>>(_evictScratch.Count);
                toReleaseAssets ??= new List<IAssetEntry>(_evictScratch.Count);
                for (var i = 0; i < _evictScratch.Count; i++)
                {
                    CollectEvictedEntryLocked(_evictScratch[i], toReleaseSounds, toReleaseAssets);
                }

                _evictScratch.Clear();
            }

            if (_cachedSampleBytes > sampleBudget)
            {
                foreach (var entry in _clipCache.Values)
                {
                    if (!entry.isStream && entry.activeVoiceCount == 0 && entry.assetEntry.IsLoadingComplete())
                    {
                        _evictScratch.Add(entry);
                    }
                }

                _evictScratch.Sort(static (a, b) => a.lastUsedTime.CompareTo(b.lastUsedTime));

                if (_evictScratch.Count > 0)
                {
                    toReleaseSounds ??= new List<Handle<AudioClip>>();
                    toReleaseAssets ??= new List<IAssetEntry>();
                    for (var i = 0; i < _evictScratch.Count && _cachedSampleBytes > sampleBudget; i++)
                    {
                        CollectEvictedEntryLocked(_evictScratch[i], toReleaseSounds, toReleaseAssets);
                    }
                }

                _evictScratch.Clear();
            }
        }

        ReleaseEvictedOutsideLock(toReleaseSounds, toReleaseAssets);
    }

    private void CollectEvictedEntryLocked(CachedClipEntry entry, List<Handle<AudioClip>> toReleaseSounds, List<IAssetEntry> toReleaseAssets)
    {
        if (!_clipCache.Remove(entry.assetId))
        {
            return;
        }

        if (!entry.isStream && entry.cachedBytes > 0)
        {
            _cachedSampleBytes = Math.Max(0L, _cachedSampleBytes - entry.cachedBytes);
        }

        toReleaseSounds.Add(entry.clipHandle);
        toReleaseAssets.Add(entry.assetEntry);
    }

    private void ReleaseEvictedOutsideLock(List<Handle<AudioClip>>? toReleaseSounds, List<IAssetEntry>? toReleaseAssets)
    {
        if (toReleaseSounds == null || toReleaseAssets == null)
        {
            return;
        }

        for (var i = 0; i < toReleaseSounds.Count; i++)
        {
            _backend.ReleaseSound(toReleaseSounds[i]);
            toReleaseAssets[i].Release();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _assetManager.AudioAssets.ClipReleased -= HandleAssetStoreClipReleased;

        List<Handle<AudioClip>>? toReleaseSounds = null;
        List<IAssetEntry>? toReleaseAssets = null;

        lock (_cacheLock)
        {
            if (_clipCache.Count > 0)
            {
                toReleaseSounds = new List<Handle<AudioClip>>(_clipCache.Count);
                toReleaseAssets = new List<IAssetEntry>(_clipCache.Count);
                foreach (var entry in _clipCache.Values)
                {
                    toReleaseSounds.Add(entry.clipHandle);
                    toReleaseAssets.Add(entry.assetEntry);
                }

                _clipCache.Clear();
            }

            _cachedSampleBytes = 0;
        }

        ReleaseEvictedOutsideLock(toReleaseSounds, toReleaseAssets);
        _backend.Dispose();
    }
}
