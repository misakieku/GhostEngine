namespace Ghost.Jolt;

/// <include file='JPH_DrawSettings.xml' path='doc/member[@name="JPH_DrawSettings"]/*' />
public partial struct JPH_DrawSettings
{
    /// <include file='JPH_DrawSettings.xml' path='doc/member[@name="JPH_DrawSettings.drawGetSupportFunction"]/*' />
    [NativeTypeName("_Bool")]
    public bool drawGetSupportFunction;

    /// <include file='JPH_DrawSettings.xml' path='doc/member[@name="JPH_DrawSettings.drawSupportDirection"]/*' />
    [NativeTypeName("_Bool")]
    public bool drawSupportDirection;

    /// <include file='JPH_DrawSettings.xml' path='doc/member[@name="JPH_DrawSettings.drawGetSupportingFace"]/*' />
    [NativeTypeName("_Bool")]
    public bool drawGetSupportingFace;

    /// <include file='JPH_DrawSettings.xml' path='doc/member[@name="JPH_DrawSettings.drawShape"]/*' />
    [NativeTypeName("_Bool")]
    public bool drawShape;

    /// <include file='JPH_DrawSettings.xml' path='doc/member[@name="JPH_DrawSettings.drawShapeWireframe"]/*' />
    [NativeTypeName("_Bool")]
    public bool drawShapeWireframe;

    /// <include file='JPH_DrawSettings.xml' path='doc/member[@name="JPH_DrawSettings.drawShapeColor"]/*' />
    public JPH_BodyManager_ShapeColor drawShapeColor;

    /// <include file='JPH_DrawSettings.xml' path='doc/member[@name="JPH_DrawSettings.drawBoundingBox"]/*' />
    [NativeTypeName("_Bool")]
    public bool drawBoundingBox;

    /// <include file='JPH_DrawSettings.xml' path='doc/member[@name="JPH_DrawSettings.drawCenterOfMassTransform"]/*' />
    [NativeTypeName("_Bool")]
    public bool drawCenterOfMassTransform;

    /// <include file='JPH_DrawSettings.xml' path='doc/member[@name="JPH_DrawSettings.drawWorldTransform"]/*' />
    [NativeTypeName("_Bool")]
    public bool drawWorldTransform;

    /// <include file='JPH_DrawSettings.xml' path='doc/member[@name="JPH_DrawSettings.drawVelocity"]/*' />
    [NativeTypeName("_Bool")]
    public bool drawVelocity;

    /// <include file='JPH_DrawSettings.xml' path='doc/member[@name="JPH_DrawSettings.drawMassAndInertia"]/*' />
    [NativeTypeName("_Bool")]
    public bool drawMassAndInertia;

    /// <include file='JPH_DrawSettings.xml' path='doc/member[@name="JPH_DrawSettings.drawSleepStats"]/*' />
    [NativeTypeName("_Bool")]
    public bool drawSleepStats;

    /// <include file='JPH_DrawSettings.xml' path='doc/member[@name="JPH_DrawSettings.drawSoftBodyVertices"]/*' />
    [NativeTypeName("_Bool")]
    public bool drawSoftBodyVertices;

    /// <include file='JPH_DrawSettings.xml' path='doc/member[@name="JPH_DrawSettings.drawSoftBodyVertexVelocities"]/*' />
    [NativeTypeName("_Bool")]
    public bool drawSoftBodyVertexVelocities;

    /// <include file='JPH_DrawSettings.xml' path='doc/member[@name="JPH_DrawSettings.drawSoftBodyEdgeConstraints"]/*' />
    [NativeTypeName("_Bool")]
    public bool drawSoftBodyEdgeConstraints;

    /// <include file='JPH_DrawSettings.xml' path='doc/member[@name="JPH_DrawSettings.drawSoftBodyBendConstraints"]/*' />
    [NativeTypeName("_Bool")]
    public bool drawSoftBodyBendConstraints;

    /// <include file='JPH_DrawSettings.xml' path='doc/member[@name="JPH_DrawSettings.drawSoftBodyVolumeConstraints"]/*' />
    [NativeTypeName("_Bool")]
    public bool drawSoftBodyVolumeConstraints;

    /// <include file='JPH_DrawSettings.xml' path='doc/member[@name="JPH_DrawSettings.drawSoftBodySkinConstraints"]/*' />
    [NativeTypeName("_Bool")]
    public bool drawSoftBodySkinConstraints;

    /// <include file='JPH_DrawSettings.xml' path='doc/member[@name="JPH_DrawSettings.drawSoftBodyLRAConstraints"]/*' />
    [NativeTypeName("_Bool")]
    public bool drawSoftBodyLRAConstraints;

    /// <include file='JPH_DrawSettings.xml' path='doc/member[@name="JPH_DrawSettings.drawSoftBodyPredictedBounds"]/*' />
    [NativeTypeName("_Bool")]
    public bool drawSoftBodyPredictedBounds;

    /// <include file='JPH_DrawSettings.xml' path='doc/member[@name="JPH_DrawSettings.drawSoftBodyConstraintColor"]/*' />
    public JPH_SoftBodyConstraintColor drawSoftBodyConstraintColor;
}
