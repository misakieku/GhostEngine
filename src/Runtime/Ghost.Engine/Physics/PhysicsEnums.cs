namespace Ghost.Engine.Physics;

public enum PhysicsMotionType : byte
{
    Static = 0,
    Kinematic = 1,
    Dynamic = 2,
}

public enum PhysicsMotionQuality : byte
{
    Discrete = 0,
    LinearCast = 1,
}

public enum ColliderShapeType : byte
{
    Box = 0,
    Sphere = 1,
    Capsule = 2,
    Cylinder = 3,
}

public enum GroundState : byte
{
    OnGround = 0,
    OnSteepGround = 1,
    NotSupported = 2,
    InAir = 3,
}

public enum ContactEventType : byte
{
    Added = 0,
    Persisted = 1,
    Removed = 2,
}

public enum TriggerEventType : byte
{
    Enter = 0,
    Stay = 1,
    Exit = 2,
}

[Flags]
public enum PhysicsDOFs : byte
{
    None = 0,
    TranslationX = 1 << 0,
    TranslationY = 1 << 1,
    TranslationZ = 1 << 2,
    RotationX = 1 << 3,
    RotationY = 1 << 4,
    RotationZ = 1 << 5,
    TranslationAll = TranslationX | TranslationY | TranslationZ,
    RotationAll = RotationX | RotationY | RotationZ,
    All = TranslationAll | RotationAll,
}

/// <summary>
/// Built-in object layer indices for the fixed 32-layer collision model (valid range 0..31).
/// </summary>
public static class PhysicsLayer
{
    public const int MAX_LAYERS = 32;

    public const uint Default = 0;
    public const uint Static = 1;
    public const uint Dynamic = 2;
    public const uint Character = 3;
    public const uint Trigger = 4;
    public const uint Debris = 5;

    public static uint MaskOf(uint layer) => layer < MAX_LAYERS ? (1u << (int)layer) : 0u;
    public const uint All = uint.MaxValue;
}
