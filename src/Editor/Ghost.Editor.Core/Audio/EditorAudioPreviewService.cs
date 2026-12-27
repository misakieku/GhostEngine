using Ghost.Core;
using Ghost.Editor.Core.Services;
using Ghost.Engine.Audio;
using Ghost.Engine.Components;
using Ghost.Engine.Streaming;

namespace Ghost.Editor.Core.Audio;

/// <summary>
/// Editor-side audition controller wrapping the hosted <see cref="AudioService"/>.
/// Supports Project Browser clip playback and <see cref="AudioSource"/> component previews,
/// and automatically suspends/stops when out-of-process Play Mode is active.
/// </summary>
public sealed class EditorAudioPreviewService : IDisposable
{
    private readonly AudioService _audioService;
    private readonly AssetManager _assetManager;
    private readonly EditorAssetCatalog _assetCatalog;

    private IAssetEntry? _previewEntry;
    private Handle<AudioClip> _currentClip = Handle<AudioClip>.Invalid;
    private Handle<AudioVoice> _currentVoice = Handle<AudioVoice>.Invalid;
    private string _currentSourcePath = string.Empty;
    private float _volume = 0.85f;
    private float _sourceVolumeScale = 1.0f;
    private bool _loop;
    private bool _muted;
    private bool _suspendedForPlayMode;
    private bool _disposed;

    public string CurrentSourcePath => _currentSourcePath;
    public Handle<AudioClip> CurrentClip => _currentClip;
    public float Volume => _volume;
    public bool Loop => _loop;
    public bool IsMuted => _muted;
    public bool IsSuspendedForPlayMode => _suspendedForPlayMode;

    public bool IsPlaying => _currentVoice.IsValid && _audioService.GetVoiceState(_currentVoice) is AudioVoiceState.Playing or AudioVoiceState.PendingLoad;
    public bool IsPaused => _currentVoice.IsValid && _audioService.GetVoiceState(_currentVoice) == AudioVoiceState.Paused;
    public bool HasActiveVoice => _currentVoice.IsValid && _audioService.GetVoiceState(_currentVoice) is AudioVoiceState.Playing or AudioVoiceState.PendingLoad or AudioVoiceState.Paused;

    public float CurrentTime => _currentVoice.IsValid ? _audioService.GetPlaybackTime(_currentVoice) : 0.0f;
    public float Duration => _currentClip.IsValid && _audioService.TryGetClipLength(_currentClip, out var len) ? len : 0.0f;

    public event Action? StateChanged;

    public EditorAudioPreviewService(AudioService audioService, AssetManager assetManager, EditorAssetCatalog assetCatalog)
    {
        _audioService = audioService;
        _assetManager = assetManager;
        _assetCatalog = assetCatalog;
    }

    public bool PlayAsset(string fullSourcePath)
    {
        if (_disposed || _suspendedForPlayMode || string.IsNullOrWhiteSpace(fullSourcePath))
        {
            return false;
        }

        if (!_assetCatalog.TryGetBySourcePath(fullSourcePath, out var catalogEntry) || catalogEntry.Guid == Guid.Empty)
        {
            Logger.Warning($"[AudioPreview] Asset '{Path.GetFileName(fullSourcePath)}' is not indexed yet.");
            return false;
        }

        if (!_assetManager.TryResolveAsset(catalogEntry.Guid, out var entry) || entry.AssetType != AssetType.Audio)
        {
            entry?.Release();
            Logger.Warning($"[AudioPreview] Audio asset '{Path.GetFileName(fullSourcePath)}' is not baked or failed to resolve.");
            return false;
        }

        var clip = Handle<AudioClip>.Invalid;
        entry.ReadAssetData(ref clip);
        if (clip.IsInvalid)
        {
            entry.Release();
            return false;
        }

        Stop();
        _previewEntry = entry;
        _currentClip = clip;
        _currentSourcePath = fullSourcePath;
        _sourceVolumeScale = 1.0f;

        var desc = AudioPlayDesc.Default;
        desc.bus = AudioBus.UI;
        desc.volume = _volume;
        desc.loop = _loop;
        _currentVoice = _audioService.Play(_currentClip, in desc);
        StateChanged?.Invoke();
        return _currentVoice.IsValid;
    }

    public bool TogglePlayAsset(string fullSourcePath)
    {
        if (string.Equals(_currentSourcePath, fullSourcePath, StringComparison.OrdinalIgnoreCase) && HasActiveVoice)
        {
            TogglePause();
            return true;
        }

        return PlayAsset(fullSourcePath);
    }

    public bool TogglePreviewSource(in AudioSource source)
    {
        if (_disposed || _suspendedForPlayMode || source.clip.IsInvalid)
        {
            return false;
        }

        if (HasActiveVoice && _currentClip == source.clip && string.IsNullOrEmpty(_currentSourcePath))
        {
            Stop();
            return false;
        }

        Stop();
        _currentClip = source.clip;
        _currentSourcePath = string.Empty;
        _sourceVolumeScale = source.Mute ? 0.0f : source.volume;

        var desc = AudioPlayDesc.Default;
        desc.bus = source.bus;
        desc.volume = _sourceVolumeScale * _volume;
        desc.pitch = source.pitch;
        desc.loop = source.Loop;
        _currentVoice = _audioService.Play(_currentClip, in desc);
        StateChanged?.Invoke();
        return _currentVoice.IsValid;
    }

    public void TogglePause()
    {
        if (!_currentVoice.IsValid)
        {
            return;
        }

        var state = _audioService.GetVoiceState(_currentVoice);
        if (state == AudioVoiceState.Paused)
        {
            _audioService.SetPaused(_currentVoice, false);
            StateChanged?.Invoke();
        }
        else if (state == AudioVoiceState.Playing)
        {
            _audioService.SetPaused(_currentVoice, true);
            StateChanged?.Invoke();
        }
    }

    public void Stop()
    {
        if (_currentVoice.IsValid)
        {
            _audioService.Stop(_currentVoice);
            _currentVoice = Handle<AudioVoice>.Invalid;
        }

        _currentClip = Handle<AudioClip>.Invalid;
        _currentSourcePath = string.Empty;

        if (_previewEntry != null)
        {
            _previewEntry.Release();
            _previewEntry = null;
        }

        StateChanged?.Invoke();
    }

    public void Seek(float seconds)
    {
        if (_currentVoice.IsValid)
        {
            _audioService.SetPlaybackTime(_currentVoice, Math.Max(0.0f, seconds));
        }
    }

    public void SetVolume(float volume)
    {
        _volume = Math.Clamp(volume, 0.0f, 1.5f);
        if (_currentVoice.IsValid)
        {
            _audioService.SetVolume(_currentVoice, _sourceVolumeScale * _volume);
        }

        StateChanged?.Invoke();
    }

    public void SetLooping(bool loop)
    {
        _loop = loop;
        if (_currentVoice.IsValid)
        {
            _audioService.SetLooping(_currentVoice, loop);
        }

        StateChanged?.Invoke();
    }

    public void SetMuted(bool muted)
    {
        _muted = muted;
        _audioService.SetMasterMuted(muted);
        StateChanged?.Invoke();
    }

    public void SetSuspendedForPlayMode(bool suspended)
    {
        if (_suspendedForPlayMode == suspended)
        {
            return;
        }

        _suspendedForPlayMode = suspended;
        if (suspended)
        {
            Stop();
            _audioService.StopAll();
        }

        StateChanged?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
    }
}
