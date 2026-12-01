using System.Numerics;

namespace Ghost.Editor.Core.Gizmos;

/// <summary>
/// Theme-neutral color palette supplied to <see cref="IEditorGizmoDrawer"/> implementations.
/// </summary>
public readonly struct GizmoThemeColors
{
    public readonly Vector4 Accent;
    public readonly Vector4 AccentHovered;
    public readonly Vector4 BorderSubtle;
    public readonly Vector4 HeaderBar;
    public readonly Vector4 SemanticWarning;
    public readonly Vector4 TextPrimary;

    public GizmoThemeColors(Vector4 accent, Vector4 accentHovered, Vector4 borderSubtle, Vector4 headerBar, Vector4 semanticWarning, Vector4 textPrimary)
    {
        Accent = accent;
        AccentHovered = accentHovered;
        BorderSubtle = borderSubtle;
        HeaderBar = headerBar;
        SemanticWarning = semanticWarning;
        TextPrimary = textPrimary;
    }

    public static Vector4 FromRgba(byte r, byte g, byte b, byte a = 255)
    {
        return new Vector4(r / 255.0f, g / 255.0f, b / 255.0f, a / 255.0f);
    }

    public static Vector4 UnpackRgba(uint rgba)
    {
        return new Vector4(((rgba >> 24) & 0xFFu) / 255.0f, ((rgba >> 16) & 0xFFu) / 255.0f, ((rgba >> 8) & 0xFFu) / 255.0f, (rgba & 0xFFu) / 255.0f);
    }

    public static Vector4 WithAlpha(Vector4 color, float alpha)
    {
        return new Vector4(color.X, color.Y, color.Z, alpha);
    }

    public static uint PackAbgr(Vector4 color)
    {
        var r = (uint)Math.Clamp((int)MathF.Round(color.X * 255.0f), 0, 255);
        var g = (uint)Math.Clamp((int)MathF.Round(color.Y * 255.0f), 0, 255);
        var b = (uint)Math.Clamp((int)MathF.Round(color.Z * 255.0f), 0, 255);
        var a = (uint)Math.Clamp((int)MathF.Round(color.W * 255.0f), 0, 255);
        return (a << 24) | (b << 16) | (g << 8) | r;
    }
}
