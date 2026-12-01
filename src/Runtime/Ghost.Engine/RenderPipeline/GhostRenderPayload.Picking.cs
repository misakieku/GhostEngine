#if GHOST_EDITOR
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.InteropServices;

namespace Ghost.Engine.RenderPipeline;

public struct PickingRequest
{
    public uint viewId;
    public uint2 pixelCoord;
    public bool includeTransparent;
    public float alphaThreshold;
    public uint requestToken;
}

[StructLayout(LayoutKind.Sequential)]
public struct PickingGpuResult
{
    public uint entityId;
    public uint requestToken;
}

public struct PickingCompletedResult
{
    public uint viewId;
    public uint entityId;
    public uint requestToken;
}

public sealed unsafe partial class GhostRenderPayload
{
    private UnsafeList<PickingRequest> _pickingRequests;
    private readonly object _pickingLock = new();

    private void EnsurePickingInitialized()
    {
        if (!_pickingRequests.IsCreated)
        {
            _pickingRequests = new UnsafeList<PickingRequest>(4, AllocationHandle.Persistent);
        }
    }

    /// <summary>
    /// Enqueues a single-pixel picking request for the specified view on this frame.
    /// </summary>
    /// <param name="request">The picking request parameters.</param>
    public void RequestPicking(scoped in PickingRequest request)
    {
        lock (_pickingLock)
        {
            EnsurePickingInitialized();

            for (var i = 0; i < _pickingRequests.Count; i++)
            {
                if (_pickingRequests[i].viewId == request.viewId)
                {
                    _pickingRequests[i] = request;
                    return;
                }
            }

            _pickingRequests.Add(request);
        }
    }

    internal bool TryGetPickingRequest(uint viewId, out PickingRequest request)
    {
        lock (_pickingLock)
        {
            if (_pickingRequests.IsCreated)
            {
                for (var i = 0; i < _pickingRequests.Count; i++)
                {
                    if (_pickingRequests[i].viewId == viewId)
                    {
                        request = _pickingRequests[i];
                        return true;
                    }
                }
            }
        }

        request = default;
        return false;
    }

    private void ResetPickingRequests()
    {
        lock (_pickingLock)
        {
            if (_pickingRequests.IsCreated)
            {
                _pickingRequests.Clear();
            }
        }
    }

    private void DisposePickingRequests()
    {
        lock (_pickingLock)
        {
            if (_pickingRequests.IsCreated)
            {
                _pickingRequests.Dispose();
            }
        }
    }
}
#endif
