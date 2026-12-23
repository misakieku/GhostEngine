using Misaki.HighPerformance.Mathematics;

namespace Ghost.Engine.Physics;

public struct PhysicsConfig
{
    public float3 gravity;
    public float fixedDeltaTime;
    public float maxFrameDeltaTime;
    public int maxSubstepsPerFrame;
    public int collisionStepsPerSubstep;
    public uint maxBodies;
    public uint maxBodyPairs;
    public uint maxContactConstraints;
    public uint tempAllocatorSizeBytes;
    public uint maxContactEvents;
    public uint maxTriggerEvents;
    public bool useJobScheduler;

    public static PhysicsConfig Default => new()
    {
        gravity = new float3(0.0f, -9.81f, 0.0f),
        fixedDeltaTime = 1.0f / 60.0f,
        maxFrameDeltaTime = 0.1f,
        maxSubstepsPerFrame = 4,
        collisionStepsPerSubstep = 1,
        maxBodies = 16_384,
        maxBodyPairs = 16_384,
        maxContactConstraints = 8_192,
        tempAllocatorSizeBytes = 16 * 1024 * 1024,
        maxContactEvents = 4_096,
        maxTriggerEvents = 4_096,
        useJobScheduler = true,
    };
}
