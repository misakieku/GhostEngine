using Ghost.Core;
using Ghost.Graphics.RHI;

namespace Ghost.Graphics.D3D12;

internal unsafe class D3D12Fence : D3D12Object<ID3D12Fence>, IFence
{
    [ThreadStatic]
    private static AutoResetEvent? t_waitEvent;

    private static AutoResetEvent GetThreadEvent()
    {
        t_waitEvent ??= new AutoResetEvent(false);
        return t_waitEvent;
    }

    private static ID3D12Fence* CreateFence(D3D12RenderDevice device, ulong initialValue, bool shared)
    {
        ID3D12Fence* pFence = default;
        var flags = shared ? D3D12_FENCE_FLAGS.D3D12_FENCE_FLAG_SHARED : D3D12_FENCE_FLAGS.D3D12_FENCE_FLAG_NONE;
        ThrowIfFailed(device.NativeObject.Get()->CreateFence(initialValue, flags, __uuidof(pFence), (void**)&pFence));
        return pFence;
    }

    public bool IsShared { get; }

    public D3D12Fence(D3D12RenderDevice device, ulong initialValue = 0, bool shared = false)
        : base(CreateFence(device, initialValue, shared))
    {
        IsShared = shared;
    }

    public ulong CompletedValue => pNativeObject->GetCompletedValue();

    public void WaitForValue(ulong value)
    {
        AssertNotDisposed();

        if (pNativeObject->GetCompletedValue() < value)
        {
            var waitEvent = GetThreadEvent();
            var handle = new HANDLE((void*)waitEvent.SafeWaitHandle.DangerousGetHandle());
            var hr = pNativeObject->SetEventOnCompletion(value, handle);
            if (hr.SUCCEEDED)
            {
                waitEvent.WaitOne();
            }

            var after = pNativeObject->GetCompletedValue();
            if (after < value)
            {
                Logger.Fatal($"Fence wait returned early! hr={hr} after={after} target={value}");
            }
        }
    }

    private class AsyncWaitState
    {
        public readonly TaskCompletionSource Tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly AutoResetEvent Event = new(false);
        public RegisteredWaitHandle? RegisteredWait;
        private int _cleanedUp;

        public void Cleanup()
        {
            if (Interlocked.Exchange(ref _cleanedUp, 1) == 0)
            {
                RegisteredWait?.Unregister(null);
                Event.Dispose();
            }
        }
    }

    public Task WaitForValueAsync(ulong value)
    {
        AssertNotDisposed();

        if (pNativeObject->GetCompletedValue() >= value)
        {
            return Task.CompletedTask;
        }

        var state = new AsyncWaitState();
        var handle = new HANDLE((void*)state.Event.SafeWaitHandle.DangerousGetHandle());

        if (pNativeObject->SetEventOnCompletion(value, handle).FAILED)
        {
            state.Cleanup();
            throw new InvalidOperationException("Failed to set event on completion.");
        }

        lock (state)
        {
            state.RegisteredWait = ThreadPool.RegisterWaitForSingleObject(
                state.Event,
                (s, timedOut) =>
                {
                    var waitState = (AsyncWaitState)s!;
                    waitState.Tcs.TrySetResult();
                    lock (waitState)
                    {
                        waitState.Cleanup();
                    }
                },
                state,
                Timeout.Infinite,
                executeOnlyOnce: true
            );
        }

        return state.Tcs.Task;
    }
    
    public nint ExportSharedHandle(D3D12RenderDevice device)
    {
        if (!IsShared) throw new InvalidOperationException("Fence is not shared.");
        nint handle = default;
        ThrowIfFailed(device.NativeObject.Get()->CreateSharedHandle((ID3D12DeviceChild*)pNativeObject, null, 0x10000000u /* GENERIC_ALL */, null, (void**)&handle));
        return handle;
    }
}
