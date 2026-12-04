namespace Ghost.Core;

/// <summary>
/// Marks a field or property as read-only in the inspector.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class ReadOnlyInInspectorAttribute : Attribute
{
}

/// <summary>
/// Hides a field or property from the inspector entirely.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class HideInInspectorAttribute : Attribute
{
}

/// <summary>
/// Overrides the display name for a field or property in the inspector.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class InspectorNameAttribute : Attribute
{
    public string Name { get; }

    public InspectorNameAttribute(string name)
    {
        Name = name;
    }
}

/// <summary>
/// Groups fields or properties under a header in the inspector.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class InspectorGroupAttribute : Attribute
{
    public string GroupName { get; }

    public InspectorGroupAttribute(string groupName)
    {
        GroupName = groupName;
    }
}

/// <summary>
/// Displays a hover tooltip for a field or property in the inspector.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class TooltipAttribute : Attribute
{
    public string Tooltip { get; }

    public TooltipAttribute(string tooltip)
    {
        Tooltip = tooltip;
    }
}

/// <summary>
/// Adds vertical spacing before a field or property in the inspector.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class SpaceAttribute : Attribute
{
    public double Height { get; }

    public SpaceAttribute(double height = 8.0)
    {
        Height = height;
    }
}

/// <summary>
/// Draws a <c>float3</c>, <c>float4</c>, <c>Vector3</c>, <c>Vector4</c>, <see cref="Graphics.Color32"/>, or <see cref="Graphics.Color128"/> field or property as an LDR color picker.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class ColorAttribute : DrawerAttribute
{
    public bool ShowAlpha { get; set; } = true;

    public ColorAttribute()
    {
    }

    public ColorAttribute(bool showAlpha)
    {
        ShowAlpha = showAlpha;
    }
}

/// <summary>
/// Draws a <c>float3</c>, <c>float4</c>, <c>Vector3</c>, <c>Vector4</c>, or <see cref="Graphics.Color128"/> field or property as an HDR color picker supporting channel values above 1.0.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class HDRColorAttribute : DrawerAttribute
{
    public bool ShowAlpha { get; set; } = true;

    public HDRColorAttribute()
    {
    }

    public HDRColorAttribute(bool showAlpha)
    {
        ShowAlpha = showAlpha;
    }
}

/// <summary>
/// Clamps a numeric field or property in the inspector to a minimum value.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class MinAttribute : DrawerAttribute
{
    public double Min { get; }

    public MinAttribute(double min)
    {
        Min = min;
    }
}

/// <summary>
/// Clamps a numeric field or property in the inspector to a maximum value.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class MaxAttribute : DrawerAttribute
{
    public double Max { get; }

    public MaxAttribute(double max)
    {
        Max = max;
    }
}

/// <summary>
/// Draws a string field or property as a multi-line text input in the inspector.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class MultilineAttribute : DrawerAttribute
{
    public int Lines { get; }

    public MultilineAttribute(int lines = 3)
    {
        Lines = Math.Max(2, lines);
    }
}

/// <summary>
/// Defers committing edits in the inspector until Enter is pressed or focus leaves the editor.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class DelayedAttribute : Attribute
{
}

/// <summary>
/// Draws a <c>uint</c>, <c>int</c>, or <c>bool</c> property as a toggle checkbox in the inspector or material editor.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class ToggleAttribute : DrawerAttribute
{
    public string? Keyword { get; }

    public ToggleAttribute(string? keyword = null)
    {
        Keyword = keyword;
    }
}

/// <summary>
/// Draws a <c>uint</c> or <c>int</c> property as a dropdown list of named options in the inspector or material editor.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class EnumOptionsAttribute : DrawerAttribute
{
    public string[] Options { get; }

    public EnumOptionsAttribute(params string[] options)
    {
        Options = options ?? Array.Empty<string>();
    }
}
