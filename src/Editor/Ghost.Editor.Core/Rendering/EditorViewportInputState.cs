using Ghost.Engine.RenderPipeline;
using Misaki.HighPerformance.Mathematics;
using System.Numerics;

namespace Ghost.Editor.Core.Rendering;

/// <summary>
/// Shared per-frame Scene Viewport UI interaction state used to arbitrate camera navigation, gizmos, and picking.
/// </summary>
public sealed class EditorViewportInputState
{
    private readonly HashSet<string> _hiddenGizmoCategories = new(StringComparer.OrdinalIgnoreCase);

    public bool IsHovered { get; set; }
    public bool IsFocused { get; set; }
    public bool IsGizmoBlocking { get; set; }
    public bool IsNavigating { get; set; }
    public bool FocusRequested { get; set; }
    public Vector2 ViewportMin { get; set; }
    public Vector2 ViewportSize { get; set; }
    public ViewportInputFrame InputFrame { get; set; }

    public GizmoOperation GizmoOperation { get; set; } = GizmoOperation.Translate;
    public GizmoSpace GizmoMode { get; set; } = GizmoSpace.World;
    public bool SnapEnabled { get; set; }
    public float TranslateSnap { get; set; } = 0.5f;
    public float RotateSnap { get; set; } = 15.0f;
    public float ScaleSnap { get; set; } = 0.25f;

    public bool AllowTranslucentPicking { get; set; } = true;
    public bool ShowGizmos { get; set; } = true;
    public bool ShowGrid { get; set; } = true;
    public EditorPickingCoordinator PickingCoordinator { get; } = new();
    public Action<GhostRenderPayload, EditorCamera, uint2>? CollectGizmosCallback { get; set; }

    public bool CanControlCamera => !IsGizmoBlocking && (IsHovered || IsNavigating);

    public bool IsGizmoCategoryVisible(string category)
    {
        return !_hiddenGizmoCategories.Contains(category);
    }

    public void SetGizmoCategoryVisible(string category, bool visible)
    {
        if (visible)
        {
            _hiddenGizmoCategories.Remove(category);
        }
        else
        {
            _hiddenGizmoCategories.Add(category);
        }
    }
}
