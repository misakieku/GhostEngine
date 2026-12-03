using Misaki.HighPerformance.Mathematics;

namespace Ghost.Editor.Core.Gizmos;

/// <summary>
/// World-space ray used for CPU gizmo hit-testing and transform drag projection.
/// </summary>
public readonly struct GizmoRay
{
    /// <summary>
    /// Gets the ray origin in world space.
    /// </summary>
    public float3 Origin { get; init; }

    /// <summary>
    /// Gets the normalized ray direction in world space.
    /// </summary>
    public float3 Direction { get; init; }
}
