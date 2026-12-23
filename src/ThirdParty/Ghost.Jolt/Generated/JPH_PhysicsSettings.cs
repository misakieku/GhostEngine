namespace Ghost.Jolt;

/// <include file='JPH_PhysicsSettings.xml' path='doc/member[@name="JPH_PhysicsSettings"]/*' />
public partial struct JPH_PhysicsSettings
{
    /// <include file='JPH_PhysicsSettings.xml' path='doc/member[@name="JPH_PhysicsSettings.maxInFlightBodyPairs"]/*' />
    public int maxInFlightBodyPairs;

    /// <include file='JPH_PhysicsSettings.xml' path='doc/member[@name="JPH_PhysicsSettings.stepListenersBatchSize"]/*' />
    public int stepListenersBatchSize;

    /// <include file='JPH_PhysicsSettings.xml' path='doc/member[@name="JPH_PhysicsSettings.stepListenerBatchesPerJob"]/*' />
    public int stepListenerBatchesPerJob;

    /// <include file='JPH_PhysicsSettings.xml' path='doc/member[@name="JPH_PhysicsSettings.baumgarte"]/*' />
    public float baumgarte;

    /// <include file='JPH_PhysicsSettings.xml' path='doc/member[@name="JPH_PhysicsSettings.speculativeContactDistance"]/*' />
    public float speculativeContactDistance;

    /// <include file='JPH_PhysicsSettings.xml' path='doc/member[@name="JPH_PhysicsSettings.penetrationSlop"]/*' />
    public float penetrationSlop;

    /// <include file='JPH_PhysicsSettings.xml' path='doc/member[@name="JPH_PhysicsSettings.linearCastThreshold"]/*' />
    public float linearCastThreshold;

    /// <include file='JPH_PhysicsSettings.xml' path='doc/member[@name="JPH_PhysicsSettings.linearCastMaxPenetration"]/*' />
    public float linearCastMaxPenetration;

    /// <include file='JPH_PhysicsSettings.xml' path='doc/member[@name="JPH_PhysicsSettings.manifoldTolerance"]/*' />
    public float manifoldTolerance;

    /// <include file='JPH_PhysicsSettings.xml' path='doc/member[@name="JPH_PhysicsSettings.maxPenetrationDistance"]/*' />
    public float maxPenetrationDistance;

    /// <include file='JPH_PhysicsSettings.xml' path='doc/member[@name="JPH_PhysicsSettings.bodyPairCacheMaxDeltaPositionSq"]/*' />
    public float bodyPairCacheMaxDeltaPositionSq;

    /// <include file='JPH_PhysicsSettings.xml' path='doc/member[@name="JPH_PhysicsSettings.bodyPairCacheCosMaxDeltaRotationDiv2"]/*' />
    public float bodyPairCacheCosMaxDeltaRotationDiv2;

    /// <include file='JPH_PhysicsSettings.xml' path='doc/member[@name="JPH_PhysicsSettings.contactNormalCosMaxDeltaRotation"]/*' />
    public float contactNormalCosMaxDeltaRotation;

    /// <include file='JPH_PhysicsSettings.xml' path='doc/member[@name="JPH_PhysicsSettings.contactPointPreserveLambdaMaxDistSq"]/*' />
    public float contactPointPreserveLambdaMaxDistSq;

    /// <include file='JPH_PhysicsSettings.xml' path='doc/member[@name="JPH_PhysicsSettings.numVelocitySteps"]/*' />
    [NativeTypeName("uint32_t")]
    public uint numVelocitySteps;

    /// <include file='JPH_PhysicsSettings.xml' path='doc/member[@name="JPH_PhysicsSettings.numPositionSteps"]/*' />
    [NativeTypeName("uint32_t")]
    public uint numPositionSteps;

    /// <include file='JPH_PhysicsSettings.xml' path='doc/member[@name="JPH_PhysicsSettings.minVelocityForRestitution"]/*' />
    public float minVelocityForRestitution;

    /// <include file='JPH_PhysicsSettings.xml' path='doc/member[@name="JPH_PhysicsSettings.timeBeforeSleep"]/*' />
    public float timeBeforeSleep;

    /// <include file='JPH_PhysicsSettings.xml' path='doc/member[@name="JPH_PhysicsSettings.pointVelocitySleepThreshold"]/*' />
    public float pointVelocitySleepThreshold;

    /// <include file='JPH_PhysicsSettings.xml' path='doc/member[@name="JPH_PhysicsSettings.constraintWarmStart"]/*' />
    [NativeTypeName("_Bool")]
    public bool constraintWarmStart;

    /// <include file='JPH_PhysicsSettings.xml' path='doc/member[@name="JPH_PhysicsSettings.useBodyPairContactCache"]/*' />
    [NativeTypeName("_Bool")]
    public bool useBodyPairContactCache;

    /// <include file='JPH_PhysicsSettings.xml' path='doc/member[@name="JPH_PhysicsSettings.useManifoldReduction"]/*' />
    [NativeTypeName("_Bool")]
    public bool useManifoldReduction;

    /// <include file='JPH_PhysicsSettings.xml' path='doc/member[@name="JPH_PhysicsSettings.useLargeIslandSplitter"]/*' />
    [NativeTypeName("_Bool")]
    public bool useLargeIslandSplitter;

    /// <include file='JPH_PhysicsSettings.xml' path='doc/member[@name="JPH_PhysicsSettings.allowSleeping"]/*' />
    [NativeTypeName("_Bool")]
    public bool allowSleeping;

    /// <include file='JPH_PhysicsSettings.xml' path='doc/member[@name="JPH_PhysicsSettings.checkActiveEdges"]/*' />
    [NativeTypeName("_Bool")]
    public bool checkActiveEdges;
}
