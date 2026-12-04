#if GHOST_EDITOR
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.InteropServices;

namespace Ghost.Engine.RenderPipeline;

/// <summary>
/// Packed GPU segment record for editor gizmo line rendering.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct GizmoLineSegment
{
    public float3 start;
    public float thicknessPx;
    public float3 end;
    public uint colorRgba;
}

/// <summary>
/// Packed GPU triangle record for editor gizmo solid rendering.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct GizmoSolidTriangle
{
    public float3 p0;
    public uint colorRgba;
    public float3 p1;
    public uint pad0;
    public float3 p2;
    public uint pad1;
}

public sealed unsafe partial class GhostRenderPayload
{
    private UnsafeList<GizmoLineSegment> _depthLines;
    private UnsafeList<GizmoLineSegment> _xrayLines;
    private UnsafeList<GizmoLineSegment> _overlayLines;
    private UnsafeList<GizmoSolidTriangle> _depthTriangles;
    private UnsafeList<GizmoSolidTriangle> _overlayTriangles;
    private UnsafeList<uint> _selectedPickingEntityIds;
    private readonly object _gizmoLock = new();

    /// <summary>
    /// Enables editor gizmo rendering passes for this frame.
    /// </summary>
    public bool EnableGizmos { get; set; }

    /// <summary>
    /// Enables the infinite procedural editor ground grid pass for this frame.
    /// </summary>
    public bool EnableEditorGrid { get; set; }

    /// <summary>
    /// True when at least one selected entity uses a transparent material on this frame.
    /// </summary>
    public bool HasTransparentSelection { get; set; }

    internal ReadOnlySpan<GizmoLineSegment> DepthLines => _depthLines.IsCreated ? _depthLines : ReadOnlySpan<GizmoLineSegment>.Empty;
    internal ReadOnlySpan<GizmoLineSegment> XRayLines => _xrayLines.IsCreated ? _xrayLines : ReadOnlySpan<GizmoLineSegment>.Empty;
    internal ReadOnlySpan<GizmoLineSegment> OverlayLines => _overlayLines.IsCreated ? _overlayLines : ReadOnlySpan<GizmoLineSegment>.Empty;
    internal ReadOnlySpan<GizmoSolidTriangle> DepthTriangles => _depthTriangles.IsCreated ? _depthTriangles : ReadOnlySpan<GizmoSolidTriangle>.Empty;
    internal ReadOnlySpan<GizmoSolidTriangle> OverlayTriangles => _overlayTriangles.IsCreated ? _overlayTriangles : ReadOnlySpan<GizmoSolidTriangle>.Empty;
    internal ReadOnlySpan<uint> SelectedPickingEntityIds => _selectedPickingEntityIds.IsCreated ? _selectedPickingEntityIds : ReadOnlySpan<uint>.Empty;

    /// <summary>
    /// Enqueues a 3D editor gizmo line segment for rendering this frame.
    /// </summary>
    public void AddGizmoLine(float3 start, float3 end, uint colorRgba, float thicknessPx = 1.5f, bool overlay = false, bool occludedXRay = true)
    {
        var segment = new GizmoLineSegment
        {
            start = start,
            thicknessPx = thicknessPx,
            end = end,
            colorRgba = colorRgba
        };

        lock (_gizmoLock)
        {
            if (overlay)
            {
                if (!_overlayLines.IsCreated)
                {
                    _overlayLines = new UnsafeList<GizmoLineSegment>(64, AllocationHandle.Persistent);
                }

                _overlayLines.Add(segment);
            }
            else
            {
                if (!_depthLines.IsCreated)
                {
                    _depthLines = new UnsafeList<GizmoLineSegment>(64, AllocationHandle.Persistent);
                }

                _depthLines.Add(segment);

                if (occludedXRay)
                {
                    if (!_xrayLines.IsCreated)
                    {
                        _xrayLines = new UnsafeList<GizmoLineSegment>(64, AllocationHandle.Persistent);
                    }

                    _xrayLines.Add(segment);
                }
            }
        }
    }

    /// <summary>
    /// Enqueues a 3D editor gizmo solid triangle for rendering this frame.
    /// </summary>
    public void AddGizmoTriangle(float3 p0, float3 p1, float3 p2, uint colorRgba, bool overlay = false)
    {
        var tri = new GizmoSolidTriangle
        {
            p0 = p0,
            colorRgba = colorRgba,
            p1 = p1,
            pad0 = 0u,
            p2 = p2,
            pad1 = 0u
        };

        lock (_gizmoLock)
        {
            if (overlay)
            {
                if (!_overlayTriangles.IsCreated)
                {
                    _overlayTriangles = new UnsafeList<GizmoSolidTriangle>(64, AllocationHandle.Persistent);
                }

                _overlayTriangles.Add(tri);
            }
            else
            {
                if (!_depthTriangles.IsCreated)
                {
                    _depthTriangles = new UnsafeList<GizmoSolidTriangle>(64, AllocationHandle.Persistent);
                }

                _depthTriangles.Add(tri);
            }
        }
    }

    /// <summary>
    /// Registers a selected entity's 1-based picking ID for editor silhouette highlighting on this frame.
    /// </summary>
    public void AddSelectedPickingEntity(uint pickingEntityId, bool isTransparent = false)
    {
        if (pickingEntityId == 0u)
        {
            return;
        }

        lock (_gizmoLock)
        {
            if (!_selectedPickingEntityIds.IsCreated)
            {
                _selectedPickingEntityIds = new UnsafeList<uint>(8, AllocationHandle.Persistent);
            }

            for (var i = 0; i < _selectedPickingEntityIds.Count; i++)
            {
                if (_selectedPickingEntityIds[i] == pickingEntityId)
                {
                    if (isTransparent)
                    {
                        HasTransparentSelection = true;
                    }

                    return;
                }
            }

            _selectedPickingEntityIds.Add(pickingEntityId);
            if (isTransparent)
            {
                HasTransparentSelection = true;
            }
        }
    }

    private void ResetGizmos()
    {
        EnableGizmos = false;
        EnableEditorGrid = false;
        HasTransparentSelection = false;

        lock (_gizmoLock)
        {
            if (_depthLines.IsCreated)
            {
                _depthLines.Clear();
            }

            if (_xrayLines.IsCreated)
            {
                _xrayLines.Clear();
            }

            if (_overlayLines.IsCreated)
            {
                _overlayLines.Clear();
            }

            if (_depthTriangles.IsCreated)
            {
                _depthTriangles.Clear();
            }

            if (_overlayTriangles.IsCreated)
            {
                _overlayTriangles.Clear();
            }

            if (_selectedPickingEntityIds.IsCreated)
            {
                _selectedPickingEntityIds.Clear();
            }
        }
    }

    private void DisposeGizmos()
    {
        lock (_gizmoLock)
        {
            if (_depthLines.IsCreated)
            {
                _depthLines.Dispose();
            }

            if (_xrayLines.IsCreated)
            {
                _xrayLines.Dispose();
            }

            if (_overlayLines.IsCreated)
            {
                _overlayLines.Dispose();
            }

            if (_depthTriangles.IsCreated)
            {
                _depthTriangles.Dispose();
            }

            if (_overlayTriangles.IsCreated)
            {
                _overlayTriangles.Dispose();
            }

            if (_selectedPickingEntityIds.IsCreated)
            {
                _selectedPickingEntityIds.Dispose();
            }
        }
    }
}
#endif
