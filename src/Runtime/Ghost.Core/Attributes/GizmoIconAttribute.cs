namespace Ghost.Core;

/// <summary>
/// Declares a billboard 3D icon gizmo directly on a runtime component type without writing a custom drawer class.
/// </summary>
[AttributeUsage(AttributeTargets.Struct | AttributeTargets.Class, Inherited = false)]
public sealed class GizmoIconAttribute : Attribute
{
    public string IconGlyph { get; }
    public uint IconRgba { get; }
    public string Category { get; }
    public float RadiusPx { get; }

    public GizmoIconAttribute(string iconGlyph, byte r, byte g, byte b, byte a = 255, string category = "Custom", float radiusPx = 20.0f)
    {
        IconGlyph = iconGlyph;
        IconRgba = ((uint)r << 24) | ((uint)g << 16) | ((uint)b << 8) | a;
        Category = string.IsNullOrWhiteSpace(category) ? "Custom" : category;
        RadiusPx = radiusPx;
    }

    public GizmoIconAttribute(string iconGlyph, uint iconRgba = 0xFFFFFFFFu, string category = "Custom", float radiusPx = 20.0f)
    {
        IconGlyph = iconGlyph;
        IconRgba = iconRgba;
        Category = string.IsNullOrWhiteSpace(category) ? "Custom" : category;
        RadiusPx = radiusPx;
    }
}
