namespace Ghost.Engine.Animation;

/// <summary>
/// Configuration for the per-world <see cref="AnimationService"/> runtime pools and event buffers.
/// </summary>
public struct AnimationConfig
{
    public int initialInstanceCapacity;
    public int maxNotifyEvents;
    public int maxSlotsPerAnimator;

    public static AnimationConfig Default => new()
    {
        initialInstanceCapacity = 64,
        maxNotifyEvents = 4096,
        maxSlotsPerAnimator = 4,
    };
}
