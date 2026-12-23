namespace Ghost.Jolt;

/// <include file='JPH_PhysicsSystemSettings.xml' path='doc/member[@name="JPH_PhysicsSystemSettings"]/*' />
public unsafe partial struct JPH_PhysicsSystemSettings
{
    /// <include file='JPH_PhysicsSystemSettings.xml' path='doc/member[@name="JPH_PhysicsSystemSettings.maxBodies"]/*' />
    [NativeTypeName("uint32_t")]
    public uint maxBodies;

    /// <include file='JPH_PhysicsSystemSettings.xml' path='doc/member[@name="JPH_PhysicsSystemSettings.numBodyMutexes"]/*' />
    [NativeTypeName("uint32_t")]
    public uint numBodyMutexes;

    /// <include file='JPH_PhysicsSystemSettings.xml' path='doc/member[@name="JPH_PhysicsSystemSettings.maxBodyPairs"]/*' />
    [NativeTypeName("uint32_t")]
    public uint maxBodyPairs;

    /// <include file='JPH_PhysicsSystemSettings.xml' path='doc/member[@name="JPH_PhysicsSystemSettings.maxContactConstraints"]/*' />
    [NativeTypeName("uint32_t")]
    public uint maxContactConstraints;

    /// <include file='JPH_PhysicsSystemSettings.xml' path='doc/member[@name="JPH_PhysicsSystemSettings._padding"]/*' />
    [NativeTypeName("uint32_t")]
    public uint _padding;

    /// <include file='JPH_PhysicsSystemSettings.xml' path='doc/member[@name="JPH_PhysicsSystemSettings.broadPhaseLayerInterface"]/*' />
    [NativeTypeName("const JPH_BroadPhaseLayerInterface *")]
    public JPH_BroadPhaseLayerInterface* broadPhaseLayerInterface;

    /// <include file='JPH_PhysicsSystemSettings.xml' path='doc/member[@name="JPH_PhysicsSystemSettings.objectLayerPairFilter"]/*' />
    [NativeTypeName("const JPH_ObjectLayerPairFilter *")]
    public JPH_ObjectLayerPairFilter* objectLayerPairFilter;

    /// <include file='JPH_PhysicsSystemSettings.xml' path='doc/member[@name="JPH_PhysicsSystemSettings.objectVsBroadPhaseLayerFilter"]/*' />
    [NativeTypeName("const JPH_ObjectVsBroadPhaseLayerFilter *")]
    public JPH_ObjectVsBroadPhaseLayerFilter* objectVsBroadPhaseLayerFilter;
}
