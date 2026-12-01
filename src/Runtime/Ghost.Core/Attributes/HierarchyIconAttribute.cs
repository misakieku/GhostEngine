namespace Ghost.Core;

/// <summary>
/// Declares the default Hierarchy icon glyph, tint color, and priority for a component type.
/// Allows game assemblies to customize Hierarchy visuals without referencing editor assemblies.
/// </summary>
[AttributeUsage(AttributeTargets.Struct | AttributeTargets.Class, Inherited = false)]
public sealed class HierarchyIconAttribute : Attribute
{
    public string IconGlyph { get; }
    public uint IconRgba { get; }
    public uint LabelRgba { get; }
    public int Priority { get; }

    public HierarchyIconAttribute(string iconGlyph, byte r, byte g, byte b, byte a = 255, int priority = 0)
    {
        IconGlyph = iconGlyph;
        IconRgba = ((uint)r << 24) | ((uint)g << 16) | ((uint)b << 8) | a;
        LabelRgba = 0u;
        Priority = priority;
    }

    public HierarchyIconAttribute(string iconGlyph, uint iconRgba = 0xFFFFFFFFu, int priority = 0, uint labelRgba = 0u)
    {
        IconGlyph = iconGlyph;
        IconRgba = iconRgba;
        LabelRgba = labelRgba;
        Priority = priority;
    }
}
