using Ghost.Core;
using Ghost.Engine.Streaming;
using Ghost.FMOD.Core;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.InteropServices;
using FmodError = Ghost.FMOD.Core.Error;
using FmodSystem = Ghost.FMOD.Core.System;

namespace Ghost.Engine.Audio.Backend;

/// <summary>
/// Internal FMOD Core backend owning the native <see cref="FmodSystem"/>, bus hierarchy, DSPs, voice slot pool,
/// non-blocking sound table, and deferred release queue. Sole type referencing <c>Ghost.FMOD</c> directly.
/// </summary>
internal sealed unsafe class FmodAudioBackend : IDisposable
{
    private const int BUS_COUNT = 6;
    private const float MIN_CUTOFF_HZ = 10.0f;
    private const float MAX_CUTOFF_HZ = 22000.0f;
    private const string VIRTUAL_STREAM_NAME = "__ghost_audio_stream__";

    private sealed class BusState
    {
        public ChannelGroup group;
        public DSP eqDsp;
        public DSP lowPassDsp;
        public bool hasEqDsp;
        public bool hasLowPassDsp;
        public float volume = 1.0f;
        public bool muted;
        public bool paused;
    }

    private sealed class SoundRecord
    {
        public Handle<AudioClip> clipHandle;
        public Guid assetId;
        public int contentVersion;
        public Sound sound;
        public OPENSTATE openState = OPENSTATE.LOADING;
        public int streamId;
        public void* ownedMemory;
        public bool freeMemoryOnReady;
        public bool isStream;
        public float lengthSeconds;
        public uint loopStartSamples;
        public uint loopEndSamples;
        public uint sampleRate;
        public int activeVoiceCount;
    }

    private struct VoiceSlot
    {
        public int generation;
        public bool active;
        public AudioVoiceState state;
        public AudioPlayDesc desc;
        public Handle<AudioClip> clipHandle;
        public Guid lazyAssetId;
        public SoundRecord? soundRecord;
        public Channel channel;
        public DSP lowPassDsp;
        public bool hasLowPassDsp;
        public bool pendingLowPass;
        public float pendingLowPassCutoff;
        public float pendingLowPassResonance;
        public float targetVolume;
        public float fadeVolume;
        public float fadeRate;
        public bool stoppingAfterFade;
        public bool paused;
    }

    private struct DeferredRelease
    {
        public Sound sound;
        public int streamId;
        public void* ownedMemory;
    }

    private readonly AudioConfig _config;
    private readonly AudioAssetStore _assetStore;
    private readonly IAsyncPageReader? _pageReader;
    private readonly Lock _syncLock = new();

    private FmodSystem _system;
    private DSP _masterLimiter;
    private bool _hasMasterLimiter;
    private bool _initialized;
    private bool _disposed;

    private readonly BusState[] _buses = new BusState[BUS_COUNT];
    private readonly Dictionary<Handle<AudioClip>, SoundRecord> _soundsByHandle = new();
    private readonly List<SoundRecord> _openingSounds = new();
    private readonly List<DeferredRelease> _deferredReleases = new();

    private VoiceSlot[] _voices;
    private readonly Stack<int> _freeVoiceSlots = new();
    private readonly List<int> _activeVoiceIndices = new();
    private readonly List<int> _pendingVoiceIndices = new();

    private readonly Action<Guid>? _onLazyVoiceFinished;

    public bool IsInitialized => _initialized;

    public FmodAudioBackend(in AudioConfig config, AudioAssetStore assetStore, IAsyncPageReader? pageReader, Action<Guid>? onLazyVoiceFinished = null)
    {
        _config = config;
        _assetStore = assetStore;
        _pageReader = pageReader;
        _onLazyVoiceFinished = onLazyVoiceFinished;

        var maxVoices = Math.Max(32, config.maxChannels);
        _voices = new VoiceSlot[maxVoices];
        for (var i = maxVoices - 1; i >= 0; i--)
        {
            _voices[i].generation = 1;
            _freeVoiceSlots.Push(i);
        }

        for (var i = 0; i < BUS_COUNT; i++)
        {
            _buses[i] = new BusState();
        }
    }

    public Result Initialize()
    {
        if (_initialized)
        {
            return Result.Success();
        }

        var res = Factory.System_Create(out _system);
        if (res != RESULT.OK)
        {
            return Result.Failure($"FMOD System_Create failed: {FmodError.String(res)}");
        }

        _system.setSoftwareChannels(Math.Max(16, _config.maxRealChannels));

        var initFlags = INITFLAGS.NORMAL | INITFLAGS.VOL0_BECOMES_VIRTUAL;
        if (_config.rightHanded)
        {
            initFlags |= INITFLAGS._3D_RIGHTHANDED;
        }

        res = _system.init(Math.Max(32, _config.maxChannels), initFlags, IntPtr.Zero);
        if (res != RESULT.OK)
        {
            _system.release();
            _system = default;
            return Result.Failure($"FMOD System.init failed: {FmodError.String(res)}");
        }

        _system.set3DSettings(_config.dopplerScale, _config.distanceFactor, _config.rolloffScale);

        res = _system.getMasterChannelGroup(out var masterGroup);
        if (res != RESULT.OK)
        {
            _system.release();
            _system = default;
            return Result.Failure($"FMOD getMasterChannelGroup failed: {FmodError.String(res)}");
        }

        _buses[(int)AudioBus.Master].group = masterGroup;

        if (_config.enableMasterLimiter)
        {
            if (_system.createDSPByType(DSP_TYPE.LIMITER, out _masterLimiter) == RESULT.OK)
            {
                _masterLimiter.setParameterFloat((int)DSP_LIMITER.CEILING, -0.5f);
                _masterLimiter.setParameterFloat((int)DSP_LIMITER.RELEASETIME, 50.0f);
                if (masterGroup.addDSP(0, _masterLimiter) == RESULT.OK)
                {
                    _hasMasterLimiter = true;
                }
                else
                {
                    _masterLimiter.release();
                    _masterLimiter = default;
                }
            }
        }

        CreateSubBus(AudioBus.Music, "Music", masterGroup);
        CreateSubBus(AudioBus.SFX, "SFX", masterGroup);
        CreateSubBus(AudioBus.UI, "UI", masterGroup);
        CreateSubBus(AudioBus.Ambience, "Ambience", masterGroup);
        CreateSubBus(AudioBus.Voice, "Voice", masterGroup);

        _initialized = true;
        return Result.Success();
    }

    private void CreateSubBus(AudioBus bus, string name, ChannelGroup masterGroup)
    {
        if (_system.createChannelGroup(name, out var group) == RESULT.OK)
        {
            masterGroup.addGroup(group, true, out _);
            _buses[(int)bus].group = group;
        }
    }

    public Handle<AudioVoice> Play(Handle<AudioClip> clipHandle, in AudioPlayDesc desc, Guid lazyAssetId = default)
    {
        if (!_initialized || clipHandle.IsInvalid)
        {
            return Handle<AudioVoice>.Invalid;
        }

        lock (_syncLock)
        {
            var slotIndex = AllocateVoiceSlot(clipHandle, in desc, lazyAssetId);
            if (slotIndex < 0)
            {
                return Handle<AudioVoice>.Invalid;
            }

            ref var slot = ref _voices[slotIndex];
            var handle = new Handle<AudioVoice>(slotIndex, slot.generation);

            var soundRecord = GetOrCreateSoundLocked(clipHandle);
            if (soundRecord != null && soundRecord.openState == OPENSTATE.READY)
            {
                if (!StartVoiceWithSoundLocked(slotIndex, soundRecord))
                {
                    ReleaseVoiceSlotLocked(slotIndex, notifyLazy: true);
                    return Handle<AudioVoice>.Invalid;
                }
            }
            else
            {
                slot.state = AudioVoiceState.PendingLoad;
                _pendingVoiceIndices.Add(slotIndex);
            }

            return handle;
        }
    }

    public void Stop(Handle<AudioVoice> handle, float fadeOutSeconds = 0.0f)
    {
        if (!_initialized || handle.IsInvalid)
        {
            return;
        }

        lock (_syncLock)
        {
            if (!TryGetVoiceIndexLocked(handle, out var slotIndex))
            {
                return;
            }

            ref var slot = ref _voices[slotIndex];
            if (slot.state == AudioVoiceState.PendingLoad)
            {
                ReleaseVoiceSlotLocked(slotIndex, notifyLazy: true);
                return;
            }

            if (fadeOutSeconds > 0.001f && slot.channel.hasHandle())
            {
                slot.stoppingAfterFade = true;
                slot.fadeRate = -MathF.Max(slot.fadeVolume, 0.01f) / fadeOutSeconds;
                return;
            }

            if (slot.channel.hasHandle())
            {
                slot.channel.stop();
            }

            ReleaseVoiceSlotLocked(slotIndex, notifyLazy: true);
        }
    }

    public void StopAll(float fadeOutSeconds = 0.0f)
    {
        if (!_initialized)
        {
            return;
        }

        lock (_syncLock)
        {
            for (var i = _activeVoiceIndices.Count - 1; i >= 0; i--)
            {
                var slotIndex = _activeVoiceIndices[i];
                ref var slot = ref _voices[slotIndex];
                if (fadeOutSeconds > 0.001f && slot.state != AudioVoiceState.PendingLoad && slot.channel.hasHandle())
                {
                    slot.stoppingAfterFade = true;
                    slot.fadeRate = -MathF.Max(slot.fadeVolume, 0.01f) / fadeOutSeconds;
                }
                else
                {
                    if (slot.channel.hasHandle())
                    {
                        slot.channel.stop();
                    }

                    ReleaseVoiceSlotLocked(slotIndex, notifyLazy: true);
                }
            }
        }
    }

    public void StopBus(AudioBus bus, float fadeOutSeconds = 0.0f)
    {
        if (!_initialized)
        {
            return;
        }

        lock (_syncLock)
        {
            for (var i = _activeVoiceIndices.Count - 1; i >= 0; i--)
            {
                var slotIndex = _activeVoiceIndices[i];
                ref var slot = ref _voices[slotIndex];
                if (bus != AudioBus.Master && slot.desc.bus != bus)
                {
                    continue;
                }

                if (fadeOutSeconds > 0.001f && slot.state != AudioVoiceState.PendingLoad && slot.channel.hasHandle())
                {
                    slot.stoppingAfterFade = true;
                    slot.fadeRate = -MathF.Max(slot.fadeVolume, 0.01f) / fadeOutSeconds;
                }
                else
                {
                    if (slot.channel.hasHandle())
                    {
                        slot.channel.stop();
                    }

                    ReleaseVoiceSlotLocked(slotIndex, notifyLazy: true);
                }
            }
        }
    }

    public AudioVoiceState GetVoiceState(Handle<AudioVoice> handle)
    {
        if (!_initialized || handle.IsInvalid)
        {
            return AudioVoiceState.Invalid;
        }

        lock (_syncLock)
        {
            return TryGetVoiceIndexLocked(handle, out var slotIndex) ? _voices[slotIndex].state : AudioVoiceState.Stopped;
        }
    }

    public bool IsPlaying(Handle<AudioVoice> handle)
    {
        var state = GetVoiceState(handle);
        return state is AudioVoiceState.Playing or AudioVoiceState.PendingLoad;
    }

    public void SetPaused(Handle<AudioVoice> handle, bool paused)
    {
        if (!_initialized || handle.IsInvalid)
        {
            return;
        }

        lock (_syncLock)
        {
            if (!TryGetVoiceIndexLocked(handle, out var slotIndex))
            {
                return;
            }

            ref var slot = ref _voices[slotIndex];
            slot.paused = paused;
            if (slot.state != AudioVoiceState.PendingLoad && slot.channel.hasHandle())
            {
                slot.channel.setPaused(paused);
                slot.state = paused ? AudioVoiceState.Paused : AudioVoiceState.Playing;
            }
        }
    }

    public void SetVolume(Handle<AudioVoice> handle, float volume)
    {
        if (!_initialized || handle.IsInvalid)
        {
            return;
        }

        lock (_syncLock)
        {
            if (!TryGetVoiceIndexLocked(handle, out var slotIndex))
            {
                return;
            }

            ref var slot = ref _voices[slotIndex];
            slot.targetVolume = Math.Max(0.0f, volume);
            slot.desc.volume = slot.targetVolume;
            if (slot.channel.hasHandle())
            {
                slot.channel.setVolume(slot.targetVolume * slot.fadeVolume);
            }
        }
    }

    public void SetPitch(Handle<AudioVoice> handle, float pitch)
    {
        if (!_initialized || handle.IsInvalid)
        {
            return;
        }

        lock (_syncLock)
        {
            if (!TryGetVoiceIndexLocked(handle, out var slotIndex))
            {
                return;
            }

            ref var slot = ref _voices[slotIndex];
            slot.desc.pitch = Math.Clamp(pitch, 0.01f, 8.0f);
            if (slot.channel.hasHandle())
            {
                slot.channel.setPitch(slot.desc.pitch);
            }
        }
    }

    public void SetTransform(Handle<AudioVoice> handle, float3 position, float3 velocity = default)
    {
        if (!_initialized || handle.IsInvalid)
        {
            return;
        }

        lock (_syncLock)
        {
            if (!TryGetVoiceIndexLocked(handle, out var slotIndex))
            {
                return;
            }

            ref var slot = ref _voices[slotIndex];
            slot.desc.position = position;
            slot.desc.velocity = velocity;
            if (slot.desc.spatialMode == AudioSpatialMode.Spatial3D && slot.channel.hasHandle())
            {
                var pos = ToVector(position);
                var vel = ToVector(velocity);
                slot.channel.set3DAttributes(ref pos, ref vel);
            }
        }
    }

    public void SetLooping(Handle<AudioVoice> handle, bool loop)
    {
        if (!_initialized || handle.IsInvalid)
        {
            return;
        }

        lock (_syncLock)
        {
            if (!TryGetVoiceIndexLocked(handle, out var slotIndex))
            {
                return;
            }

            ref var slot = ref _voices[slotIndex];
            slot.desc.loop = loop;
            if (slot.channel.hasHandle())
            {
                slot.channel.setMode(loop ? MODE.LOOP_NORMAL : MODE.LOOP_OFF);
                slot.channel.setLoopCount(loop ? -1 : 0);
            }
        }
    }

    public void SetPlaybackTime(Handle<AudioVoice> handle, float seconds)
    {
        if (!_initialized || handle.IsInvalid)
        {
            return;
        }

        lock (_syncLock)
        {
            if (!TryGetVoiceIndexLocked(handle, out var slotIndex))
            {
                return;
            }

            ref var slot = ref _voices[slotIndex];
            slot.desc.startTimeSeconds = Math.Max(0.0f, seconds);
            if (slot.channel.hasHandle())
            {
                slot.channel.setPosition((uint)(slot.desc.startTimeSeconds * 1000.0f), TIMEUNIT.MS);
            }
        }
    }

    public float GetPlaybackTime(Handle<AudioVoice> handle)
    {
        if (!_initialized || handle.IsInvalid)
        {
            return 0.0f;
        }

        lock (_syncLock)
        {
            if (!TryGetVoiceIndexLocked(handle, out var slotIndex))
            {
                return 0.0f;
            }

            ref var slot = ref _voices[slotIndex];
            if (!slot.channel.hasHandle())
            {
                return slot.desc.startTimeSeconds;
            }

            return slot.channel.getPosition(out var ms, TIMEUNIT.MS) == RESULT.OK ? ms * 0.001f : 0.0f;
        }
    }

    public bool TryGetClipLength(Handle<AudioClip> clipHandle, out float seconds)
    {
        seconds = 0.0f;
        if (!_initialized || clipHandle.IsInvalid)
        {
            return false;
        }

        lock (_syncLock)
        {
            if (_soundsByHandle.TryGetValue(clipHandle, out var record) && record.openState == OPENSTATE.READY)
            {
                seconds = record.lengthSeconds;
                return seconds > 0.0f;
            }
        }

        if (_assetStore.TryGetClipSnapshot(clipHandle, out var data) && data.header.durationSeconds > 0.0f)
        {
            seconds = data.header.durationSeconds;
            return true;
        }

        return false;
    }

    public void SetBusVolume(AudioBus bus, float volume)
    {
        if (!_initialized || (uint)bus >= BUS_COUNT)
        {
            return;
        }

        var state = _buses[(int)bus];
        state.volume = Math.Max(0.0f, volume);
        if (state.group.hasHandle())
        {
            state.group.setVolume(state.volume);
        }
    }

    public float GetBusVolume(AudioBus bus) => (uint)bus < BUS_COUNT ? _buses[(int)bus].volume : 0.0f;

    public void SetBusMuted(AudioBus bus, bool muted)
    {
        if (!_initialized || (uint)bus >= BUS_COUNT)
        {
            return;
        }

        var state = _buses[(int)bus];
        state.muted = muted;
        if (state.group.hasHandle())
        {
            state.group.setMute(muted);
        }
    }

    public bool IsBusMuted(AudioBus bus) => (uint)bus < BUS_COUNT && _buses[(int)bus].muted;

    public void SetBusPaused(AudioBus bus, bool paused)
    {
        if (!_initialized || (uint)bus >= BUS_COUNT)
        {
            return;
        }

        var state = _buses[(int)bus];
        state.paused = paused;
        if (state.group.hasHandle())
        {
            state.group.setPaused(paused);
        }
    }

    public void SetBusEq(AudioBus bus, in AudioBusEq eq)
    {
        if (!_initialized || (uint)bus >= BUS_COUNT)
        {
            return;
        }

        var state = _buses[(int)bus];
        if (!state.group.hasHandle())
        {
            return;
        }

        if (eq.IsFlat)
        {
            ClearBusEq(bus);
            return;
        }

        if (!state.hasEqDsp)
        {
            if (_system.createDSPByType(DSP_TYPE.THREE_EQ, out state.eqDsp) != RESULT.OK)
            {
                return;
            }

            if (state.group.addDSP(CHANNELCONTROL_DSP_INDEX.TAIL, state.eqDsp) != RESULT.OK)
            {
                state.eqDsp.release();
                state.eqDsp = default;
                return;
            }

            state.hasEqDsp = true;
        }

        state.eqDsp.setParameterFloat((int)DSP_THREE_EQ.LOWGAIN, Math.Clamp(eq.lowGainDb, -80.0f, 10.0f));
        state.eqDsp.setParameterFloat((int)DSP_THREE_EQ.MIDGAIN, Math.Clamp(eq.midGainDb, -80.0f, 10.0f));
        state.eqDsp.setParameterFloat((int)DSP_THREE_EQ.HIGHGAIN, Math.Clamp(eq.highGainDb, -80.0f, 10.0f));
        state.eqDsp.setParameterFloat((int)DSP_THREE_EQ.LOWCROSSOVER, Math.Clamp(eq.lowCrossoverHz, 10.0f, 22000.0f));
        state.eqDsp.setParameterFloat((int)DSP_THREE_EQ.HIGHCROSSOVER, Math.Clamp(eq.highCrossoverHz, 10.0f, 22000.0f));
        state.eqDsp.setBypass(false);
    }

    public void ClearBusEq(AudioBus bus)
    {
        if (!_initialized || (uint)bus >= BUS_COUNT)
        {
            return;
        }

        var state = _buses[(int)bus];
        if (state.hasEqDsp)
        {
            state.eqDsp.setBypass(true);
        }
    }

    public void SetBusLowPass(AudioBus bus, float cutoffHz, float resonance = 1.0f)
    {
        if (!_initialized || (uint)bus >= BUS_COUNT)
        {
            return;
        }

        var state = _buses[(int)bus];
        if (!state.group.hasHandle())
        {
            return;
        }

        if (cutoffHz >= MAX_CUTOFF_HZ - 1.0f)
        {
            ClearBusLowPass(bus);
            return;
        }

        if (!state.hasLowPassDsp)
        {
            if (_system.createDSPByType(DSP_TYPE.LOWPASS, out state.lowPassDsp) != RESULT.OK)
            {
                return;
            }

            if (state.group.addDSP(CHANNELCONTROL_DSP_INDEX.TAIL, state.lowPassDsp) != RESULT.OK)
            {
                state.lowPassDsp.release();
                state.lowPassDsp = default;
                return;
            }

            state.hasLowPassDsp = true;
        }

        state.lowPassDsp.setParameterFloat((int)DSP_LOWPASS.CUTOFF, Math.Clamp(cutoffHz, MIN_CUTOFF_HZ, MAX_CUTOFF_HZ));
        state.lowPassDsp.setParameterFloat((int)DSP_LOWPASS.RESONANCE, Math.Clamp(resonance, 1.0f, 10.0f));
        state.lowPassDsp.setBypass(false);
    }

    public void ClearBusLowPass(AudioBus bus)
    {
        if (!_initialized || (uint)bus >= BUS_COUNT)
        {
            return;
        }

        var state = _buses[(int)bus];
        if (state.hasLowPassDsp)
        {
            state.lowPassDsp.setBypass(true);
        }
    }

    public void SetVoiceLowPass(Handle<AudioVoice> handle, float cutoffHz, float resonance = 1.0f)
    {
        if (!_initialized || handle.IsInvalid)
        {
            return;
        }

        lock (_syncLock)
        {
            if (!TryGetVoiceIndexLocked(handle, out var slotIndex))
            {
                return;
            }

            ref var slot = ref _voices[slotIndex];
            if (cutoffHz >= MAX_CUTOFF_HZ - 1.0f)
            {
                slot.pendingLowPass = false;
                if (slot.hasLowPassDsp)
                {
                    slot.lowPassDsp.setBypass(true);
                }

                return;
            }

            slot.pendingLowPass = true;
            slot.pendingLowPassCutoff = Math.Clamp(cutoffHz, MIN_CUTOFF_HZ, MAX_CUTOFF_HZ);
            slot.pendingLowPassResonance = Math.Clamp(resonance, 1.0f, 10.0f);

            if (slot.channel.hasHandle())
            {
                ApplyVoiceLowPassLocked(ref slot);
            }
        }
    }

    public void ClearVoiceLowPass(Handle<AudioVoice> handle)
    {
        if (!_initialized || handle.IsInvalid)
        {
            return;
        }

        lock (_syncLock)
        {
            if (!TryGetVoiceIndexLocked(handle, out var slotIndex))
            {
                return;
            }

            ref var slot = ref _voices[slotIndex];
            slot.pendingLowPass = false;
            if (slot.hasLowPassDsp)
            {
                slot.lowPassDsp.setBypass(true);
            }
        }
    }

    public void SetListenerTransform(float3 position, float3 forward, float3 up, float3 velocity = default)
    {
        if (!_initialized)
        {
            return;
        }

        var pos = ToVector(position);
        var vel = ToVector(velocity);
        var fwd = ToVector(math.normalizesafe(forward, new float3(0.0f, 0.0f, 1.0f)));
        var u = ToVector(math.normalizesafe(up, new float3(0.0f, 1.0f, 0.0f)));
        _system.set3DListenerAttributes(0, ref pos, ref vel, ref fwd, ref u);
    }

    public void PreloadSound(Handle<AudioClip> clipHandle)
    {
        if (!_initialized || clipHandle.IsInvalid)
        {
            return;
        }

        lock (_syncLock)
        {
            GetOrCreateSoundLocked(clipHandle);
        }
    }

    public void ReleaseSound(Handle<AudioClip> clipHandle)
    {
        if (!_initialized || clipHandle.IsInvalid)
        {
            return;
        }

        lock (_syncLock)
        {
            if (_soundsByHandle.Remove(clipHandle, out var record))
            {
                EnqueueSoundReleaseLocked(record);
            }
        }
    }

    public void Update(float deltaTime)
    {
        if (!_initialized)
        {
            return;
        }

        lock (_syncLock)
        {
            PollOpeningSoundsLocked();
            StartPendingVoicesLocked();
            UpdateActiveVoicesLocked(deltaTime);
            FlushDeferredReleasesLocked();
        }

        _system.update();
    }

    private SoundRecord? GetOrCreateSoundLocked(Handle<AudioClip> clipHandle)
    {
        if (!_assetStore.TryGetClipSnapshot(clipHandle, out var data) || !data.IsLoaded)
        {
            return null;
        }

        if (_soundsByHandle.TryGetValue(clipHandle, out var existing))
        {
            if (existing.contentVersion == data.contentVersion)
            {
                return existing;
            }

            // Content was hot-reloaded; retire the old sound safely and open the updated version.
            _soundsByHandle.Remove(clipHandle);
            EnqueueSoundReleaseLocked(existing);
        }

        var record = CreateSoundNonBlockingLocked(clipHandle, in data);
        if (record != null)
        {
            _soundsByHandle[clipHandle] = record;
            _openingSounds.Add(record);
        }

        return record;
    }

    private SoundRecord? CreateSoundNonBlockingLocked(Handle<AudioClip> clipHandle, in AudioClipData data)
    {
        var dataOffset = Math.Clamp(data.header.dataOffset, 0L, data.payload.Size);
        var dataSize = data.header.dataSize > 0 ? Math.Min(data.header.dataSize, data.payload.Size - dataOffset) : data.payload.Size - dataOffset;
        if (dataSize <= 0)
        {
            return null;
        }

        var loadMode = data.header.loadMode;
        var mode = MODE.DEFAULT | MODE.NONBLOCKING;
        var isStream = loadMode == AudioLoadMode.Stream;

        switch (loadMode)
        {
            case AudioLoadMode.Stream:
                mode |= MODE.CREATESTREAM;
                break;
            case AudioLoadMode.CompressedSample:
                mode |= MODE.CREATECOMPRESSEDSAMPLE;
                break;
            default:
                mode |= MODE.CREATESAMPLE;
                break;
        }

        var exinfo = new CREATESOUNDEXINFO
        {
            cbsize = Marshal.SizeOf<CREATESOUNDEXINFO>(),
        };

        var streamId = 0;
        void* ownedMemory = null;
        var freeMemoryOnReady = false;
        Sound sound;
        RESULT res;

        if (isStream && data.CanStreamFromFile && _pageReader != null)
        {
            streamId = FmodPackFileSystem.RegisterStream(_pageReader, data.payload.BackingFileId, data.payload.BackingFileOffset + dataOffset, dataSize);
            FmodPackFileSystem.PopulateExInfo(ref exinfo, streamId);
            exinfo.filebuffersize = Math.Max(4096, _config.streamBufferSizeBytes);
            exinfo.decodebuffersize = (uint)Math.Max(4096, _config.streamBufferSizeBytes);
            res = _system.createStream(VIRTUAL_STREAM_NAME, mode, ref exinfo, out sound);
        }
        else
        {
            // Copy into backend-owned native memory so concurrent hot-reload or unload cannot invalidate the buffer mid-open.
            ownedMemory = NativeMemory.Alloc((nuint)dataSize);
            Buffer.MemoryCopy(data.payload.Pointer + dataOffset, ownedMemory, dataSize, dataSize);
            exinfo.length = (uint)Math.Clamp(dataSize, 0L, uint.MaxValue);
            mode |= MODE.OPENMEMORY;

            if (isStream)
            {
                freeMemoryOnReady = false;
                res = _system.createStream((IntPtr)ownedMemory, mode, ref exinfo, out sound);
            }
            else
            {
                freeMemoryOnReady = true;
                res = _system.createSound((IntPtr)ownedMemory, mode, ref exinfo, out sound);
            }
        }

        if (res != RESULT.OK)
        {
            if (streamId > 0)
            {
                FmodPackFileSystem.UnregisterStream(streamId);
            }

            if (ownedMemory != null)
            {
                NativeMemory.Free(ownedMemory);
            }

            Logger.Error($"FMOD failed to create sound for asset {data.assetId}: {FmodError.String(res)}");
            return null;
        }

        return new SoundRecord
        {
            clipHandle = clipHandle,
            assetId = data.assetId,
            contentVersion = data.contentVersion,
            sound = sound,
            openState = OPENSTATE.LOADING,
            streamId = streamId,
            ownedMemory = ownedMemory,
            freeMemoryOnReady = freeMemoryOnReady,
            isStream = isStream,
            lengthSeconds = data.header.durationSeconds,
            loopStartSamples = data.header.loopStartSamples,
            loopEndSamples = data.header.loopEndSamples,
            sampleRate = data.header.sampleRate,
        };
    }

    private void PollOpeningSoundsLocked()
    {
        for (var i = _openingSounds.Count - 1; i >= 0; i--)
        {
            var record = _openingSounds[i];
            if (!record.sound.hasHandle())
            {
                _openingSounds.RemoveAt(i);
                continue;
            }

            var res = record.sound.getOpenState(out var openState, out _, out _, out _);
            if (res != RESULT.OK)
            {
                record.openState = OPENSTATE.ERROR;
                _openingSounds.RemoveAt(i);
                continue;
            }

            record.openState = openState;
            if (openState == OPENSTATE.READY)
            {
                if (record.sound.getLength(out var lengthMs, TIMEUNIT.MS) == RESULT.OK)
                {
                    record.lengthSeconds = lengthMs * 0.001f;
                }

                if (record.loopEndSamples > record.loopStartSamples)
                {
                    record.sound.setLoopPoints(record.loopStartSamples, TIMEUNIT.PCM, record.loopEndSamples, TIMEUNIT.PCM);
                }

                if (record.freeMemoryOnReady && record.ownedMemory != null)
                {
                    NativeMemory.Free(record.ownedMemory);
                    record.ownedMemory = null;
                }

                _openingSounds.RemoveAt(i);
            }
            else if (openState == OPENSTATE.ERROR)
            {
                Logger.Error($"FMOD async open failed for audio asset {record.assetId}.");
                if (record.ownedMemory != null)
                {
                    NativeMemory.Free(record.ownedMemory);
                    record.ownedMemory = null;
                }

                _openingSounds.RemoveAt(i);
            }
        }
    }

    private void StartPendingVoicesLocked()
    {
        for (var i = _pendingVoiceIndices.Count - 1; i >= 0; i--)
        {
            var slotIndex = _pendingVoiceIndices[i];
            ref var slot = ref _voices[slotIndex];
            if (!slot.active || slot.state != AudioVoiceState.PendingLoad)
            {
                _pendingVoiceIndices.RemoveAt(i);
                continue;
            }

            var record = GetOrCreateSoundLocked(slot.clipHandle);
            if (record == null)
            {
                continue;
            }

            if (record.openState == OPENSTATE.ERROR)
            {
                _pendingVoiceIndices.RemoveAt(i);
                ReleaseVoiceSlotLocked(slotIndex, notifyLazy: true);
                continue;
            }

            if (record.openState == OPENSTATE.READY)
            {
                _pendingVoiceIndices.RemoveAt(i);
                if (!StartVoiceWithSoundLocked(slotIndex, record))
                {
                    ReleaseVoiceSlotLocked(slotIndex, notifyLazy: true);
                }
            }
        }
    }

    private bool StartVoiceWithSoundLocked(int slotIndex, SoundRecord record)
    {
        ref var slot = ref _voices[slotIndex];
        var busGroup = _buses[(int)slot.desc.bus].group;

        var res = _system.playSound(record.sound, busGroup, paused: true, out var channel);
        if (res != RESULT.OK)
        {
            Logger.Error($"FMOD playSound failed for asset {record.assetId}: {FmodError.String(res)}");
            return false;
        }

        var mode = slot.desc.spatialMode == AudioSpatialMode.Spatial3D ? MODE._3D : MODE._2D;
        mode |= slot.desc.loop ? MODE.LOOP_NORMAL : MODE.LOOP_OFF;
        if (slot.desc.spatialMode == AudioSpatialMode.Spatial3D)
        {
            mode |= slot.desc.rolloffMode switch
            {
                AudioRolloffMode.Linear => MODE._3D_LINEARROLLOFF,
                AudioRolloffMode.LinearSquare => MODE._3D_LINEARSQUAREROLLOFF,
                _ => MODE._3D_INVERSEROLLOFF,
            };
        }

        channel.setMode(mode);
        channel.setLoopCount(slot.desc.loop ? -1 : 0);
        channel.setPriority(Math.Clamp(slot.desc.priority, 0, 256));
        channel.setPitch(Math.Clamp(slot.desc.pitch, 0.01f, 8.0f));

        if (slot.desc.spatialMode == AudioSpatialMode.Spatial3D)
        {
            channel.set3DMinMaxDistance(Math.Max(0.01f, slot.desc.minDistance), Math.Max(slot.desc.minDistance + 0.01f, slot.desc.maxDistance));
            var pos = ToVector(slot.desc.position);
            var vel = ToVector(slot.desc.velocity);
            channel.set3DAttributes(ref pos, ref vel);
        }

        if (slot.desc.startTimeSeconds > 0.0f)
        {
            channel.setPosition((uint)(slot.desc.startTimeSeconds * 1000.0f), TIMEUNIT.MS);
        }

        slot.targetVolume = Math.Max(0.0f, slot.desc.volume);
        if (slot.desc.fadeInSeconds > 0.001f)
        {
            slot.fadeVolume = 0.0f;
            slot.fadeRate = 1.0f / slot.desc.fadeInSeconds;
        }
        else
        {
            slot.fadeVolume = 1.0f;
            slot.fadeRate = 0.0f;
        }

        channel.setVolume(slot.targetVolume * slot.fadeVolume);

        slot.channel = channel;
        slot.soundRecord = record;
        record.activeVoiceCount++;

        if (slot.pendingLowPass)
        {
            ApplyVoiceLowPassLocked(ref slot);
        }

        var startPaused = slot.desc.startPaused || slot.paused;
        channel.setPaused(startPaused);
        slot.state = startPaused ? AudioVoiceState.Paused : AudioVoiceState.Playing;
        return true;
    }

    private void UpdateActiveVoicesLocked(float deltaTime)
    {
        for (var i = _activeVoiceIndices.Count - 1; i >= 0; i--)
        {
            var slotIndex = _activeVoiceIndices[i];
            ref var slot = ref _voices[slotIndex];
            if (!slot.active || slot.state == AudioVoiceState.PendingLoad)
            {
                continue;
            }

            if (!slot.channel.hasHandle() || slot.channel.isPlaying(out var playing) != RESULT.OK || !playing)
            {
                ReleaseVoiceSlotLocked(slotIndex, notifyLazy: true);
                continue;
            }

            if (slot.fadeRate != 0.0f && slot.state == AudioVoiceState.Playing)
            {
                slot.fadeVolume = Math.Clamp(slot.fadeVolume + slot.fadeRate * deltaTime, 0.0f, 1.0f);
                slot.channel.setVolume(slot.targetVolume * slot.fadeVolume);

                if (slot.stoppingAfterFade && slot.fadeVolume <= 0.001f)
                {
                    slot.channel.stop();
                    ReleaseVoiceSlotLocked(slotIndex, notifyLazy: true);
                    continue;
                }

                if (!slot.stoppingAfterFade && slot.fadeVolume >= 1.0f)
                {
                    slot.fadeRate = 0.0f;
                }
            }
        }
    }

    private void ApplyVoiceLowPassLocked(ref VoiceSlot slot)
    {
        if (!slot.hasLowPassDsp)
        {
            if (_system.createDSPByType(DSP_TYPE.LOWPASS, out slot.lowPassDsp) != RESULT.OK)
            {
                return;
            }

            if (slot.channel.addDSP(CHANNELCONTROL_DSP_INDEX.TAIL, slot.lowPassDsp) != RESULT.OK)
            {
                slot.lowPassDsp.release();
                slot.lowPassDsp = default;
                return;
            }

            slot.hasLowPassDsp = true;
        }

        slot.lowPassDsp.setParameterFloat((int)DSP_LOWPASS.CUTOFF, slot.pendingLowPassCutoff);
        slot.lowPassDsp.setParameterFloat((int)DSP_LOWPASS.RESONANCE, slot.pendingLowPassResonance);
        slot.lowPassDsp.setBypass(false);
    }

    private void EnqueueSoundReleaseLocked(SoundRecord record)
    {
        _openingSounds.Remove(record);
        if (!record.sound.hasHandle())
        {
            if (record.streamId > 0)
            {
                FmodPackFileSystem.UnregisterStream(record.streamId);
            }

            if (record.ownedMemory != null)
            {
                NativeMemory.Free(record.ownedMemory);
                record.ownedMemory = null;
            }

            return;
        }

        _deferredReleases.Add(new DeferredRelease
        {
            sound = record.sound,
            streamId = record.streamId,
            ownedMemory = record.ownedMemory,
        });
        record.sound = default;
        record.streamId = 0;
        record.ownedMemory = null;
    }

    private void FlushDeferredReleasesLocked()
    {
        for (var i = _deferredReleases.Count - 1; i >= 0; i--)
        {
            var item = _deferredReleases[i];
            if (item.sound.hasHandle())
            {
                var res = item.sound.getOpenState(out var openState, out _, out _, out _);
                if (res == RESULT.OK && openState is OPENSTATE.LOADING or OPENSTATE.CONNECTING or OPENSTATE.BUFFERING or OPENSTATE.SEEKING or OPENSTATE.SETPOSITION)
                {
                    continue;
                }

                item.sound.release();
            }

            if (item.streamId > 0)
            {
                FmodPackFileSystem.UnregisterStream(item.streamId);
            }

            if (item.ownedMemory != null)
            {
                NativeMemory.Free(item.ownedMemory);
            }

            _deferredReleases.RemoveAt(i);
        }
    }

    private int AllocateVoiceSlot(Handle<AudioClip> clipHandle, in AudioPlayDesc desc, Guid lazyAssetId)
    {
        if (_freeVoiceSlots.Count == 0)
        {
            return -1;
        }

        var slotIndex = _freeVoiceSlots.Pop();
        ref var slot = ref _voices[slotIndex];
        slot.active = true;
        slot.state = AudioVoiceState.PendingLoad;
        slot.desc = desc;
        slot.clipHandle = clipHandle;
        slot.lazyAssetId = lazyAssetId;
        slot.soundRecord = null;
        slot.channel = default;
        slot.lowPassDsp = default;
        slot.hasLowPassDsp = false;
        slot.pendingLowPass = false;
        slot.targetVolume = Math.Max(0.0f, desc.volume);
        slot.fadeVolume = 1.0f;
        slot.fadeRate = 0.0f;
        slot.stoppingAfterFade = false;
        slot.paused = desc.startPaused;
        _activeVoiceIndices.Add(slotIndex);
        return slotIndex;
    }

    private void ReleaseVoiceSlotLocked(int slotIndex, bool notifyLazy)
    {
        ref var slot = ref _voices[slotIndex];
        if (!slot.active)
        {
            return;
        }

        var lazyId = slot.lazyAssetId;

        if (slot.hasLowPassDsp)
        {
            if (slot.channel.hasHandle())
            {
                slot.channel.removeDSP(slot.lowPassDsp);
            }

            slot.lowPassDsp.release();
            slot.lowPassDsp = default;
            slot.hasLowPassDsp = false;
        }

        if (slot.soundRecord != null)
        {
            slot.soundRecord.activeVoiceCount = Math.Max(0, slot.soundRecord.activeVoiceCount - 1);
            slot.soundRecord = null;
        }

        slot.active = false;
        slot.state = AudioVoiceState.Stopped;
        slot.channel = default;
        slot.lazyAssetId = Guid.Empty;
        slot.generation++;
        if (slot.generation <= 0)
        {
            slot.generation = 1;
        }

        _activeVoiceIndices.Remove(slotIndex);
        _freeVoiceSlots.Push(slotIndex);

        if (notifyLazy && lazyId != Guid.Empty)
        {
            _onLazyVoiceFinished?.Invoke(lazyId);
        }
    }

    private bool TryGetVoiceIndexLocked(Handle<AudioVoice> handle, out int slotIndex)
    {
        slotIndex = handle.ID;
        if ((uint)slotIndex >= (uint)_voices.Length)
        {
            return false;
        }

        ref var slot = ref _voices[slotIndex];
        return slot.active && slot.generation == handle.Generation;
    }

    private static VECTOR ToVector(float3 v) => new() { x = v.x, y = v.y, z = v.z };

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (!_initialized)
        {
            return;
        }

        lock (_syncLock)
        {
            for (var i = _activeVoiceIndices.Count - 1; i >= 0; i--)
            {
                var slotIndex = _activeVoiceIndices[i];
                if (_voices[slotIndex].channel.hasHandle())
                {
                    _voices[slotIndex].channel.stop();
                }

                ReleaseVoiceSlotLocked(slotIndex, notifyLazy: false);
            }

            foreach (var record in _soundsByHandle.Values)
            {
                EnqueueSoundReleaseLocked(record);
            }

            _soundsByHandle.Clear();
            _openingSounds.Clear();
            _pendingVoiceIndices.Clear();

            // Give FMOD a final update tick before releasing remaining sounds and buses.
            _system.update();

            for (var i = _deferredReleases.Count - 1; i >= 0; i--)
            {
                var item = _deferredReleases[i];
                if (item.sound.hasHandle())
                {
                    item.sound.release();
                }

                if (item.streamId > 0)
                {
                    FmodPackFileSystem.UnregisterStream(item.streamId);
                }

                if (item.ownedMemory != null)
                {
                    NativeMemory.Free(item.ownedMemory);
                }
            }

            _deferredReleases.Clear();

            for (var i = 1; i < BUS_COUNT; i++)
            {
                var bus = _buses[i];
                if (bus.hasEqDsp)
                {
                    bus.group.removeDSP(bus.eqDsp);
                    bus.eqDsp.release();
                    bus.hasEqDsp = false;
                }

                if (bus.hasLowPassDsp)
                {
                    bus.group.removeDSP(bus.lowPassDsp);
                    bus.lowPassDsp.release();
                    bus.hasLowPassDsp = false;
                }

                if (bus.group.hasHandle())
                {
                    bus.group.release();
                    bus.group = default;
                }
            }

            var master = _buses[(int)AudioBus.Master];
            if (master.hasEqDsp)
            {
                master.group.removeDSP(master.eqDsp);
                master.eqDsp.release();
                master.hasEqDsp = false;
            }

            if (master.hasLowPassDsp)
            {
                master.group.removeDSP(master.lowPassDsp);
                master.lowPassDsp.release();
                master.hasLowPassDsp = false;
            }

            if (_hasMasterLimiter)
            {
                master.group.removeDSP(_masterLimiter);
                _masterLimiter.release();
                _hasMasterLimiter = false;
            }

            _system.release();
            _system = default;
            _initialized = false;
        }
    }
}
