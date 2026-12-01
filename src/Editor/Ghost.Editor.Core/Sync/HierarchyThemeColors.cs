using System.Numerics;

namespace Ghost.Editor.Core.Sync;

/// <summary>
/// Theme-neutral color palette passed into <see cref="HierarchyVisualRegistry"/> resolvers so visual rules
/// remain decoupled from any concrete UI frontend implementation.
/// </summary>
public readonly struct HierarchyThemeColors
{
    public readonly Vector4 TextPrimary;
    public readonly Vector4 TextSecondary;
    public readonly Vector4 Accent;
    public readonly Vector4 AccentHovered;
    public readonly Vector4 SemanticWarning;
    public readonly Vector4 SemanticSuccess;

    public HierarchyThemeColors(Vector4 textPrimary, Vector4 textSecondary, Vector4 accent, Vector4 accentHovered, Vector4 semanticWarning, Vector4 semanticSuccess)
    {
        TextPrimary = textPrimary;
        TextSecondary = textSecondary;
        Accent = accent;
        AccentHovered = accentHovered;
        SemanticWarning = semanticWarning;
        SemanticSuccess = semanticSuccess;
    }

    public static Vector4 FromRgba(byte r, byte g, byte b, byte a = 255)
    {
        return new Vector4(r / 255.0f, g / 255.0f, b / 255.0f, a / 255.0f);
    }

    public static Vector4 UnpackRgba(uint rgba)
    {
        return new Vector4(((rgba >> 24) & 0xFFu) / 255.0f, ((rgba >> 16) & 0xFFu) / 255.0f, ((rgba >> 8) & 0xFFu) / 255.0f, (rgba & 0xFFu) / 255.0f);
    }
}
