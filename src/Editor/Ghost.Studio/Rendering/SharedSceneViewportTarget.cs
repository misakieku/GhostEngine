using Avalonia.Platform;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using Ghost.Core;
using Ghost.Editor.Core.Rendering;
using Ghost.Graphics;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.Mathematics;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Ghost.Studio.Rendering;

/// <summary>
/// Offscreen Scene View render target backed by a ring of D3D12 shared textures presented into an
/// Avalonia <see cref="CompositionDrawingSurface"/> without HWND airspace issues.
/// </summary>
public sealed class SharedSceneViewportTarget : ISceneViewportTarget, IDisposable
{
    private const uint MIN_DIMENSION = 64;
    private const uint MAX_DIMENSION = 8192;

    private enum PresentationMode
    {
        None = 0,
        TimelineSemaphores = 1,
        AsyncFenceAutomatic = 2,
        KeyedMutexBridge = 3,
        Unsupported = 4,
    }

    private struct ViewportSlot
    {
        public Handle<GPUTexture> TextureHandle;
        public nint SharedNtHandle;
        public D3D11KeyedMutexBridge.BridgeSlot? BridgeSlot;
        public ICompositionImportedGpuImage? ImportedImage;
        public Task? LastPresentTask;
        public ulong LastSubmittedEngineFenceValue;
        public ulong ExpectedAvaloniaFenceValue;
        public uint Width;
        public uint Height;
    }

    private sealed class RetiredTexture
    {
        public Handle<GPUTexture> TextureHandle;
        public nint SharedNtHandle;
        public D3D11KeyedMutexBridge.BridgeSlot? BridgeSlot;
        public ICompositionImportedGpuImage? ImportedImage;
        public Task? LastPresentTask;
        public Task? DisposeTask;
        public ulong RequiredEngineFenceValue;
        public ulong RequiredAvaloniaFenceValue;
        public int RetireDelayFrames;
    }

    private readonly ViewportSlot[] _slots;
    private readonly List<RetiredTexture> _retiredTextures = new List<RetiredTexture>();
    private readonly Lock _slotLock = new Lock();

    private Compositor? _compositor;
    private CompositionDrawingSurface? _surface;
    private ICompositionGpuInterop? _interop;
    private RenderEngine? _renderEngine;
    private IResourceDatabase? _resourceDatabase;

    private IFence? _engineDoneFence;
    private nint _engineDoneFenceNtHandle;
    private ICompositionImportedGpuSemaphore? _importedEngineDoneFence;

    private IFence? _avaloniaDoneFence;
    private nint _avaloniaDoneFenceNtHandle;
    private ICompositionImportedGpuSemaphore? _importedAvaloniaDoneFence;

    private IFence? _asyncWaitFence;
    private D3D11KeyedMutexBridge? _d3d11Bridge;
    private ulong? _preferredAdapterLuid;

    private PresentationMode _presentationMode = PresentationMode.None;
    private uint _requestedWidth = 1280;
    private uint _requestedHeight = 720;
    private ulong _nextEngineFenceValue;
    private ulong _nextAvaloniaFenceValue;
    private int _presentedFrameCount;
    private bool _isSurfaceAttached;
    private bool _disposed;

    /// <summary>
    /// Raised on completion of each compositor surface update with the cumulative presented frame count.
    /// </summary>
    public event Action<int>? FramePresented;

    /// <summary>
    /// Gets the cumulative number of frames presented to the Avalonia compositor surface.
    /// </summary>
    public int PresentedFrameCount => Volatile.Read(ref _presentedFrameCount);

    /// <summary>
    /// Gets a human-readable label describing the active GPU interop synchronization path.
    /// </summary>
    public string PresentationModeName
    {
        get
        {
            return _presentationMode switch
            {
                PresentationMode.TimelineSemaphores => "TimelineSemaphores",
                PresentationMode.AsyncFenceAutomatic => "AsyncFenceAutomatic",
                PresentationMode.KeyedMutexBridge => "KeyedMutexBridge (D3D12->D3D11)",
                PresentationMode.Unsupported => "Unsupported",
                _ => "Uninitialized",
            };
        }
    }

    /// <summary>
    /// Initializes a new <see cref="SharedSceneViewportTarget"/> with the specified frame-in-flight ring size.
    /// </summary>
    public SharedSceneViewportTarget(int frameBufferCount = 3)
    {
        var count = Math.Max(1, frameBufferCount);
        _slots = new ViewportSlot[count];
        for (var i = 0; i < count; i++)
        {
            _slots[i].TextureHandle = Handle<GPUTexture>.Invalid;
        }
    }

    /// <summary>
    /// Updates whether the host compositor visual is currently attached to an active visual tree.
    /// </summary>
    public void SetSurfaceAttached(bool isAttached)
    {
        lock (_slotLock)
        {
            _isSurfaceAttached = isAttached;
        }
    }

    /// <summary>
    /// Binds the Avalonia <see cref="Compositor"/>, <see cref="CompositionDrawingSurface"/>, and GPU interop interface,
    /// probes supported image/semaphore capabilities, and selects the optimal presentation synchronization path.
    /// </summary>
    public void AttachCompositor(Compositor compositor, CompositionDrawingSurface surface, ICompositionGpuInterop? interop)
    {
        lock (_slotLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            _compositor = compositor;
            _surface = surface;
            _interop = interop;

            if (interop == null)
            {
                _presentationMode = PresentationMode.Unsupported;
                Logger.Warning("Avalonia ICompositionGpuInterop is unavailable on this compositor; 3D viewport presentation is disabled.");
                return;
            }

            var luidText = FormatLuid(interop.DeviceLuid);
            _preferredAdapterLuid = interop.DeviceLuid is { Length: >= 8 } luidBytes ? BitConverter.ToUInt64(luidBytes, 0) : null;
            var imageTypes = string.Join(", ", interop.SupportedImageHandleTypes);
            var semaphoreTypes = string.Join(", ", interop.SupportedSemaphoreTypes);
            Logger.Info($"Avalonia GPU Interop: DeviceLuid={luidText}; SupportedImageHandleTypes=[{imageTypes}]; SupportedSemaphoreTypes=[{semaphoreTypes}]");

            for (var i = 0; i < interop.SupportedImageHandleTypes.Count; i++)
            {
                var imageType = interop.SupportedImageHandleTypes[i];
                var caps = interop.GetSynchronizationCapabilities(imageType);
                Logger.Info($"Avalonia GPU Interop SyncCaps[{imageType}] = {caps}");
            }

            var supportsD3D11Nt = ContainsHandleType(interop.SupportedImageHandleTypes, KnownPlatformGraphicsExternalImageHandleTypes.D3D11TextureNtHandle);
            var supportsD3D12FenceNt = ContainsHandleType(interop.SupportedSemaphoreTypes, KnownPlatformGraphicsExternalSemaphoreHandleTypes.Direct3D12FenceNtHandle);
            var d3d11SyncCaps = supportsD3D11Nt
                ? interop.GetSynchronizationCapabilities(KnownPlatformGraphicsExternalImageHandleTypes.D3D11TextureNtHandle)
                : default;

            if (supportsD3D11Nt && supportsD3D12FenceNt && d3d11SyncCaps.HasFlag(CompositionGpuImportedImageSynchronizationCapabilities.TimelineSemaphores))
            {
                _presentationMode = PresentationMode.TimelineSemaphores;
                Logger.Info("SharedSceneViewportTarget selected Path A: TimelineSemaphores (D3D11TextureNtHandle + Direct3D12FenceNtHandle).");
            }
            else if (supportsD3D11Nt && (d3d11SyncCaps.HasFlag(CompositionGpuImportedImageSynchronizationCapabilities.Automatic) || !d3d11SyncCaps.HasFlag(CompositionGpuImportedImageSynchronizationCapabilities.KeyedMutex)))
            {
                _presentationMode = PresentationMode.AsyncFenceAutomatic;
                Logger.Info($"SharedSceneViewportTarget selected Path B: AsyncFenceAutomatic (SyncCaps={d3d11SyncCaps}).");
            }
            else if (supportsD3D11Nt && d3d11SyncCaps.HasFlag(CompositionGpuImportedImageSynchronizationCapabilities.KeyedMutex))
            {
                _presentationMode = PresentationMode.KeyedMutexBridge;
                Logger.Info("SharedSceneViewportTarget selected Path C: KeyedMutexBridge (D3D12 shared fence -> D3D11 GPU copy -> IDXGIKeyedMutex -> Avalonia ANGLE).");
            }
            else
            {
                _presentationMode = PresentationMode.Unsupported;
                Logger.Warning($"SharedSceneViewportTarget selected Unsupported. ImageTypes=[{imageTypes}], SemaphoreTypes=[{semaphoreTypes}], D3D11NtSyncCaps={d3d11SyncCaps}.");
            }

            TryInitializeSyncObjectsLocked();
        }
    }

    /// <summary>
    /// Attaches the engine <see cref="RenderEngine"/>, initializes GPU synchronization fences, and subscribes to frame flush events.
    /// </summary>
    public void AttachRenderEngine(RenderEngine renderEngine)
    {
        lock (_slotLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_renderEngine != null)
            {
                _renderEngine.FrameFlushed -= HandleFrameFlushed;
            }

            _renderEngine = renderEngine;
            _resourceDatabase = renderEngine.GraphicsEngine.ResourceDatabase;
            renderEngine.FrameFlushed += HandleFrameFlushed;

            TryInitializeSyncObjectsLocked();
        }
    }

    /// <summary>
    /// Returns true if the ring slot corresponding to <paramref name="frameIndex"/> has finished both Avalonia composition and GPU readback.
    /// </summary>
    public bool IsSlotAvailable(int frameIndex)
    {
        lock (_slotLock)
        {
            if (_disposed)
            {
                return false;
            }

            ref readonly var slot = ref _slots[GetSlotIndex(frameIndex)];
            if (slot.LastPresentTask != null && !slot.LastPresentTask.IsCompleted)
            {
                return false;
            }

            if (_avaloniaDoneFence != null && slot.ExpectedAvaloniaFenceValue > 0 && _avaloniaDoneFence.CompletedValue < slot.ExpectedAvaloniaFenceValue)
            {
                return false;
            }

            return true;
        }
    }

    /// <summary>
    /// Records a requested viewport pixel size for deferred offscreen texture reallocation.
    /// </summary>
    public void RequestResize(uint width, uint height)
    {
        if (width == 0 || height == 0)
        {
            return;
        }

        _requestedWidth = Math.Clamp(width, MIN_DIMENSION, MAX_DIMENSION);
        _requestedHeight = Math.Clamp(height, MIN_DIMENSION, MAX_DIMENSION);
    }

    /// <inheritdoc />
    public bool EnsureTexture(RenderEngine renderEngine, int frameIndex = 0)
    {
        lock (_slotLock)
        {
            if (_disposed)
            {
                return false;
            }

            var database = renderEngine.GraphicsEngine.ResourceDatabase;
            _resourceDatabase = database;

            var targetW = _requestedWidth;
            var targetH = _requestedHeight;
            if (targetW == 0 || targetH == 0)
            {
                return false;
            }

            if (_interop == null || _presentationMode == PresentationMode.None || _presentationMode == PresentationMode.Unsupported)
            {
                return false;
            }

            TryInitializeSyncObjectsLocked();

            var slotIndex = GetSlotIndex(frameIndex);
            ref var slot = ref _slots[slotIndex];

            if (!Dispatcher.UIThread.CheckAccess())
            {
                return slot.TextureHandle.IsValid && slot.ImportedImage != null;
            }

            FlushRetiredTexturesLocked(database);

            if (slot.TextureHandle.IsValid && slot.ImportedImage != null && slot.Width == targetW && slot.Height == targetH)
            {
                return true;
            }

            var allocator = renderEngine.GraphicsEngine.ResourceAllocator;
            var desc = new TextureDesc
            {
                Width = targetW,
                Height = targetH,
                Slice = 1,
                MipLevels = 1,
                Dimension = TextureDimension.Texture2D,
                Format = TextureFormat.B8G8R8A8_UNorm,
                Usage = TextureUsage.RenderTarget | TextureUsage.ShaderResource,
            };

            var newTexture = allocator.CreateSharedTexture(in desc, out var ntHandle, $"AvaloniaViewport_Slot{slotIndex}_{targetW}x{targetH}");
            if (!newTexture.IsValid || ntHandle == 0)
            {
                if (newTexture.IsValid)
                {
                    database.ReleaseResource(newTexture.AsResource());
                }

                if (ntHandle != 0)
                {
                    CloseNativeHandle(ntHandle, "failed shared texture");
                }

                return false;
            }

            D3D11KeyedMutexBridge.BridgeSlot? bridgeSlot = null;
            nint avaloniaHandle = ntHandle;
            if (_presentationMode == PresentationMode.KeyedMutexBridge)
            {
                if (_d3d11Bridge == null)
                {
                    database.ReleaseResource(newTexture.AsResource());
                    CloseNativeHandle(ntHandle, "missing D3D11KeyedMutexBridge");
                    return false;
                }

                try
                {
                    bridgeSlot = _d3d11Bridge.CreateSlot(ntHandle, targetW, targetH);
                    avaloniaHandle = bridgeSlot.AvaloniaSharedNtHandle;
                }
                catch (Exception ex)
                {
                    Logger.Error($"Failed to create D3D11KeyedMutexBridge slot: {ex.Message}");
                    database.ReleaseResource(newTexture.AsResource());
                    CloseNativeHandle(ntHandle, "failed D3D11KeyedMutexBridge.CreateSlot");
                    return false;
                }
            }

            ICompositionImportedGpuImage importedImage;
            try
            {
                var platformHandle = new PlatformHandle(avaloniaHandle, KnownPlatformGraphicsExternalImageHandleTypes.D3D11TextureNtHandle);
                var imageProps = new PlatformGraphicsExternalImageProperties
                {
                    Width = (int)targetW,
                    Height = (int)targetH,
                    Format = PlatformGraphicsExternalImageFormat.B8G8R8A8UNorm,
                    TopLeftOrigin = true,
                };
                importedImage = _interop.ImportImage(platformHandle, imageProps);
            }
            catch (Exception ex)
            {
                Logger.Error($"Failed to import shared viewport texture into Avalonia compositor: {ex.Message}");
                bridgeSlot?.Dispose();
                database.ReleaseResource(newTexture.AsResource());
                CloseNativeHandle(ntHandle, "failed ImportImage");
                return false;
            }

            if (slot.TextureHandle.IsValid || slot.ImportedImage != null || slot.SharedNtHandle != 0 || slot.BridgeSlot != null)
            {
                _retiredTextures.Add(new RetiredTexture
                {
                    TextureHandle = slot.TextureHandle,
                    SharedNtHandle = slot.SharedNtHandle,
                    BridgeSlot = slot.BridgeSlot,
                    ImportedImage = slot.ImportedImage,
                    LastPresentTask = slot.LastPresentTask,
                    RequiredEngineFenceValue = slot.LastSubmittedEngineFenceValue,
                    RequiredAvaloniaFenceValue = slot.ExpectedAvaloniaFenceValue,
                    RetireDelayFrames = _slots.Length + 2,
                });
            }

            slot.TextureHandle = newTexture;
            slot.SharedNtHandle = ntHandle;
            slot.BridgeSlot = bridgeSlot;
            slot.ImportedImage = importedImage;
            slot.LastPresentTask = null;
            slot.LastSubmittedEngineFenceValue = 0;
            slot.ExpectedAvaloniaFenceValue = 0;
            slot.Width = targetW;
            slot.Height = targetH;

            return true;
        }
    }

    /// <inheritdoc />
    public Handle<GPUTexture> GetTextureHandle(int frameIndex = 0)
    {
        lock (_slotLock)
        {
            return _slots[GetSlotIndex(frameIndex)].TextureHandle;
        }
    }

    /// <inheritdoc />
    public uint2 GetCurrentSize(int frameIndex = 0)
    {
        lock (_slotLock)
        {
            ref readonly var slot = ref _slots[GetSlotIndex(frameIndex)];
            return new uint2(Math.Max(1u, slot.Width), Math.Max(1u, slot.Height));
        }
    }

    /// <summary>
    /// Gets the current allocated pixel width for the specified frame slot.
    /// </summary>
    public uint GetWidth(int frameIndex = 0)
    {
        lock (_slotLock)
        {
            return _slots[GetSlotIndex(frameIndex)].Width;
        }
    }

    /// <summary>
    /// Gets the current allocated pixel height for the specified frame slot.
    /// </summary>
    public uint GetHeight(int frameIndex = 0)
    {
        lock (_slotLock)
        {
            return _slots[GetSlotIndex(frameIndex)].Height;
        }
    }

    /// <summary>
    /// Unsubscribes from rendering events and releases all GPU and Avalonia compositor interop resources asynchronously.
    /// </summary>
    public async Task DisposeAsync()
    {
        RenderEngine? renderEngine;
        IResourceDatabase? database;
        List<Task> pendingTasks;
        List<IAsyncDisposable> asyncDisposables;
        List<Handle<GPUTexture>> texturesToRelease;
        List<nint> handlesToClose;
        List<D3D11KeyedMutexBridge.BridgeSlot> bridgeSlotsToDispose;
        D3D11KeyedMutexBridge? d3d11Bridge;
        IFence? engineFence;
        IFence? avaloniaFence;
        IFence? asyncWaitFence;

        lock (_slotLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            renderEngine = _renderEngine;
            _renderEngine = null;
            if (renderEngine != null)
            {
                renderEngine.FrameFlushed -= HandleFrameFlushed;
            }

            database = _resourceDatabase ?? renderEngine?.GraphicsEngine.ResourceDatabase;
            _resourceDatabase = null;

            pendingTasks = new List<Task>();
            asyncDisposables = new List<IAsyncDisposable>();
            texturesToRelease = new List<Handle<GPUTexture>>();
            handlesToClose = new List<nint>();
            bridgeSlotsToDispose = new List<D3D11KeyedMutexBridge.BridgeSlot>();

            for (var i = 0; i < _retiredTextures.Count; i++)
            {
                var retired = _retiredTextures[i];
                if (retired.LastPresentTask != null && !retired.LastPresentTask.IsCompleted)
                {
                    pendingTasks.Add(retired.LastPresentTask);
                }

                if (retired.DisposeTask != null && !retired.DisposeTask.IsCompleted)
                {
                    pendingTasks.Add(retired.DisposeTask);
                }

                if (retired.ImportedImage != null)
                {
                    asyncDisposables.Add(retired.ImportedImage);
                }

                if (retired.TextureHandle.IsValid)
                {
                    texturesToRelease.Add(retired.TextureHandle);
                }

                if (retired.SharedNtHandle != 0)
                {
                    handlesToClose.Add(retired.SharedNtHandle);
                }

                if (retired.BridgeSlot != null)
                {
                    bridgeSlotsToDispose.Add(retired.BridgeSlot);
                }
            }

            _retiredTextures.Clear();

            for (var i = 0; i < _slots.Length; i++)
            {
                ref var slot = ref _slots[i];
                if (slot.LastPresentTask != null && !slot.LastPresentTask.IsCompleted)
                {
                    pendingTasks.Add(slot.LastPresentTask);
                }

                if (slot.ImportedImage != null)
                {
                    asyncDisposables.Add(slot.ImportedImage);
                }

                if (slot.TextureHandle.IsValid)
                {
                    texturesToRelease.Add(slot.TextureHandle);
                }

                if (slot.SharedNtHandle != 0)
                {
                    handlesToClose.Add(slot.SharedNtHandle);
                }

                if (slot.BridgeSlot != null)
                {
                    bridgeSlotsToDispose.Add(slot.BridgeSlot);
                }

                slot = default;
                slot.TextureHandle = Handle<GPUTexture>.Invalid;
            }

            if (_importedEngineDoneFence != null)
            {
                asyncDisposables.Add(_importedEngineDoneFence);
                _importedEngineDoneFence = null;
            }

            if (_importedAvaloniaDoneFence != null)
            {
                asyncDisposables.Add(_importedAvaloniaDoneFence);
                _importedAvaloniaDoneFence = null;
            }

            engineFence = _engineDoneFence;
            _engineDoneFence = null;
            if (_engineDoneFenceNtHandle != 0)
            {
                handlesToClose.Add(_engineDoneFenceNtHandle);
                _engineDoneFenceNtHandle = 0;
            }

            avaloniaFence = _avaloniaDoneFence;
            _avaloniaDoneFence = null;
            if (_avaloniaDoneFenceNtHandle != 0)
            {
                handlesToClose.Add(_avaloniaDoneFenceNtHandle);
                _avaloniaDoneFenceNtHandle = 0;
            }

            asyncWaitFence = _asyncWaitFence;
            _asyncWaitFence = null;

            d3d11Bridge = _d3d11Bridge;
            _d3d11Bridge = null;

            _compositor = null;
            _surface = null;
            _interop = null;
        }

        if (pendingTasks.Count > 0)
        {
            try
            {
                await Task.WhenAny(Task.WhenAll(pendingTasks), Task.Delay(1000));
            }
            catch (Exception ex)
            {
                Logger.Warning($"Exception while awaiting pending viewport presentation tasks during disposal: {ex.Message}");
            }
        }

        for (var i = 0; i < asyncDisposables.Count; i++)
        {
            try
            {
                await asyncDisposables[i].DisposeAsync();
            }
            catch (Exception ex)
            {
                Logger.Warning($"Failed to dispose imported GPU interop resource: {ex.Message}");
            }
        }

        if (database != null)
        {
            for (var i = 0; i < texturesToRelease.Count; i++)
            {
                database.ReleaseResource(texturesToRelease[i].AsResource());
            }
        }

        if (renderEngine != null && !renderEngine.IsRunning)
        {
            renderEngine.GraphicsEngine.EndFrame(ulong.MaxValue);
        }

        engineFence?.Dispose();
        avaloniaFence?.Dispose();
        asyncWaitFence?.Dispose();

        for (var i = 0; i < bridgeSlotsToDispose.Count; i++)
        {
            bridgeSlotsToDispose[i].Dispose();
        }

        d3d11Bridge?.Dispose();

        for (var i = 0; i < handlesToClose.Count; i++)
        {
            CloseNativeHandle(handlesToClose[i], "SharedSceneViewportTarget disposal");
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            DisposeAsync().Wait(TimeSpan.FromSeconds(2));
        }
        catch (Exception ex)
        {
            Logger.Warning($"SharedSceneViewportTarget synchronous Dispose encountered an error: {ex.Message}");
        }
    }

    private void HandleFrameFlushed(IRenderDevice device, int frameSlotIndex, ulong logicalFrameIndex)
    {
        PresentationMode mode;
        CompositionDrawingSurface? surface;
        ICompositionImportedGpuImage? importedImage;
        IFence? engineFence;
        ICompositionImportedGpuSemaphore? importedEngineFence;
        ICompositionImportedGpuSemaphore? importedAvaloniaFence;
        IFence? asyncWaitFence;
        ulong engineFenceVal = 0;
        ulong avaloniaFenceVal = 0;

        lock (_slotLock)
        {
            if (_disposed || !_isSurfaceAttached || _surface == null || _surface.IsDisposed)
            {
                return;
            }

            mode = _presentationMode;
            if (mode == PresentationMode.None || mode == PresentationMode.Unsupported)
            {
                return;
            }

            var slotIndex = GetSlotIndex(frameSlotIndex);
            ref var slot = ref _slots[slotIndex];
            if (!slot.TextureHandle.IsValid || slot.ImportedImage == null)
            {
                return;
            }

            surface = _surface;
            importedImage = slot.ImportedImage;
            engineFence = _engineDoneFence;
            importedEngineFence = _importedEngineDoneFence;
            importedAvaloniaFence = _importedAvaloniaDoneFence;
            asyncWaitFence = _asyncWaitFence;

            if (mode == PresentationMode.TimelineSemaphores)
            {
                if (engineFence == null || importedEngineFence == null || importedAvaloniaFence == null)
                {
                    return;
                }

                engineFenceVal = ++_nextEngineFenceValue;
                avaloniaFenceVal = ++_nextAvaloniaFenceValue;
                slot.LastSubmittedEngineFenceValue = engineFenceVal;
                slot.ExpectedAvaloniaFenceValue = avaloniaFenceVal;

                device.GraphicsQueue.Signal(engineFence, engineFenceVal);

                var presentTask = DispatchTimelineUpdateToUiThread(surface, importedImage, importedEngineFence, engineFenceVal, importedAvaloniaFence, avaloniaFenceVal);
                slot.LastPresentTask = presentTask;
                AttachPresentCompletion(presentTask, slotIndex);
            }
            else if (mode == PresentationMode.AsyncFenceAutomatic)
            {
                if (asyncWaitFence == null)
                {
                    return;
                }

                engineFenceVal = ++_nextEngineFenceValue;
                slot.LastSubmittedEngineFenceValue = engineFenceVal;
                slot.ExpectedAvaloniaFenceValue = 0;

                device.GraphicsQueue.Signal(asyncWaitFence, engineFenceVal);

                var presentTask = PresentAfterFenceAsync(asyncWaitFence, engineFenceVal, surface, importedImage);
                slot.LastPresentTask = presentTask;
                AttachPresentCompletion(presentTask, slotIndex);
            }
            else if (mode == PresentationMode.KeyedMutexBridge)
            {
                var bridge = _d3d11Bridge;
                var bridgeSlot = slot.BridgeSlot;
                if (engineFence == null || bridge == null || bridgeSlot == null)
                {
                    return;
                }

                engineFenceVal = ++_nextEngineFenceValue;
                slot.LastSubmittedEngineFenceValue = engineFenceVal;
                slot.ExpectedAvaloniaFenceValue = 0;

                device.GraphicsQueue.Signal(engineFence, engineFenceVal);

                if (!bridge.CopyFromD3D12ToSlot(bridgeSlot, engineFenceVal))
                {
                    return;
                }

                var presentTask = DispatchKeyedMutexUpdateToUiThread(surface, importedImage);
                slot.LastPresentTask = presentTask;
                AttachPresentCompletion(presentTask, slotIndex);
            }
        }
    }

    private Task DispatchKeyedMutexUpdateToUiThread(CompositionDrawingSurface surface, ICompositionImportedGpuImage importedImage)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || surface.IsDisposed)
            {
                tcs.TrySetCanceled();
                return;
            }

            try
            {
                var updateTask = surface.UpdateWithKeyedMutexAsync(importedImage, 1, 0);
                _ = updateTask.ContinueWith(t =>
                {
                    if (t.IsFaulted)
                    {
                        tcs.TrySetException(t.Exception!.GetBaseException());
                    }
                    else if (t.IsCanceled)
                    {
                        tcs.TrySetCanceled();
                    }
                    else
                    {
                        tcs.TrySetResult();
                    }
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        }, DispatcherPriority.Send);

        return tcs.Task;
    }

    private Task DispatchTimelineUpdateToUiThread(CompositionDrawingSurface surface, ICompositionImportedGpuImage importedImage, ICompositionImportedGpuSemaphore importedEngineFence, ulong engineFenceVal, ICompositionImportedGpuSemaphore importedAvaloniaFence, ulong avaloniaFenceVal)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || surface.IsDisposed)
            {
                tcs.TrySetCanceled();
                return;
            }

            try
            {
                var updateTask = surface.UpdateWithTimelineSemaphoresAsync(importedImage, importedEngineFence, engineFenceVal, importedAvaloniaFence, avaloniaFenceVal);
                _ = updateTask.ContinueWith(t =>
                {
                    if (t.IsFaulted)
                    {
                        tcs.TrySetException(t.Exception!.GetBaseException());
                    }
                    else if (t.IsCanceled)
                    {
                        tcs.TrySetCanceled();
                    }
                    else
                    {
                        tcs.TrySetResult();
                    }
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        }, DispatcherPriority.Send);

        return tcs.Task;
    }

    private Task PresentAfterFenceAsync(IFence fence, ulong fenceValue, CompositionDrawingSurface surface, ICompositionImportedGpuImage importedImage)
    {
        return Task.Run(async () =>
        {
            await fence.WaitForValueAsync(fenceValue).ConfigureAwait(false);
            if (_disposed || surface.IsDisposed)
            {
                return;
            }

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_disposed || surface.IsDisposed)
                {
                    return Task.CompletedTask;
                }

                return surface.UpdateAsync(importedImage);
            }).ConfigureAwait(false);
        });
    }

    private void AttachPresentCompletion(Task presentTask, int slotIndex)
    {
        _ = presentTask.ContinueWith(t =>
        {
            if (t.IsFaulted)
            {
                ClearFailedAvaloniaFenceWait(slotIndex, presentTask);
                var ex = t.Exception?.GetBaseException();
                if (!_disposed && ex != null)
                {
                    Logger.Warning($"Avalonia surface update faulted: {ex.Message}");
                }

                return;
            }

            if (t.IsCanceled || _disposed)
            {
                ClearFailedAvaloniaFenceWait(slotIndex, presentTask);
                return;
            }

            var count = Interlocked.Increment(ref _presentedFrameCount);
            var handler = FramePresented;
            if (handler != null)
            {
                Dispatcher.UIThread.Post(() => handler(count), DispatcherPriority.Normal);
            }
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private void ClearFailedAvaloniaFenceWait(int slotIndex, Task presentTask)
    {
        lock (_slotLock)
        {
            if (_disposed)
            {
                return;
            }

            ref var slot = ref _slots[slotIndex];
            if (ReferenceEquals(slot.LastPresentTask, presentTask))
            {
                slot.ExpectedAvaloniaFenceValue = 0;
            }
        }
    }

    private void TryInitializeSyncObjectsLocked()
    {
        if (_renderEngine == null || _interop == null)
        {
            return;
        }

        if (_presentationMode == PresentationMode.TimelineSemaphores && _engineDoneFence == null)
        {
            var graphics = _renderEngine.GraphicsEngine;
            _engineDoneFence = graphics.CreateSharedFence(0, out _engineDoneFenceNtHandle);
            _avaloniaDoneFence = graphics.CreateSharedFence(0, out _avaloniaDoneFenceNtHandle);

            _importedEngineDoneFence = _interop.ImportSemaphore(new PlatformHandle(_engineDoneFenceNtHandle, KnownPlatformGraphicsExternalSemaphoreHandleTypes.Direct3D12FenceNtHandle));
            _importedAvaloniaDoneFence = _interop.ImportSemaphore(new PlatformHandle(_avaloniaDoneFenceNtHandle, KnownPlatformGraphicsExternalSemaphoreHandleTypes.Direct3D12FenceNtHandle));
        }
        else if (_presentationMode == PresentationMode.AsyncFenceAutomatic && _asyncWaitFence == null)
        {
            _asyncWaitFence = _renderEngine.GraphicsEngine.CreateFence(0);
        }
        else if (_presentationMode == PresentationMode.KeyedMutexBridge && _d3d11Bridge == null)
        {
            var graphics = _renderEngine.GraphicsEngine;
            _engineDoneFence = graphics.CreateSharedFence(0, out _engineDoneFenceNtHandle);
            _d3d11Bridge = new D3D11KeyedMutexBridge(_preferredAdapterLuid ?? graphics.Device.AdapterLuid);
            _d3d11Bridge.AttachSharedEngineFence(_engineDoneFenceNtHandle);
        }
    }

    private void FlushRetiredTexturesLocked(IResourceDatabase database)
    {
        for (var i = _retiredTextures.Count - 1; i >= 0; i--)
        {
            var entry = _retiredTextures[i];
            if (entry.RetireDelayFrames > 0)
            {
                entry.RetireDelayFrames--;
                continue;
            }

            if (entry.LastPresentTask != null && !entry.LastPresentTask.IsCompleted)
            {
                continue;
            }

            if (_engineDoneFence != null && entry.RequiredEngineFenceValue > 0 && _engineDoneFence.CompletedValue < entry.RequiredEngineFenceValue)
            {
                continue;
            }

            if (_asyncWaitFence != null && entry.RequiredEngineFenceValue > 0 && _asyncWaitFence.CompletedValue < entry.RequiredEngineFenceValue)
            {
                continue;
            }

            if (_avaloniaDoneFence != null && entry.RequiredAvaloniaFenceValue > 0 && _avaloniaDoneFence.CompletedValue < entry.RequiredAvaloniaFenceValue)
            {
                continue;
            }

            if (entry.ImportedImage != null && entry.DisposeTask == null)
            {
                entry.DisposeTask = entry.ImportedImage.DisposeAsync().AsTask();
                entry.ImportedImage = null;
            }

            if (entry.DisposeTask != null && !entry.DisposeTask.IsCompleted)
            {
                continue;
            }

            if (entry.TextureHandle.IsValid)
            {
                database.ReleaseResource(entry.TextureHandle.AsResource());
                entry.TextureHandle = Handle<GPUTexture>.Invalid;
            }

            if (entry.SharedNtHandle != 0)
            {
                CloseNativeHandle(entry.SharedNtHandle, "retired shared viewport texture");
                entry.SharedNtHandle = 0;
            }

            if (entry.BridgeSlot != null)
            {
                entry.BridgeSlot.Dispose();
                entry.BridgeSlot = null;
            }

            _retiredTextures.RemoveAt(i);
        }
    }

    private int GetSlotIndex(int frameIndex)
    {
        return (int)((uint)frameIndex % (uint)_slots.Length);
    }

    private static bool ContainsHandleType(IReadOnlyList<string> supported, string target)
    {
        for (var i = 0; i < supported.Count; i++)
        {
            if (string.Equals(supported[i], target, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string FormatLuid(byte[]? luidBytes)
    {
        if (luidBytes == null || luidBytes.Length < 8)
        {
            return "<none>";
        }

        var luid = BitConverter.ToUInt64(luidBytes, 0);
        return $"0x{luid:X16} ({luid})";
    }

    private static void CloseNativeHandle(nint handle, string context)
    {
        if (handle == 0)
        {
            return;
        }

        if (!CloseHandle(handle))
        {
            Logger.Warning($"CloseHandle failed for {context} (handle=0x{handle:X}, win32Error={Marshal.GetLastWin32Error()}).");
        }
    }

    [DllImport("kernel32", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint hObject);
}
