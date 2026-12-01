using Ghost.Entities;
using Misaki.HighPerformance.Mathematics;
using System.Numerics;

namespace Ghost.Editor.Core.Gizmos;

/// <summary>
/// Viewport-projected 3D gizmo drawing and icon hit-test registration surface provided to <see cref="IEditorGizmoDrawer"/> implementations.
/// </summary>
public interface IGizmoCanvas
{
    float3 CameraPosition { get; }

    float3 CameraForward { get; }

    float GetWorldScale(float3 worldPos, float screenFactor = 0.14f, float minScale = 0.75f);

    bool TryWorldToScreen(float3 worldPos, out Vector2 screenPos, out float ndcDepth);

    void DrawIcon(Entity entity, float3 worldPos, string iconGlyph, Vector4 iconColor, Vector4 bgColor, Vector4 borderColor, bool isSelected, float radiusPx = 20.0f);

    void DrawIcon(Entity entity, float3 worldPos, string iconGlyph, uint iconColor, uint bgColor, uint borderColor, bool isSelected, float radiusPx = 20.0f);

    void DrawLine(float3 worldA, float3 worldB, Vector4 color, float thickness = 1.5f);

    void DrawLine(float3 worldA, float3 worldB, uint color, float thickness = 1.5f);

    void DrawArrow(float3 worldStart, float3 worldEnd, float3 orthoHint, Vector4 color, float headLength = 0.0f, float thickness = 1.75f);

    void DrawWireCircle(float3 center, float3 axisU, float3 axisV, float radius, Vector4 color, int segments = 28, float thickness = 1.5f);

    void DrawWireCircle(float3 center, float3 axisU, float3 axisV, float radius, uint color, int segments = 28, float thickness = 1.5f);

    void DrawWireSphere(float3 center, float radius, Vector4 color, int segments = 24, float thickness = 1.5f);

    void DrawWireSphere(float3 center, float radius, uint color, int segments = 24, float thickness = 1.5f);

    void DrawWireBox(in float4x4 localToWorld, float3 halfExtents, Vector4 color, float thickness = 1.5f);

    void DrawWireBox(in float4x4 localToWorld, float3 halfExtents, uint color, float thickness = 1.5f);
}
