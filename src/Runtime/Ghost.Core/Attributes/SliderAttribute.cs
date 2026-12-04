namespace Ghost.Core;

/// <summary>
/// Draws a numeric field or property as a slider clamped between <see cref="Min"/> and <see cref="Max"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public class SliderAttribute : DrawerAttribute
{
    public double Min { get; }
    public double Max { get; }

    public SliderAttribute(double min, double max)
    {
        Min = min;
        Max = max;
    }
}

/// <summary>
/// Alias for <see cref="SliderAttribute"/> that draws a bounded slider between <see cref="SliderAttribute.Min"/> and <see cref="SliderAttribute.Max"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class RangeAttribute : SliderAttribute
{
    public RangeAttribute(double min, double max)
        : base(min, max)
    {
    }
}
