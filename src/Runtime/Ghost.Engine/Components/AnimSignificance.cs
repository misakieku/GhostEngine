using Ghost.Entities;
using System.Runtime.InteropServices;

namespace Ghost.Engine.Components;

/// <summary>
/// Optional per-character Significance / Update Rate Optimization (URO) component.
/// Throttles pose evaluation frequency and skips secondary IK/LookAt/Spring passes for distant or offscreen characters
/// while keeping animation playback time, loop phase, and conservative culling bounds accurate.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct AnimSignificance : IComponentData
{
    public float fullRateDistance;
    public float halfRateDistance;
    public float quarterRateDistance;
    public float maxDistance;
    public byte skipSecondaryWhenThrottled;
    public byte pauseBeyondMaxDistance;
    public byte currentTickStride;
    public byte skipSecondaryPasses;

    public static AnimSignificance Default => new()
    {
        fullRateDistance = 15.0f,
        halfRateDistance = 35.0f,
        quarterRateDistance = 65.0f,
        maxDistance = 120.0f,
        skipSecondaryWhenThrottled = 1,
        pauseBeyondMaxDistance = 0,
        currentTickStride = 1,
        skipSecondaryPasses = 0,
    };
}
