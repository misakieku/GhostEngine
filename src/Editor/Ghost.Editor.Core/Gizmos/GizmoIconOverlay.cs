using Ghost.Entities;
using System.Numerics;

namespace Ghost.Editor.Core.Gizmos;

/// <summary>
/// Screen-space gizmo icon badge descriptor projected by <see cref="RenderGraphGizmoCanvas"/> for Avalonia overlay rendering.
/// </summary>
public readonly struct GizmoIconOverlay
{
    /// <summary>
    /// Gets the ECS entity represented by this gizmo icon.
    /// </summary>
    public Entity Entity { get; init; }

    /// <summary>
    /// Gets the projected icon center position in viewport-local pixel coordinates.
    /// </summary>
    public Vector2 ScreenPosPx { get; init; }

    /// <summary>
    /// Gets the scaled badge radius in viewport-local pixels.
    /// </summary>
    public float RadiusPx { get; init; }

    /// <summary>
    /// Gets the Nerd Font glyph string rendered inside the badge.
    /// </summary>
    public string Glyph { get; init; }

    /// <summary>
    /// Gets the packed RGBA8 icon color (<c>R | (G &lt;&lt; 8) | (B &lt;&lt; 16) | (A &lt;&lt; 24)</c>).
    /// </summary>
    public uint IconColorRgba { get; init; }

    /// <summary>
    /// Gets the packed RGBA8 badge background color (<c>R | (G &lt;&lt; 8) | (B &lt;&lt; 16) | (A &lt;&lt; 24)</c>).
    /// </summary>
    public uint BgColorRgba { get; init; }

    /// <summary>
    /// Gets the packed RGBA8 badge border color (<c>R | (G &lt;&lt; 8) | (B &lt;&lt; 16) | (A &lt;&lt; 24)</c>).
    /// </summary>
    public uint BorderColorRgba { get; init; }

    /// <summary>
    /// Gets a value indicating whether the entity is currently selected.
    /// </summary>
    public bool IsSelected { get; init; }
}
