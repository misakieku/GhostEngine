using System.Numerics;

namespace Ghost.Editor.Core.Sync;

/// <summary>
/// Visual presentation descriptor for a <see cref="HierarchyNode"/> row in the Scene Hierarchy panel.
/// </summary>
public readonly struct HierarchyVisualDescriptor
{
    public readonly string IconGlyph;
    public readonly Vector4 IconColor;
    public readonly Vector4? LabelColor;

    public HierarchyVisualDescriptor(string iconGlyph, Vector4 iconColor, Vector4? labelColor = null)
    {
        IconGlyph = iconGlyph;
        IconColor = iconColor;
        LabelColor = labelColor;
    }
}
