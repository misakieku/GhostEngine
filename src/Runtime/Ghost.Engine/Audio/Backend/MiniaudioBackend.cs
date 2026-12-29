using Ghost.Core;
using Ghost.Engine.Streaming;
using Ghost.Miniaudio;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Engine.Audio.Backend;

/// <summary>
/// Default MIT-0 cross-platform <see cref="IAudioBackend"/> backed by the <c>miniaudio.dll</c> shim.
/// Supports bus hierarchy, 3-band EQ, low-pass filters, master limiter, 3D spatialization, and streaming callbacks.
/// </summary>
public sealed unsafe class MiniaudioBackend : IAudioBackend
{
    private const int BUS_COUNT = 6;
    private const float LIMITER_CEILING_DB = -0.1f;
    private const float LIMITER_RELEASE_MS = 60.0f;
    private const float MIN_CUTOFF_HZ = 20.0f;
    private const float MAX_CUTOFF_HZ = 22000.0f;
    private const float MIN_EQ_DB = -80.0f;
    private const float MAX_EQ_DB = 10.0f;

    private struct BusState
    {
        public float volume;
        public bool muted;
        public bool paused;
    }

    private struct VoiceSlot
    {
        public int generation;
        public bool active;
        public AudioVoiceState state;
        public AudioPlayDesc desc;
        public Handle<AudioClip> clipHandle;
        public Guid lazyAssetId;
        public nint sound;
        public int streamId;
        public float targetVolume;
        public float fadeVolume;
        public float fadeRate;
        public bool stoppingAfterFade;
        public bool paused;
    }

    private readonly AudioConfig _config;
    private readonly AudioAssetStore _assetStore;
    private readonly IAsyncPageReader? _pageReader;
    private readonly Action<Guid>? _onLazyVoiceFinished;
    private readonly bool _noDevice;

    private readonly Lock _syncLock = new();
    private readonly BusState[] _buses = new BusState[BUS_COUNT];
    private readonly VoiceSlot[] _voices;
    private readonly Dictionary<Handle<AudioClip>, float> _clipLengths = new();
    private readonly List<Guid> _finishedLazyIdsScratch = new();

    private nint _engine;
    private bool _initialized;
    private bool _disposed;

    public bool IsInitialized
    {
        get
        {
            lock (_syncLock)
            {
                return _initialized;
            }
        }
    }

    public MiniaudioBackend(in AudioConfig config, AudioAssetStore assetStore, IAsyncPageReader? pageReader, Action<Guid>? onLazyVoiceFinished = null)
        : this(in config, assetStore, pageReader, onLazyVoiceFinished, noDevice: false)
    {
    }

    internal MiniaudioBackend(in AudioConfig config, AudioAssetStore assetStore, IAsyncPageReader? pageReader, Action<Guid>? onLazyVoiceFinished, bool noDevice)
    {
        _config = config;
        _assetStore = assetStore;
        _pageReader = pageReader;
        _onLazyVoiceFinished = onLazyVoiceFinished;
        _noDevice = noDevice;

        var capacity = Math.Max(32, config.maxChannels);
        _voices = new VoiceSlot[capacity];
        for (var i = 0; i < _voices.Length; i++)
        {
            _voices[i].generation = 1;
        }

        for (var i = 0; i < _buses.Length; i++)
        {
            _buses[i].volume = 1.0f;
        }
    }

    public Result Initialize()
    {
        lock (_syncLock)
        {
            if (_disposed)
            {
                return Result.Failure("MiniaudioBackend has been disposed.");
            }

            if (_initialized)
            {
                return Result.Success();
            }

            var desc = new GmEngineDesc
            {
                bus_count = BUS_COUNT,
                enable_master_limiter = _config.enableMasterLimiter ? 1 : 0,
                limiter_ceiling_db = LIMITER_CEILING_DB,
                limiter_release_ms = LIMITER_RELEASE_MS,
                no_device = _noDevice ? 1 : 0,
            };

            _engine = MiniaudioApi.gm_engine_create(&desc);
            if (_engine == 0)
            {
                return Result.Failure("miniaudio gm_engine_create failed.");
            }

            _initialized = true;
            return Result.Success();
        }
    }

    public Handle<AudioVoice> Play(Handle<AudioClip> clipHandle, in AudioPlayDesc desc, Guid lazyAssetId = default)
    {
        if (clipHandle.IsInvalid)
        {
            return Handle<AudioVoice>.Invalid;
        }

        var notifyFailedLazy = false;
        Handle<AudioVoice> result = Handle<AudioVoice>.Invalid;

        lock (_syncLock)
        {
            if (!_initialized)
            {
                return Handle<AudioVoice>.Invalid;
            }

            if (!_assetStore.TryGetClipSnapshot(clipHandle, out var clip) || !clip.IsLoaded)
            {
                notifyFailedLazy = lazyAssetId != Guid.Empty;
            }
            else
            {
                var slotIndex = AllocateVoiceSlotLocked();
                if (slotIndex < 0)
                {
                    notifyFailedLazy = lazyAssetId != Guid.Empty;
                }
                else
                {
                    var sound = CreateSoundForClipLocked(in clip, in desc, out var streamId);
                    if (sound == 0)
                    {
                        notifyFailedLazy = lazyAssetId != Guid.Empty;
                    }
                    else
                    {
                        ref var slot = ref _voices[slotIndex];
                        slot.active = true;
                        slot.desc = desc;
                        slot.clipHandle = clipHandle;
                        slot.lazyAssetId = lazyAssetId;
                        slot.sound = sound;
                        slot.streamId = streamId;
                        slot.targetVolume = Math.Max(0.0f, desc.volume);
                        slot.fadeVolume = desc.fadeInSeconds > 0.001f ? 0.0f : 1.0f;
                        slot.fadeRate = desc.fadeInSeconds > 0.001f ? (1.0f / desc.fadeInSeconds) : 0.0f;
                        slot.stoppingAfterFade = false;
                        slot.paused = desc.startPaused;
                        slot.state = desc.startPaused ? AudioVoiceState.Paused : AudioVoiceState.Playing;

                        var len = MiniaudioApi.gm_sound_get_length_seconds(sound);
                        if (len > 0.0f)
                        {
                            _clipLengths[clipHandle] = len;
                        }

                        ConfigureSoundLocked(sound, in clip, in desc, slot.targetVolume * slot.fadeVolume);
                        if (!desc.startPaused && MiniaudioApi.gm_sound_start(sound) != 0)
                        {
                            Logger.Warning($"Miniaudio failed to start voice for audio asset {clip.assetId}.");
                        }

                        result = new Handle<AudioVoice>(slotIndex, slot.generation);
                    }
                }
            }
        }

        if (notifyFailedLazy)
        {
            _onLazyVoiceFinished?.Invoke(lazyAssetId);
        }

        return result;
    }

    public void Stop(Handle<AudioVoice> handle, float fadeOutSeconds = 0.0f)
    {
        if (handle.IsInvalid)
        {
            return;
        }

        List<Guid>? finished = null;
        lock (_syncLock)
        {
            if (!_initialized || !TryGetVoiceIndexLocked(handle, out var slotIndex))
            {
                return;
            }

            StopOrFadeVoiceLocked(slotIndex, fadeOutSeconds);
            finished = DrainFinishedLazyIdsLocked();
        }

        DispatchFinishedLazyIds(finished);
    }

    public void StopAll(float fadeOutSeconds = 0.0f) => StopFiltered(matchAll: true, AudioBus.Master, fadeOutSeconds);

    public void StopBus(AudioBus bus, float fadeOutSeconds = 0.0f) => StopFiltered(bus == AudioBus.Master, bus, fadeOutSeconds);

    public AudioVoiceState GetVoiceState(Handle<AudioVoice> handle)
    {
        if (handle.IsInvalid)
        {
            return AudioVoiceState.Invalid;
        }

        lock (_syncLock)
        {
            return TryGetVoiceIndexLocked(handle, out var idx) ? _voices[idx].state : AudioVoiceState.Stopped;
        }
    }

    public bool IsPlaying(Handle<AudioVoice> handle) => GetVoiceState(handle) is AudioVoiceState.Playing or AudioVoiceState.PendingLoad;

    public void SetPaused(Handle<AudioVoice> handle, bool paused)
    {
        lock (_syncLock)
        {
            if (!_initialized || !TryGetVoiceIndexLocked(handle, out var idx))
            {
                return;
            }

            ref var slot = ref _voices[idx];
            slot.paused = paused;
            if (paused)
            {
                slot.state = AudioVoiceState.Paused;
                _ = MiniaudioApi.gm_sound_stop(slot.sound);
            }
            else
            {
                slot.state = AudioVoiceState.Playing;
                if (MiniaudioApi.gm_sound_start(slot.sound) != 0)
                {
                    Logger.Warning("Miniaudio failed to resume paused voice.");
                }
            }
        }
    }

    public void SetVolume(Handle<AudioVoice> handle, float volume)
    {
        lock (_syncLock)
        {
            if (!_initialized || !TryGetVoiceIndexLocked(handle, out var idx))
            {
                return;
            }

            ref var slot = ref _voices[idx];
            slot.targetVolume = Math.Max(0.0f, volume);
            MiniaudioApi.gm_sound_set_volume(slot.sound, slot.targetVolume * slot.fadeVolume);
        }
    }

    public void SetPitch(Handle<AudioVoice> handle, float pitch)
    {
        lock (_syncLock)
        {
            if (!_initialized || !TryGetVoiceIndexLocked(handle, out var idx))
            {
                return;
            }

            MiniaudioApi.gm_sound_set_pitch(_voices[idx].sound, Math.Max(0.01f, pitch));
        }
    }

    public void SetDistance(Handle<AudioVoice> handle, float minDistance, float maxDistance)
    {
        lock (_syncLock)
        {
            if (!_initialized || !TryGetVoiceIndexLocked(handle, out var idx))
            {
                return;
            }

            ref var slot = ref _voices[idx];
            slot.desc.minDistance = minDistance;
            slot.desc.maxDistance = maxDistance;
            if (slot.desc.spatialMode == AudioSpatialMode.Spatial3D)
            {
                MiniaudioApi.gm_sound_set_spatialization(slot.sound, 1, MapRolloff(slot.desc.rolloffMode), minDistance, maxDistance, _config.rolloffScale);
            }
        }
    }

    public void SetTransform(Handle<AudioVoice> handle, float3 position, float3 velocity = default)
    {
        lock (_syncLock)
        {
            if (!_initialized || !TryGetVoiceIndexLocked(handle, out var idx))
            {
                return;
            }

            var zSign = _config.rightHanded ? 1.0f : -1.0f;
            var snd = _voices[idx].sound;
            MiniaudioApi.gm_sound_set_position(snd, position.x, position.y, position.z * zSign);
            MiniaudioApi.gm_sound_set_velocity(snd, velocity.x, velocity.y, velocity.z * zSign);
        }
    }

    public void SetLooping(Handle<AudioVoice> handle, bool loop)
    {
        lock (_syncLock)
        {
            if (!_initialized || !TryGetVoiceIndexLocked(handle, out var idx))
            {
                return;
            }

            ref var slot = ref _voices[idx];
            slot.desc.loop = loop;
            uint loopStart = 0;
            uint loopEnd = 0;
            if (_assetStore.TryGetClipSnapshot(slot.clipHandle, out var clip))
            {
                loopStart = clip.header.loopStartSamples;
                loopEnd = clip.header.loopEndSamples;
            }

            MiniaudioApi.gm_sound_set_looping(slot.sound, loop ? 1 : 0, loopStart, loopEnd);
        }
    }

    public void SetPlaybackTime(Handle<AudioVoice> handle, float seconds)
    {
        lock (_syncLock)
        {
            if (!_initialized || !TryGetVoiceIndexLocked(handle, out var idx))
            {
                return;
            }

            if (MiniaudioApi.gm_sound_seek_seconds(_voices[idx].sound, Math.Max(0.0f, seconds)) != 0)
            {
                Logger.Warning($"Miniaudio failed to seek voice to {seconds:F2}s.");
            }
        }
    }

    public float GetPlaybackTime(Handle<AudioVoice> handle)
    {
        lock (_syncLock)
        {
            if (!_initialized || !TryGetVoiceIndexLocked(handle, out var idx))
            {
                return 0.0f;
            }

            return MiniaudioApi.gm_sound_get_cursor_seconds(_voices[idx].sound);
        }
    }

    public bool TryGetClipLength(Handle<AudioClip> clipHandle, out float seconds)
    {
        lock (_syncLock)
        {
            if (_clipLengths.TryGetValue(clipHandle, out seconds) && seconds > 0.0f)
            {
                return true;
            }
        }

        if (_assetStore.TryGetClipSnapshot(clipHandle, out var clip) && clip.header.durationSeconds > 0.0f)
        {
            seconds = clip.header.durationSeconds;
            return true;
        }

        seconds = 0.0f;
        return false;
    }

    public void SetBusVolume(AudioBus bus, float volume)
    {
        var idx = ClampBusIndex(bus);
        lock (_syncLock)
        {
            _buses[idx].volume = Math.Max(0.0f, volume);
            if (_initialized)
            {
                MiniaudioApi.gm_bus_set_volume(_engine, idx, _buses[idx].muted ? 0.0f : _buses[idx].volume);
            }
        }
    }

    public float GetBusVolume(AudioBus bus)
    {
        var idx = ClampBusIndex(bus);
        lock (_syncLock)
        {
            return _buses[idx].volume;
        }
    }

    public void SetBusMuted(AudioBus bus, bool muted)
    {
        var idx = ClampBusIndex(bus);
        lock (_syncLock)
        {
            _buses[idx].muted = muted;
            if (_initialized)
            {
                MiniaudioApi.gm_bus_set_volume(_engine, idx, muted ? 0.0f : _buses[idx].volume);
            }
        }
    }

    public bool IsBusMuted(AudioBus bus)
    {
        var idx = ClampBusIndex(bus);
        lock (_syncLock)
        {
            return _buses[idx].muted;
        }
    }

    public void SetBusPaused(AudioBus bus, bool paused)
    {
        var idx = ClampBusIndex(bus);
        lock (_syncLock)
        {
            _buses[idx].paused = paused;
            if (_initialized)
            {
                MiniaudioApi.gm_bus_set_paused(_engine, idx, paused ? 1 : 0);
            }
        }
    }

    public void SetBusEq(AudioBus bus, in AudioBusEq eq)
    {
        var idx = ClampBusIndex(bus);
        lock (_syncLock)
        {
            if (!_initialized)
            {
                return;
            }

            if (eq.IsFlat)
            {
                MiniaudioApi.gm_bus_clear_eq(_engine, idx);
                return;
            }

            var native = new GmBusEq
            {
                low_gain_db = Math.Clamp(eq.lowGainDb, MIN_EQ_DB, MAX_EQ_DB),
                mid_gain_db = Math.Clamp(eq.midGainDb, MIN_EQ_DB, MAX_EQ_DB),
                high_gain_db = Math.Clamp(eq.highGainDb, MIN_EQ_DB, MAX_EQ_DB),
                low_crossover_hz = Math.Clamp(eq.lowCrossoverHz, MIN_CUTOFF_HZ, MAX_CUTOFF_HZ),
                high_crossover_hz = Math.Clamp(eq.highCrossoverHz, MIN_CUTOFF_HZ, MAX_CUTOFF_HZ),
            };
            MiniaudioApi.gm_bus_set_eq(_engine, idx, &native);
        }
    }

    public void ClearBusEq(AudioBus bus)
    {
        var idx = ClampBusIndex(bus);
        lock (_syncLock)
        {
            if (_initialized)
            {
                MiniaudioApi.gm_bus_clear_eq(_engine, idx);
            }
        }
    }

    public void SetBusLowPass(AudioBus bus, float cutoffHz, float resonance = 1.0f)
    {
        var idx = ClampBusIndex(bus);
        lock (_syncLock)
        {
            if (_initialized)
            {
                MiniaudioApi.gm_bus_set_low_pass(_engine, idx, Math.Clamp(cutoffHz, MIN_CUTOFF_HZ, MAX_CUTOFF_HZ), resonance);
            }
        }
    }

    public void ClearBusLowPass(AudioBus bus)
    {
        var idx = ClampBusIndex(bus);
        lock (_syncLock)
        {
            if (_initialized)
            {
                MiniaudioApi.gm_bus_clear_low_pass(_engine, idx);
            }
        }
    }

    public void SetVoiceLowPass(Handle<AudioVoice> handle, float cutoffHz, float resonance = 1.0f)
    {
        lock (_syncLock)
        {
            if (!_initialized || !TryGetVoiceIndexLocked(handle, out var idx))
            {
                return;
            }

            MiniaudioApi.gm_sound_set_low_pass(_voices[idx].sound, Math.Clamp(cutoffHz, MIN_CUTOFF_HZ, MAX_CUTOFF_HZ), resonance);
        }
    }

    public void ClearVoiceLowPass(Handle<AudioVoice> handle)
    {
        lock (_syncLock)
        {
            if (!_initialized || !TryGetVoiceIndexLocked(handle, out var idx))
            {
                return;
            }

            MiniaudioApi.gm_sound_clear_low_pass(_voices[idx].sound);
        }
    }

    public void SetListenerTransform(float3 position, float3 forward, float3 up, float3 velocity = default)
    {
        lock (_syncLock)
        {
            if (!_initialized)
            {
                return;
            }

            var zSign = _config.rightHanded ? 1.0f : -1.0f;
            MiniaudioApi.gm_engine_set_listener(_engine, position.x, position.y, position.z * zSign, forward.x, forward.y, forward.z * zSign, up.x, up.y, up.z * zSign, velocity.x, velocity.y, velocity.z * zSign);
        }
    }

    public void PreloadSound(Handle<AudioClip> clipHandle)
    {
        // miniaudio creates per-voice sound instances on Play; nothing extra to retain here.
    }

    public void ReleaseSound(Handle<AudioClip> clipHandle)
    {
        List<Guid>? finished = null;
        lock (_syncLock)
        {
            _clipLengths.Remove(clipHandle);
            for (var i = 0; i < _voices.Length; i++)
            {
                if (_voices[i].active && _voices[i].clipHandle == clipHandle)
                {
                    ReleaseVoiceSlotLocked(i, collectLazyNotification: true);
                }
            }

            finished = DrainFinishedLazyIdsLocked();
        }

        DispatchFinishedLazyIds(finished);
    }

    public void Update(float deltaTime)
    {
        List<Guid>? finished = null;
        lock (_syncLock)
        {
            if (!_initialized)
            {
                return;
            }

            var dt = Math.Max(0.0f, deltaTime);
            for (var i = 0; i < _voices.Length; i++)
            {
                ref var slot = ref _voices[i];
                if (!slot.active)
                {
                    continue;
                }

                if (slot.state == AudioVoiceState.Playing && !slot.desc.loop && MiniaudioApi.gm_sound_is_at_end(slot.sound) != 0)
                {
                    ReleaseVoiceSlotLocked(i, collectLazyNotification: true);
                    continue;
                }

                if (slot.fadeRate != 0.0f)
                {
                    slot.fadeVolume = Math.Clamp(slot.fadeVolume + slot.fadeRate * dt, 0.0f, 1.0f);
                    MiniaudioApi.gm_sound_set_volume(slot.sound, slot.targetVolume * slot.fadeVolume);

                    if (slot.fadeRate > 0.0f && slot.fadeVolume >= 1.0f)
                    {
                        slot.fadeRate = 0.0f;
                    }
                    else if (slot.fadeRate < 0.0f && slot.fadeVolume <= 0.0f)
                    {
                        slot.fadeRate = 0.0f;
                        if (slot.stoppingAfterFade)
                        {
                            ReleaseVoiceSlotLocked(i, collectLazyNotification: true);
                        }
                    }
                }
            }

            finished = DrainFinishedLazyIdsLocked();
        }

        DispatchFinishedLazyIds(finished);
    }

    public void Dispose()
    {
        lock (_syncLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            for (var i = 0; i < _voices.Length; i++)
            {
                if (_voices[i].active)
                {
                    ReleaseVoiceSlotLocked(i, collectLazyNotification: false);
                }
            }

            if (_engine != 0)
            {
                MiniaudioApi.gm_engine_destroy(_engine);
                _engine = 0;
            }

            _initialized = false;
            _clipLengths.Clear();
        }
    }

    private nint CreateSoundForClipLocked(in AudioClipData clip, in AudioPlayDesc desc, out int streamId)
    {
        streamId = 0;
        var busIdx = ClampBusIndex(desc.bus);
        var spatialize = desc.spatialMode == AudioSpatialMode.Spatial3D ? 1 : 0;

        if (clip.header.loadMode == AudioLoadMode.Stream && clip.CanStreamFromFile && _pageReader != null)
        {
            streamId = MiniaudioPackFileSystem.Register(_pageReader, clip.payload.BackingFileId, clip.payload.BackingFileOffset + clip.header.dataOffset, clip.DataByteSize);
            var sound = MiniaudioApi.gm_sound_create_from_callbacks(_engine, MiniaudioPackFileSystem.ReadCallback, MiniaudioPackFileSystem.SeekCallback, MiniaudioPackFileSystem.TellCallback, (void*)(nint)streamId, busIdx, spatialize);
            if (sound == 0)
            {
                MiniaudioPackFileSystem.Unregister(streamId);
                streamId = 0;
            }

            return sound;
        }

        var dataPtr = (byte*)clip.payload.Pointer + clip.header.dataOffset;
        var dataSize = clip.DataByteSize;
        if (dataPtr == null || dataSize <= 0)
        {
            return 0;
        }

        var preloadPcm = clip.header.loadMode == AudioLoadMode.Sample ? 1 : 0;
        return MiniaudioApi.gm_sound_create_from_memory(_engine, dataPtr, (nuint)dataSize, busIdx, spatialize, preloadPcm);
    }

    private void ConfigureSoundLocked(nint sound, in AudioClipData clip, in AudioPlayDesc desc, float initialVolume)
    {
        MiniaudioApi.gm_sound_set_volume(sound, initialVolume);
        MiniaudioApi.gm_sound_set_pitch(sound, Math.Max(0.01f, desc.pitch));
        MiniaudioApi.gm_sound_set_looping(sound, desc.loop ? 1 : 0, clip.header.loopStartSamples, clip.header.loopEndSamples);

        if (desc.spatialMode == AudioSpatialMode.Spatial3D)
        {
            var zSign = _config.rightHanded ? 1.0f : -1.0f;
            MiniaudioApi.gm_sound_set_spatialization(sound, 1, MapRolloff(desc.rolloffMode), desc.minDistance, desc.maxDistance, _config.rolloffScale);
            MiniaudioApi.gm_sound_set_position(sound, desc.position.x, desc.position.y, desc.position.z * zSign);
            MiniaudioApi.gm_sound_set_velocity(sound, desc.velocity.x, desc.velocity.y, desc.velocity.z * zSign);
        }
        else
        {
            MiniaudioApi.gm_sound_set_spatialization(sound, 0, 0, 0.0f, 0.0f, 0.0f);
        }

        if (desc.startTimeSeconds > 0.0f && MiniaudioApi.gm_sound_seek_seconds(sound, desc.startTimeSeconds) != 0)
        {
            Logger.Warning($"Miniaudio failed to seek sound to startTime {desc.startTimeSeconds:F2}s.");
        }
    }

    private void StopFiltered(bool matchAll, AudioBus bus, float fadeOutSeconds)
    {
        List<Guid>? finished = null;
        lock (_syncLock)
        {
            if (!_initialized)
            {
                return;
            }

            for (var i = 0; i < _voices.Length; i++)
            {
                if (_voices[i].active && (matchAll || _voices[i].desc.bus == bus))
                {
                    StopOrFadeVoiceLocked(i, fadeOutSeconds);
                }
            }

            finished = DrainFinishedLazyIdsLocked();
        }

        DispatchFinishedLazyIds(finished);
    }

    private void StopOrFadeVoiceLocked(int slotIndex, float fadeOutSeconds)
    {
        ref var slot = ref _voices[slotIndex];
        if (!slot.active)
        {
            return;
        }

        if (fadeOutSeconds > 0.001f)
        {
            slot.fadeRate = -(1.0f / fadeOutSeconds);
            slot.stoppingAfterFade = true;
            return;
        }

        ReleaseVoiceSlotLocked(slotIndex, collectLazyNotification: true);
    }

    private int AllocateVoiceSlotLocked()
    {
        for (var i = 0; i < _voices.Length; i++)
        {
            if (!_voices[i].active)
            {
                return i;
            }
        }

        return -1;
    }

    private bool TryGetVoiceIndexLocked(Handle<AudioVoice> handle, out int index)
    {
        index = handle.ID;
        if (index < 0 || index >= _voices.Length)
        {
            return false;
        }

        ref var slot = ref _voices[index];
        return slot.active && slot.generation == handle.Generation;
    }

    private void ReleaseVoiceSlotLocked(int slotIndex, bool collectLazyNotification)
    {
        ref var slot = ref _voices[slotIndex];
        if (collectLazyNotification && slot.lazyAssetId != Guid.Empty)
        {
            _finishedLazyIdsScratch.Add(slot.lazyAssetId);
        }

        if (slot.sound != 0)
        {
            MiniaudioApi.gm_sound_destroy(slot.sound);
            slot.sound = 0;
        }

        if (slot.streamId > 0)
        {
            MiniaudioPackFileSystem.Unregister(slot.streamId);
            slot.streamId = 0;
        }

        var nextGen = slot.generation + 1;
        if (nextGen <= 0)
        {
            nextGen = 1;
        }

        slot = default;
        slot.generation = nextGen;
    }

    private List<Guid>? DrainFinishedLazyIdsLocked()
    {
        if (_finishedLazyIdsScratch.Count == 0)
        {
            return null;
        }

        var copy = new List<Guid>(_finishedLazyIdsScratch);
        _finishedLazyIdsScratch.Clear();
        return copy;
    }

    private void DispatchFinishedLazyIds(List<Guid>? finished)
    {
        if (finished == null || _onLazyVoiceFinished == null)
        {
            return;
        }

        for (var i = 0; i < finished.Count; i++)
        {
            _onLazyVoiceFinished(finished[i]);
        }
    }

    private static int ClampBusIndex(AudioBus bus)
    {
        var idx = (int)bus;
        return idx < 0 || idx >= BUS_COUNT ? 0 : idx;
    }

    private static int MapRolloff(AudioRolloffMode mode)
    {
        return mode switch
        {
            AudioRolloffMode.Linear => 1,
            AudioRolloffMode.LinearSquare => 2,
            _ => 0,
        };
    }
}
