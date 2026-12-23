using System.Runtime.InteropServices;

namespace Ghost.Jolt;

public static unsafe partial class Api
{
    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_JobSystemThreadPool_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_JobSystem* JPH_JobSystemThreadPool_Create([NativeTypeName("const JobSystemThreadPoolConfig *")] JobSystemThreadPoolConfig* config);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_JobSystemCallback_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_JobSystem* JPH_JobSystemCallback_Create([NativeTypeName("const JPH_JobSystemConfig *")] JPH_JobSystemConfig* config);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_JobSystem_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_JobSystem_Destroy(JPH_JobSystem* jobSystem);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_RegisterDefaultAllocator"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_RegisterDefaultAllocator();

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CreateFactory"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CreateFactory();

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DestroyFactory"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_DestroyFactory();

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_RegisterTypes"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_RegisterTypes();

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_UnregisterTypes"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_UnregisterTypes();

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SetTraceHandler"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SetTraceHandler([NativeTypeName("JPH_TraceFunc")] delegate* unmanaged[Cdecl]<sbyte*, void> handler);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SetAssertFailureHandler"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SetAssertFailureHandler([NativeTypeName("JPH_AssertFailureFunc")] delegate* unmanaged[Cdecl]<sbyte*, sbyte*, sbyte*, uint, bool> handler);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CollideShapeResult_FreeMembers"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CollideShapeResult_FreeMembers(JPH_CollideShapeResult* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CollisionEstimationResult_FreeMembers"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CollisionEstimationResult_FreeMembers(JPH_CollisionEstimationResult* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BroadPhaseLayerInterface_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BroadPhaseLayerInterface_Destroy(JPH_BroadPhaseLayerInterface* bpInterface);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BroadPhaseLayerInterfaceMask_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_BroadPhaseLayerInterface* JPH_BroadPhaseLayerInterfaceMask_Create([NativeTypeName("uint32_t")] uint numBroadPhaseLayers);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BroadPhaseLayerInterfaceMask_ConfigureLayer"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BroadPhaseLayerInterfaceMask_ConfigureLayer(JPH_BroadPhaseLayerInterface* bpInterface, [NativeTypeName("JPH_BroadPhaseLayer")] byte broadPhaseLayer, [NativeTypeName("uint32_t")] uint groupsToInclude, [NativeTypeName("uint32_t")] uint groupsToExclude);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BroadPhaseLayerInterfaceTable_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_BroadPhaseLayerInterface* JPH_BroadPhaseLayerInterfaceTable_Create([NativeTypeName("uint32_t")] uint numObjectLayers, [NativeTypeName("uint32_t")] uint numBroadPhaseLayers);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BroadPhaseLayerInterfaceTable_MapObjectToBroadPhaseLayer"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BroadPhaseLayerInterfaceTable_MapObjectToBroadPhaseLayer(JPH_BroadPhaseLayerInterface* bpInterface, [NativeTypeName("JPH_ObjectLayer")] uint objectLayer, [NativeTypeName("JPH_BroadPhaseLayer")] byte broadPhaseLayer);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ObjectLayerPairFilter_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_ObjectLayerPairFilter_Destroy(JPH_ObjectLayerPairFilter* filter);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ObjectLayerPairFilterMask_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_ObjectLayerPairFilter* JPH_ObjectLayerPairFilterMask_Create();

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ObjectLayerPairFilterMask_GetObjectLayer"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("JPH_ObjectLayer")]
    public static extern uint JPH_ObjectLayerPairFilterMask_GetObjectLayer([NativeTypeName("uint32_t")] uint group, [NativeTypeName("uint32_t")] uint mask);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ObjectLayerPairFilterMask_GetGroup"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_ObjectLayerPairFilterMask_GetGroup([NativeTypeName("JPH_ObjectLayer")] uint layer);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ObjectLayerPairFilterMask_GetMask"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_ObjectLayerPairFilterMask_GetMask([NativeTypeName("JPH_ObjectLayer")] uint layer);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ObjectLayerPairFilterTable_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_ObjectLayerPairFilter* JPH_ObjectLayerPairFilterTable_Create([NativeTypeName("uint32_t")] uint numObjectLayers);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ObjectLayerPairFilterTable_DisableCollision"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_ObjectLayerPairFilterTable_DisableCollision(JPH_ObjectLayerPairFilter* objectFilter, [NativeTypeName("JPH_ObjectLayer")] uint layer1, [NativeTypeName("JPH_ObjectLayer")] uint layer2);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ObjectLayerPairFilterTable_EnableCollision"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_ObjectLayerPairFilterTable_EnableCollision(JPH_ObjectLayerPairFilter* objectFilter, [NativeTypeName("JPH_ObjectLayer")] uint layer1, [NativeTypeName("JPH_ObjectLayer")] uint layer2);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ObjectLayerPairFilterTable_ShouldCollide"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_ObjectLayerPairFilterTable_ShouldCollide(JPH_ObjectLayerPairFilter* objectFilter, [NativeTypeName("JPH_ObjectLayer")] uint layer1, [NativeTypeName("JPH_ObjectLayer")] uint layer2);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ObjectVsBroadPhaseLayerFilter_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_ObjectVsBroadPhaseLayerFilter_Destroy(JPH_ObjectVsBroadPhaseLayerFilter* filter);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ObjectVsBroadPhaseLayerFilterMask_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_ObjectVsBroadPhaseLayerFilter* JPH_ObjectVsBroadPhaseLayerFilterMask_Create([NativeTypeName("const JPH_BroadPhaseLayerInterface *")] JPH_BroadPhaseLayerInterface* broadPhaseLayerInterface);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ObjectVsBroadPhaseLayerFilterTable_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_ObjectVsBroadPhaseLayerFilter* JPH_ObjectVsBroadPhaseLayerFilterTable_Create(JPH_BroadPhaseLayerInterface* broadPhaseLayerInterface, [NativeTypeName("uint32_t")] uint numBroadPhaseLayers, JPH_ObjectLayerPairFilter* objectLayerPairFilter, [NativeTypeName("uint32_t")] uint numObjectLayers);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DrawSettings_InitDefault"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_DrawSettings_InitDefault(JPH_DrawSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_PhysicsSystem* JPH_PhysicsSystem_Create([NativeTypeName("const JPH_PhysicsSystemSettings *")] JPH_PhysicsSystemSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_PhysicsSystem_Destroy(JPH_PhysicsSystem* system);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_SetPhysicsSettings"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_PhysicsSystem_SetPhysicsSettings(JPH_PhysicsSystem* system, JPH_PhysicsSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_GetPhysicsSettings"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_PhysicsSystem_GetPhysicsSettings(JPH_PhysicsSystem* system, JPH_PhysicsSettings* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_OptimizeBroadPhase"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_PhysicsSystem_OptimizeBroadPhase(JPH_PhysicsSystem* system);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_Update"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_PhysicsUpdateError JPH_PhysicsSystem_Update(JPH_PhysicsSystem* system, float deltaTime, int collisionSteps, JPH_TempAllocator* tempAllocator, JPH_JobSystem* jobSystem);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_GetBodyInterface"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_BodyInterface* JPH_PhysicsSystem_GetBodyInterface(JPH_PhysicsSystem* system);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_GetBodyInterfaceNoLock"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_BodyInterface* JPH_PhysicsSystem_GetBodyInterfaceNoLock(JPH_PhysicsSystem* system);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_GetBodyLockInterface"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_BodyLockInterface *")]
    public static extern JPH_BodyLockInterface* JPH_PhysicsSystem_GetBodyLockInterface([NativeTypeName("const JPH_PhysicsSystem *")] JPH_PhysicsSystem* system);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_GetBodyLockInterfaceNoLock"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_BodyLockInterface *")]
    public static extern JPH_BodyLockInterface* JPH_PhysicsSystem_GetBodyLockInterfaceNoLock([NativeTypeName("const JPH_PhysicsSystem *")] JPH_PhysicsSystem* system);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_GetBroadPhaseLayerInterface"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_BroadPhaseLayerInterface *")]
    public static extern JPH_BroadPhaseLayerInterface* JPH_PhysicsSystem_GetBroadPhaseLayerInterface([NativeTypeName("const JPH_PhysicsSystem *")] JPH_PhysicsSystem* system);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_GetObjectVsBroadPhaseLayerFilter"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_ObjectVsBroadPhaseLayerFilter *")]
    public static extern JPH_ObjectVsBroadPhaseLayerFilter* JPH_PhysicsSystem_GetObjectVsBroadPhaseLayerFilter([NativeTypeName("const JPH_PhysicsSystem *")] JPH_PhysicsSystem* system);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_GetObjectLayerPairFilter"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_ObjectLayerPairFilter *")]
    public static extern JPH_ObjectLayerPairFilter* JPH_PhysicsSystem_GetObjectLayerPairFilter([NativeTypeName("const JPH_PhysicsSystem *")] JPH_PhysicsSystem* system);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_GetBroadPhaseQuery"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_BroadPhaseQuery *")]
    public static extern JPH_BroadPhaseQuery* JPH_PhysicsSystem_GetBroadPhaseQuery([NativeTypeName("const JPH_PhysicsSystem *")] JPH_PhysicsSystem* system);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_GetNarrowPhaseQuery"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_NarrowPhaseQuery *")]
    public static extern JPH_NarrowPhaseQuery* JPH_PhysicsSystem_GetNarrowPhaseQuery([NativeTypeName("const JPH_PhysicsSystem *")] JPH_PhysicsSystem* system);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_GetNarrowPhaseQueryNoLock"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_NarrowPhaseQuery *")]
    public static extern JPH_NarrowPhaseQuery* JPH_PhysicsSystem_GetNarrowPhaseQueryNoLock([NativeTypeName("const JPH_PhysicsSystem *")] JPH_PhysicsSystem* system);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_SetContactListener"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_PhysicsSystem_SetContactListener(JPH_PhysicsSystem* system, JPH_ContactListener* listener);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_SetBodyActivationListener"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_PhysicsSystem_SetBodyActivationListener(JPH_PhysicsSystem* system, JPH_BodyActivationListener* listener);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_SetSimShapeFilter"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_PhysicsSystem_SetSimShapeFilter(JPH_PhysicsSystem* system, [NativeTypeName("const JPH_SimShapeFilter *")] JPH_SimShapeFilter* filter);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_WereBodiesInContact"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_PhysicsSystem_WereBodiesInContact([NativeTypeName("const JPH_PhysicsSystem *")] JPH_PhysicsSystem* system, [NativeTypeName("JPH_BodyID")] uint body1, [NativeTypeName("JPH_BodyID")] uint body2);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_GetNumBodies"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_PhysicsSystem_GetNumBodies([NativeTypeName("const JPH_PhysicsSystem *")] JPH_PhysicsSystem* system);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_GetNumActiveBodies"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_PhysicsSystem_GetNumActiveBodies([NativeTypeName("const JPH_PhysicsSystem *")] JPH_PhysicsSystem* system, JPH_BodyType type);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_GetMaxBodies"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_PhysicsSystem_GetMaxBodies([NativeTypeName("const JPH_PhysicsSystem *")] JPH_PhysicsSystem* system);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_GetNumConstraints"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_PhysicsSystem_GetNumConstraints([NativeTypeName("const JPH_PhysicsSystem *")] JPH_PhysicsSystem* system);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_SetGravity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_PhysicsSystem_SetGravity(JPH_PhysicsSystem* system, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_GetGravity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_PhysicsSystem_GetGravity(JPH_PhysicsSystem* system, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_AddConstraint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_PhysicsSystem_AddConstraint(JPH_PhysicsSystem* system, JPH_Constraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_RemoveConstraint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_PhysicsSystem_RemoveConstraint(JPH_PhysicsSystem* system, JPH_Constraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_AddConstraints"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_PhysicsSystem_AddConstraints(JPH_PhysicsSystem* system, JPH_Constraint** constraints, [NativeTypeName("uint32_t")] uint count);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_RemoveConstraints"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_PhysicsSystem_RemoveConstraints(JPH_PhysicsSystem* system, JPH_Constraint** constraints, [NativeTypeName("uint32_t")] uint count);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_AddStepListener"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_PhysicsSystem_AddStepListener(JPH_PhysicsSystem* system, JPH_PhysicsStepListener* listener);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_RemoveStepListener"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_PhysicsSystem_RemoveStepListener(JPH_PhysicsSystem* system, JPH_PhysicsStepListener* listener);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_GetBodies"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_PhysicsSystem_GetBodies([NativeTypeName("const JPH_PhysicsSystem *")] JPH_PhysicsSystem* system, [NativeTypeName("JPH_BodyID *")] uint* ids, [NativeTypeName("uint32_t")] uint count);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_GetActiveBodies"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_PhysicsSystem_GetActiveBodies([NativeTypeName("const JPH_PhysicsSystem *")] JPH_PhysicsSystem* system, JPH_BodyType type, [NativeTypeName("JPH_BodyID *")] uint* ids, [NativeTypeName("uint32_t")] uint count);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_GetActiveBodiesUnsafe"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_BodyID *")]
    public static extern uint* JPH_PhysicsSystem_GetActiveBodiesUnsafe([NativeTypeName("const JPH_PhysicsSystem *")] JPH_PhysicsSystem* system, JPH_BodyType type);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_GetConstraints"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_PhysicsSystem_GetConstraints([NativeTypeName("const JPH_PhysicsSystem *")] JPH_PhysicsSystem* system, [NativeTypeName("const JPH_Constraint **")] JPH_Constraint** constraints, [NativeTypeName("uint32_t")] uint count);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_ActivateBodiesInAABox"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_PhysicsSystem_ActivateBodiesInAABox(JPH_PhysicsSystem* system, [NativeTypeName("const JPH_AABox *")] JPH_AABox* box, [NativeTypeName("JPH_ObjectLayer")] uint layer);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_DrawBodies"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_PhysicsSystem_DrawBodies(JPH_PhysicsSystem* system, [NativeTypeName("const JPH_DrawSettings *")] JPH_DrawSettings* settings, JPH_DebugRenderer* renderer, [NativeTypeName("const JPH_BodyDrawFilter *")] JPH_BodyDrawFilter* bodyFilter);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_DrawConstraints"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_PhysicsSystem_DrawConstraints(JPH_PhysicsSystem* system, JPH_DebugRenderer* renderer);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_DrawConstraintLimits"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_PhysicsSystem_DrawConstraintLimits(JPH_PhysicsSystem* system, JPH_DebugRenderer* renderer);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_DrawConstraintReferenceFrame"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_PhysicsSystem_DrawConstraintReferenceFrame(JPH_PhysicsSystem* system, JPH_DebugRenderer* renderer);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsStepListener_SetProcs"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_PhysicsStepListener_SetProcs([NativeTypeName("const JPH_PhysicsStepListener_Procs *")] JPH_PhysicsStepListener_Procs* procs);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsStepListener_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_PhysicsStepListener* JPH_PhysicsStepListener_Create(void* userData);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsStepListener_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_PhysicsStepListener_Destroy(JPH_PhysicsStepListener* listener);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Math_Sin"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_Math_Sin(float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Math_Cos"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_Math_Cos(float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Quat_FromTo"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Quat_FromTo([NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* from, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* to, JPH_Quat* quat);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Quat_GetAxisAngle"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Quat_GetAxisAngle([NativeTypeName("const JPH_Quat *")] JPH_Quat* quat, JPH_Vec3* outAxis, float* outAngle);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Quat_GetEulerAngles"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Quat_GetEulerAngles([NativeTypeName("const JPH_Quat *")] JPH_Quat* quat, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Quat_RotateAxisX"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Quat_RotateAxisX([NativeTypeName("const JPH_Quat *")] JPH_Quat* quat, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Quat_RotateAxisY"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Quat_RotateAxisY([NativeTypeName("const JPH_Quat *")] JPH_Quat* quat, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Quat_RotateAxisZ"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Quat_RotateAxisZ([NativeTypeName("const JPH_Quat *")] JPH_Quat* quat, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Quat_Inversed"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Quat_Inversed([NativeTypeName("const JPH_Quat *")] JPH_Quat* quat, JPH_Quat* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Quat_GetPerpendicular"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Quat_GetPerpendicular([NativeTypeName("const JPH_Quat *")] JPH_Quat* quat, JPH_Quat* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Quat_GetRotationAngle"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_Quat_GetRotationAngle([NativeTypeName("const JPH_Quat *")] JPH_Quat* quat, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* axis);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Quat_FromEulerAngles"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Quat_FromEulerAngles([NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* angles, JPH_Quat* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Quat_Add"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Quat_Add([NativeTypeName("const JPH_Quat *")] JPH_Quat* q1, [NativeTypeName("const JPH_Quat *")] JPH_Quat* q2, JPH_Quat* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Quat_Subtract"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Quat_Subtract([NativeTypeName("const JPH_Quat *")] JPH_Quat* q1, [NativeTypeName("const JPH_Quat *")] JPH_Quat* q2, JPH_Quat* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Quat_Multiply"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Quat_Multiply([NativeTypeName("const JPH_Quat *")] JPH_Quat* q1, [NativeTypeName("const JPH_Quat *")] JPH_Quat* q2, JPH_Quat* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Quat_MultiplyScalar"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Quat_MultiplyScalar([NativeTypeName("const JPH_Quat *")] JPH_Quat* q, float scalar, JPH_Quat* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Quat_DivideScalar"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Quat_DivideScalar([NativeTypeName("const JPH_Quat *")] JPH_Quat* q, float scalar, JPH_Quat* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Quat_Dot"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Quat_Dot([NativeTypeName("const JPH_Quat *")] JPH_Quat* q1, [NativeTypeName("const JPH_Quat *")] JPH_Quat* q2, float* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Quat_Conjugated"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Quat_Conjugated([NativeTypeName("const JPH_Quat *")] JPH_Quat* quat, JPH_Quat* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Quat_GetTwist"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Quat_GetTwist([NativeTypeName("const JPH_Quat *")] JPH_Quat* quat, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* axis, JPH_Quat* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Quat_GetSwingTwist"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Quat_GetSwingTwist([NativeTypeName("const JPH_Quat *")] JPH_Quat* quat, JPH_Quat* outSwing, JPH_Quat* outTwist);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Quat_Lerp"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Quat_Lerp([NativeTypeName("const JPH_Quat *")] JPH_Quat* from, [NativeTypeName("const JPH_Quat *")] JPH_Quat* to, float fraction, JPH_Quat* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Quat_Slerp"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Quat_Slerp([NativeTypeName("const JPH_Quat *")] JPH_Quat* from, [NativeTypeName("const JPH_Quat *")] JPH_Quat* to, float fraction, JPH_Quat* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Quat_Rotate"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Quat_Rotate([NativeTypeName("const JPH_Quat *")] JPH_Quat* quat, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* vec, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Quat_InverseRotate"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Quat_InverseRotate([NativeTypeName("const JPH_Quat *")] JPH_Quat* quat, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* vec, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Vec3_AxisX"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Vec3_AxisX(JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Vec3_AxisY"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Vec3_AxisY(JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Vec3_AxisZ"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Vec3_AxisZ(JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Vec3_IsClose"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_Vec3_IsClose([NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* v1, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* v2, float maxDistSq);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Vec3_IsNearZero"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_Vec3_IsNearZero([NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* v, float maxDistSq);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Vec3_IsNormalized"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_Vec3_IsNormalized([NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* v, float tolerance);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Vec3_IsNaN"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_Vec3_IsNaN([NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* v);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Vec3_Negate"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Vec3_Negate([NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* v, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Vec3_Normalized"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Vec3_Normalized([NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* v, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Vec3_Cross"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Vec3_Cross([NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* v1, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* v2, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Vec3_Abs"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Vec3_Abs([NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* v, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Vec3_Length"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_Vec3_Length([NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* v);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Vec3_LengthSquared"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_Vec3_LengthSquared([NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* v);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Vec3_DotProduct"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Vec3_DotProduct([NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* v1, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* v2, float* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Vec3_Normalize"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Vec3_Normalize([NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* v, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Vec3_Add"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Vec3_Add([NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* v1, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* v2, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Vec3_Subtract"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Vec3_Subtract([NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* v1, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* v2, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Vec3_Multiply"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Vec3_Multiply([NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* v1, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* v2, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Vec3_MultiplyScalar"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Vec3_MultiplyScalar([NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* v, float scalar, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Vec3_MultiplyMatrix"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Vec3_MultiplyMatrix([NativeTypeName("const JPH_Mat4 *")] JPH_Mat4* left, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* right, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Vec3_Divide"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Vec3_Divide([NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* v1, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* v2, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Vec3_DivideScalar"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Vec3_DivideScalar([NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* v, float scalar, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Vec3_GetNormalizedPerpendicular"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Vec3_GetNormalizedPerpendicular([NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* v, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Mat4_Add"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Mat4_Add([NativeTypeName("const JPH_Mat4 *")] JPH_Mat4* m1, [NativeTypeName("const JPH_Mat4 *")] JPH_Mat4* m2, JPH_Mat4* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Mat4_Subtract"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Mat4_Subtract([NativeTypeName("const JPH_Mat4 *")] JPH_Mat4* m1, [NativeTypeName("const JPH_Mat4 *")] JPH_Mat4* m2, JPH_Mat4* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Mat4_Multiply"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Mat4_Multiply([NativeTypeName("const JPH_Mat4 *")] JPH_Mat4* m1, [NativeTypeName("const JPH_Mat4 *")] JPH_Mat4* m2, JPH_Mat4* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Mat4_MultiplyScalar"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Mat4_MultiplyScalar([NativeTypeName("const JPH_Mat4 *")] JPH_Mat4* m, float scalar, JPH_Mat4* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Mat4_Zero"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Mat4_Zero(JPH_Mat4* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Mat4_Identity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Mat4_Identity(JPH_Mat4* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Mat4_Rotation"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Mat4_Rotation(JPH_Mat4* result, [NativeTypeName("const JPH_Quat *")] JPH_Quat* rotation);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Mat4_Rotation2"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Mat4_Rotation2(JPH_Mat4* result, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* axis, float angle);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Mat4_Translation"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Mat4_Translation(JPH_Mat4* result, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* translation);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Mat4_RotationTranslation"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Mat4_RotationTranslation(JPH_Mat4* result, [NativeTypeName("const JPH_Quat *")] JPH_Quat* rotation, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* translation);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Mat4_InverseRotationTranslation"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Mat4_InverseRotationTranslation(JPH_Mat4* result, [NativeTypeName("const JPH_Quat *")] JPH_Quat* rotation, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* translation);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Mat4_Scale"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Mat4_Scale(JPH_Mat4* result, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* scale);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Mat4_Transposed"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Mat4_Transposed([NativeTypeName("const JPH_Mat4 *")] JPH_Mat4* m, JPH_Mat4* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Mat4_Inversed"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Mat4_Inversed([NativeTypeName("const JPH_Mat4 *")] JPH_Mat4* matrix, JPH_Mat4* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Mat4_GetAxisX"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Mat4_GetAxisX([NativeTypeName("const JPH_Mat4 *")] JPH_Mat4* matrix, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Mat4_GetAxisY"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Mat4_GetAxisY([NativeTypeName("const JPH_Mat4 *")] JPH_Mat4* matrix, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Mat4_GetAxisZ"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Mat4_GetAxisZ([NativeTypeName("const JPH_Mat4 *")] JPH_Mat4* matrix, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Mat4_GetTranslation"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Mat4_GetTranslation([NativeTypeName("const JPH_Mat4 *")] JPH_Mat4* matrix, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Mat4_GetQuaternion"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Mat4_GetQuaternion([NativeTypeName("const JPH_Mat4 *")] JPH_Mat4* matrix, JPH_Quat* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsMaterial_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_PhysicsMaterial* JPH_PhysicsMaterial_Create([NativeTypeName("const char *")] sbyte* name, [NativeTypeName("uint32_t")] uint color);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsMaterial_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_PhysicsMaterial_Destroy(JPH_PhysicsMaterial* material);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsMaterial_GetDebugName"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const char *")]
    public static extern sbyte* JPH_PhysicsMaterial_GetDebugName([NativeTypeName("const JPH_PhysicsMaterial *")] JPH_PhysicsMaterial* material);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsMaterial_GetDebugColor"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_PhysicsMaterial_GetDebugColor([NativeTypeName("const JPH_PhysicsMaterial *")] JPH_PhysicsMaterial* material);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_GroupFilter_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_GroupFilter_Destroy(JPH_GroupFilter* groupFilter);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_GroupFilter_CanCollide"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_GroupFilter_CanCollide(JPH_GroupFilter* groupFilter, [NativeTypeName("const JPH_CollisionGroup *")] JPH_CollisionGroup* group1, [NativeTypeName("const JPH_CollisionGroup *")] JPH_CollisionGroup* group2);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_GroupFilterTable_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_GroupFilterTable* JPH_GroupFilterTable_Create([NativeTypeName("uint32_t")] uint numSubGroups);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_GroupFilterTable_DisableCollision"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_GroupFilterTable_DisableCollision(JPH_GroupFilterTable* table, [NativeTypeName("JPH_CollisionSubGroupID")] uint subGroup1, [NativeTypeName("JPH_CollisionSubGroupID")] uint subGroup2);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_GroupFilterTable_EnableCollision"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_GroupFilterTable_EnableCollision(JPH_GroupFilterTable* table, [NativeTypeName("JPH_CollisionSubGroupID")] uint subGroup1, [NativeTypeName("JPH_CollisionSubGroupID")] uint subGroup2);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_GroupFilterTable_IsCollisionEnabled"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_GroupFilterTable_IsCollisionEnabled(JPH_GroupFilterTable* table, [NativeTypeName("JPH_CollisionSubGroupID")] uint subGroup1, [NativeTypeName("JPH_CollisionSubGroupID")] uint subGroup2);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ShapeSettings_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_ShapeSettings_Destroy(JPH_ShapeSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ShapeSettings_GetUserData"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint64_t")]
    public static extern ulong JPH_ShapeSettings_GetUserData([NativeTypeName("const JPH_ShapeSettings *")] JPH_ShapeSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ShapeSettings_SetUserData"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_ShapeSettings_SetUserData(JPH_ShapeSettings* settings, [NativeTypeName("uint64_t")] ulong userData);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Shape_Draw"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Shape_Draw([NativeTypeName("const JPH_Shape *")] JPH_Shape* shape, JPH_DebugRenderer* renderer, [NativeTypeName("const JPH_RMat4 *")] JPH_Mat4* centerOfMassTransform, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* scale, [NativeTypeName("JPH_Color")] uint color, [NativeTypeName("_Bool")] bool useMaterialColors, [NativeTypeName("_Bool")] bool drawWireframe);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Shape_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Shape_Destroy(JPH_Shape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Shape_GetType"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_ShapeType JPH_Shape_GetType([NativeTypeName("const JPH_Shape *")] JPH_Shape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Shape_GetSubType"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_ShapeSubType JPH_Shape_GetSubType([NativeTypeName("const JPH_Shape *")] JPH_Shape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Shape_GetUserData"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint64_t")]
    public static extern ulong JPH_Shape_GetUserData([NativeTypeName("const JPH_Shape *")] JPH_Shape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Shape_SetUserData"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Shape_SetUserData(JPH_Shape* shape, [NativeTypeName("uint64_t")] ulong userData);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Shape_MustBeStatic"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_Shape_MustBeStatic([NativeTypeName("const JPH_Shape *")] JPH_Shape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Shape_GetCenterOfMass"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Shape_GetCenterOfMass([NativeTypeName("const JPH_Shape *")] JPH_Shape* shape, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Shape_GetLocalBounds"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Shape_GetLocalBounds([NativeTypeName("const JPH_Shape *")] JPH_Shape* shape, JPH_AABox* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Shape_GetSubShapeIDBitsRecursive"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_Shape_GetSubShapeIDBitsRecursive([NativeTypeName("const JPH_Shape *")] JPH_Shape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Shape_GetWorldSpaceBounds"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Shape_GetWorldSpaceBounds([NativeTypeName("const JPH_Shape *")] JPH_Shape* shape, [NativeTypeName("JPH_RMat4 *")] JPH_Mat4* centerOfMassTransform, JPH_Vec3* scale, JPH_AABox* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Shape_GetInnerRadius"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_Shape_GetInnerRadius([NativeTypeName("const JPH_Shape *")] JPH_Shape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Shape_GetMassProperties"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Shape_GetMassProperties([NativeTypeName("const JPH_Shape *")] JPH_Shape* shape, JPH_MassProperties* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Shape_GetLeafShape"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_Shape *")]
    public static extern JPH_Shape* JPH_Shape_GetLeafShape([NativeTypeName("const JPH_Shape *")] JPH_Shape* shape, [NativeTypeName("JPH_SubShapeID")] uint subShapeID, [NativeTypeName("JPH_SubShapeID *")] uint* remainder);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Shape_GetMaterial"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_PhysicsMaterial *")]
    public static extern JPH_PhysicsMaterial* JPH_Shape_GetMaterial([NativeTypeName("const JPH_Shape *")] JPH_Shape* shape, [NativeTypeName("JPH_SubShapeID")] uint subShapeID);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Shape_GetSurfaceNormal"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Shape_GetSurfaceNormal([NativeTypeName("const JPH_Shape *")] JPH_Shape* shape, [NativeTypeName("JPH_SubShapeID")] uint subShapeID, JPH_Vec3* localPosition, JPH_Vec3* normal);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Shape_GetSupportingFace"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Shape_GetSupportingFace([NativeTypeName("const JPH_Shape *")] JPH_Shape* shape, [NativeTypeName("const JPH_SubShapeID")] uint subShapeID, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* direction, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* scale, [NativeTypeName("const JPH_Mat4 *")] JPH_Mat4* centerOfMassTransform, JPH_SupportingFace* outVertices);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Shape_GetVolume"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_Shape_GetVolume([NativeTypeName("const JPH_Shape *")] JPH_Shape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Shape_IsValidScale"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_Shape_IsValidScale([NativeTypeName("const JPH_Shape *")] JPH_Shape* shape, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* scale);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Shape_MakeScaleValid"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Shape_MakeScaleValid([NativeTypeName("const JPH_Shape *")] JPH_Shape* shape, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* scale, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Shape_ScaleShape"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_Shape* JPH_Shape_ScaleShape([NativeTypeName("const JPH_Shape *")] JPH_Shape* shape, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* scale);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Shape_CastRay"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_Shape_CastRay([NativeTypeName("const JPH_Shape *")] JPH_Shape* shape, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* origin, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* direction, JPH_RayCastResult* hit);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Shape_CastRay2"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_Shape_CastRay2([NativeTypeName("const JPH_Shape *")] JPH_Shape* shape, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* origin, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* direction, [NativeTypeName("const JPH_RayCastSettings *")] JPH_RayCastSettings* rayCastSettings, JPH_CollisionCollectorType collectorType, [NativeTypeName("JPH_CastRayResultCallback *")] delegate* unmanaged[Cdecl]<void*, JPH_RayCastResult*, void> callback, void* userData, [NativeTypeName("const JPH_ShapeFilter *")] JPH_ShapeFilter* shapeFilter);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Shape_CollidePoint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_Shape_CollidePoint([NativeTypeName("const JPH_Shape *")] JPH_Shape* shape, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* point, [NativeTypeName("const JPH_ShapeFilter *")] JPH_ShapeFilter* shapeFilter);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Shape_CollidePoint2"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_Shape_CollidePoint2([NativeTypeName("const JPH_Shape *")] JPH_Shape* shape, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* point, JPH_CollisionCollectorType collectorType, [NativeTypeName("JPH_CollidePointResultCallback *")] delegate* unmanaged[Cdecl]<void*, JPH_CollidePointResult*, void> callback, void* userData, [NativeTypeName("const JPH_ShapeFilter *")] JPH_ShapeFilter* shapeFilter);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ConvexShapeSettings_GetDensity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_ConvexShapeSettings_GetDensity([NativeTypeName("const JPH_ConvexShapeSettings *")] JPH_ConvexShapeSettings* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ConvexShapeSettings_SetDensity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_ConvexShapeSettings_SetDensity(JPH_ConvexShapeSettings* shape, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ConvexShape_GetDensity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_ConvexShape_GetDensity([NativeTypeName("const JPH_ConvexShape *")] JPH_ConvexShape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ConvexShape_SetDensity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_ConvexShape_SetDensity(JPH_ConvexShape* shape, float inDensity);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BoxShapeSettings_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_BoxShapeSettings* JPH_BoxShapeSettings_Create([NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* halfExtent, float convexRadius);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BoxShapeSettings_CreateShape"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_BoxShape* JPH_BoxShapeSettings_CreateShape([NativeTypeName("const JPH_BoxShapeSettings *")] JPH_BoxShapeSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BoxShape_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_BoxShape* JPH_BoxShape_Create([NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* halfExtent, float convexRadius);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BoxShape_GetHalfExtent"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BoxShape_GetHalfExtent([NativeTypeName("const JPH_BoxShape *")] JPH_BoxShape* shape, JPH_Vec3* halfExtent);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BoxShape_GetConvexRadius"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_BoxShape_GetConvexRadius([NativeTypeName("const JPH_BoxShape *")] JPH_BoxShape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SphereShapeSettings_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_SphereShapeSettings* JPH_SphereShapeSettings_Create(float radius);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SphereShapeSettings_CreateShape"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_SphereShape* JPH_SphereShapeSettings_CreateShape([NativeTypeName("const JPH_SphereShapeSettings *")] JPH_SphereShapeSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SphereShapeSettings_GetRadius"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_SphereShapeSettings_GetRadius([NativeTypeName("const JPH_SphereShapeSettings *")] JPH_SphereShapeSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SphereShapeSettings_SetRadius"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SphereShapeSettings_SetRadius(JPH_SphereShapeSettings* settings, float radius);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SphereShape_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_SphereShape* JPH_SphereShape_Create(float radius);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SphereShape_GetRadius"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_SphereShape_GetRadius([NativeTypeName("const JPH_SphereShape *")] JPH_SphereShape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PlaneShapeSettings_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_PlaneShapeSettings* JPH_PlaneShapeSettings_Create([NativeTypeName("const JPH_Plane *")] JPH_Plane* plane, [NativeTypeName("const JPH_PhysicsMaterial *")] JPH_PhysicsMaterial* material, float halfExtent);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PlaneShapeSettings_CreateShape"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_PlaneShape* JPH_PlaneShapeSettings_CreateShape([NativeTypeName("const JPH_PlaneShapeSettings *")] JPH_PlaneShapeSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PlaneShape_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_PlaneShape* JPH_PlaneShape_Create([NativeTypeName("const JPH_Plane *")] JPH_Plane* plane, [NativeTypeName("const JPH_PhysicsMaterial *")] JPH_PhysicsMaterial* material, float halfExtent);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PlaneShape_GetPlane"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_PlaneShape_GetPlane([NativeTypeName("const JPH_PlaneShape *")] JPH_PlaneShape* shape, JPH_Plane* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PlaneShape_GetHalfExtent"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_PlaneShape_GetHalfExtent([NativeTypeName("const JPH_PlaneShape *")] JPH_PlaneShape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TriangleShapeSettings_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_TriangleShapeSettings* JPH_TriangleShapeSettings_Create([NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* v1, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* v2, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* v3, float convexRadius);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TriangleShapeSettings_CreateShape"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_TriangleShape* JPH_TriangleShapeSettings_CreateShape([NativeTypeName("const JPH_TriangleShapeSettings *")] JPH_TriangleShapeSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TriangleShape_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_TriangleShape* JPH_TriangleShape_Create([NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* v1, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* v2, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* v3, float convexRadius);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TriangleShape_GetConvexRadius"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_TriangleShape_GetConvexRadius([NativeTypeName("const JPH_TriangleShape *")] JPH_TriangleShape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TriangleShape_GetVertex1"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_TriangleShape_GetVertex1([NativeTypeName("const JPH_TriangleShape *")] JPH_TriangleShape* shape, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TriangleShape_GetVertex2"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_TriangleShape_GetVertex2([NativeTypeName("const JPH_TriangleShape *")] JPH_TriangleShape* shape, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TriangleShape_GetVertex3"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_TriangleShape_GetVertex3([NativeTypeName("const JPH_TriangleShape *")] JPH_TriangleShape* shape, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CapsuleShapeSettings_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_CapsuleShapeSettings* JPH_CapsuleShapeSettings_Create(float halfHeightOfCylinder, float radius);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CapsuleShapeSettings_CreateShape"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_CapsuleShape* JPH_CapsuleShapeSettings_CreateShape([NativeTypeName("const JPH_CapsuleShapeSettings *")] JPH_CapsuleShapeSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CapsuleShape_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_CapsuleShape* JPH_CapsuleShape_Create(float halfHeightOfCylinder, float radius);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CapsuleShape_GetRadius"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_CapsuleShape_GetRadius([NativeTypeName("const JPH_CapsuleShape *")] JPH_CapsuleShape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CapsuleShape_GetHalfHeightOfCylinder"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_CapsuleShape_GetHalfHeightOfCylinder([NativeTypeName("const JPH_CapsuleShape *")] JPH_CapsuleShape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CylinderShapeSettings_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_CylinderShapeSettings* JPH_CylinderShapeSettings_Create(float halfHeight, float radius, float convexRadius);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CylinderShapeSettings_CreateShape"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_CylinderShape* JPH_CylinderShapeSettings_CreateShape([NativeTypeName("const JPH_CylinderShapeSettings *")] JPH_CylinderShapeSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CylinderShape_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_CylinderShape* JPH_CylinderShape_Create(float halfHeight, float radius);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CylinderShape_GetRadius"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_CylinderShape_GetRadius([NativeTypeName("const JPH_CylinderShape *")] JPH_CylinderShape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CylinderShape_GetHalfHeight"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_CylinderShape_GetHalfHeight([NativeTypeName("const JPH_CylinderShape *")] JPH_CylinderShape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TaperedCylinderShapeSettings_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_TaperedCylinderShapeSettings* JPH_TaperedCylinderShapeSettings_Create(float halfHeightOfTaperedCylinder, float topRadius, float bottomRadius, float convexRadius, [NativeTypeName("const JPH_PhysicsMaterial *")] JPH_PhysicsMaterial* material);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TaperedCylinderShapeSettings_CreateShape"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_TaperedCylinderShape* JPH_TaperedCylinderShapeSettings_CreateShape([NativeTypeName("const JPH_TaperedCylinderShapeSettings *")] JPH_TaperedCylinderShapeSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TaperedCylinderShape_GetTopRadius"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_TaperedCylinderShape_GetTopRadius([NativeTypeName("const JPH_TaperedCylinderShape *")] JPH_TaperedCylinderShape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TaperedCylinderShape_GetBottomRadius"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_TaperedCylinderShape_GetBottomRadius([NativeTypeName("const JPH_TaperedCylinderShape *")] JPH_TaperedCylinderShape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TaperedCylinderShape_GetConvexRadius"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_TaperedCylinderShape_GetConvexRadius([NativeTypeName("const JPH_TaperedCylinderShape *")] JPH_TaperedCylinderShape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TaperedCylinderShape_GetHalfHeight"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_TaperedCylinderShape_GetHalfHeight([NativeTypeName("const JPH_TaperedCylinderShape *")] JPH_TaperedCylinderShape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ConvexHullShapeSettings_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_ConvexHullShapeSettings* JPH_ConvexHullShapeSettings_Create([NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* points, [NativeTypeName("uint32_t")] uint pointsCount, float maxConvexRadius);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ConvexHullShapeSettings_CreateShape"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_ConvexHullShape* JPH_ConvexHullShapeSettings_CreateShape([NativeTypeName("const JPH_ConvexHullShapeSettings *")] JPH_ConvexHullShapeSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ConvexHullShape_GetNumPoints"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_ConvexHullShape_GetNumPoints([NativeTypeName("const JPH_ConvexHullShape *")] JPH_ConvexHullShape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ConvexHullShape_GetPoint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_ConvexHullShape_GetPoint([NativeTypeName("const JPH_ConvexHullShape *")] JPH_ConvexHullShape* shape, [NativeTypeName("uint32_t")] uint index, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ConvexHullShape_GetNumFaces"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_ConvexHullShape_GetNumFaces([NativeTypeName("const JPH_ConvexHullShape *")] JPH_ConvexHullShape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ConvexHullShape_GetNumVerticesInFace"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_ConvexHullShape_GetNumVerticesInFace([NativeTypeName("const JPH_ConvexHullShape *")] JPH_ConvexHullShape* shape, [NativeTypeName("uint32_t")] uint faceIndex);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ConvexHullShape_GetFaceVertices"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_ConvexHullShape_GetFaceVertices([NativeTypeName("const JPH_ConvexHullShape *")] JPH_ConvexHullShape* shape, [NativeTypeName("uint32_t")] uint faceIndex, [NativeTypeName("uint32_t")] uint maxVertices, [NativeTypeName("uint32_t *")] uint* vertices);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MeshShapeSettings_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_MeshShapeSettings* JPH_MeshShapeSettings_Create([NativeTypeName("const JPH_Triangle *")] JPH_Triangle* triangles, [NativeTypeName("uint32_t")] uint triangleCount);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MeshShapeSettings_Create2"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_MeshShapeSettings* JPH_MeshShapeSettings_Create2([NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* vertices, [NativeTypeName("uint32_t")] uint verticesCount, [NativeTypeName("const JPH_IndexedTriangle *")] JPH_IndexedTriangle* triangles, [NativeTypeName("uint32_t")] uint triangleCount);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MeshShapeSettings_GetMaxTrianglesPerLeaf"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_MeshShapeSettings_GetMaxTrianglesPerLeaf([NativeTypeName("const JPH_MeshShapeSettings *")] JPH_MeshShapeSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MeshShapeSettings_SetMaxTrianglesPerLeaf"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_MeshShapeSettings_SetMaxTrianglesPerLeaf(JPH_MeshShapeSettings* settings, [NativeTypeName("uint32_t")] uint value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MeshShapeSettings_GetActiveEdgeCosThresholdAngle"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_MeshShapeSettings_GetActiveEdgeCosThresholdAngle([NativeTypeName("const JPH_MeshShapeSettings *")] JPH_MeshShapeSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MeshShapeSettings_SetActiveEdgeCosThresholdAngle"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_MeshShapeSettings_SetActiveEdgeCosThresholdAngle(JPH_MeshShapeSettings* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MeshShapeSettings_GetPerTriangleUserData"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_MeshShapeSettings_GetPerTriangleUserData([NativeTypeName("const JPH_MeshShapeSettings *")] JPH_MeshShapeSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MeshShapeSettings_SetPerTriangleUserData"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_MeshShapeSettings_SetPerTriangleUserData(JPH_MeshShapeSettings* settings, [NativeTypeName("_Bool")] bool value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MeshShapeSettings_GetBuildQuality"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_Mesh_Shape_BuildQuality JPH_MeshShapeSettings_GetBuildQuality([NativeTypeName("const JPH_MeshShapeSettings *")] JPH_MeshShapeSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MeshShapeSettings_SetBuildQuality"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_MeshShapeSettings_SetBuildQuality(JPH_MeshShapeSettings* settings, JPH_Mesh_Shape_BuildQuality value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MeshShapeSettings_Sanitize"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_MeshShapeSettings_Sanitize(JPH_MeshShapeSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MeshShapeSettings_CreateShape"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_MeshShape* JPH_MeshShapeSettings_CreateShape([NativeTypeName("const JPH_MeshShapeSettings *")] JPH_MeshShapeSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MeshShape_GetTriangleUserData"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_MeshShape_GetTriangleUserData([NativeTypeName("const JPH_MeshShape *")] JPH_MeshShape* shape, [NativeTypeName("JPH_SubShapeID")] uint id);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HeightFieldShapeSettings_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_HeightFieldShapeSettings* JPH_HeightFieldShapeSettings_Create([NativeTypeName("const float *")] float* samples, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* offset, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* scale, [NativeTypeName("uint32_t")] uint sampleCount, [NativeTypeName("const uint8_t *")] byte* materialIndices);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HeightFieldShapeSettings_DetermineMinAndMaxSample"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_HeightFieldShapeSettings_DetermineMinAndMaxSample([NativeTypeName("const JPH_HeightFieldShapeSettings *")] JPH_HeightFieldShapeSettings* settings, float* pOutMinValue, float* pOutMaxValue, float* pOutQuantizationScale);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HeightFieldShapeSettings_CalculateBitsPerSampleForError"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_HeightFieldShapeSettings_CalculateBitsPerSampleForError([NativeTypeName("const JPH_HeightFieldShapeSettings *")] JPH_HeightFieldShapeSettings* settings, float maxError);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HeightFieldShapeSettings_GetOffset"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_HeightFieldShapeSettings_GetOffset([NativeTypeName("const JPH_HeightFieldShapeSettings *")] JPH_HeightFieldShapeSettings* shape, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HeightFieldShapeSettings_SetOffset"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_HeightFieldShapeSettings_SetOffset(JPH_HeightFieldShapeSettings* settings, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HeightFieldShapeSettings_GetScale"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_HeightFieldShapeSettings_GetScale([NativeTypeName("const JPH_HeightFieldShapeSettings *")] JPH_HeightFieldShapeSettings* shape, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HeightFieldShapeSettings_SetScale"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_HeightFieldShapeSettings_SetScale(JPH_HeightFieldShapeSettings* settings, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HeightFieldShapeSettings_GetSampleCount"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_HeightFieldShapeSettings_GetSampleCount([NativeTypeName("const JPH_HeightFieldShapeSettings *")] JPH_HeightFieldShapeSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HeightFieldShapeSettings_SetSampleCount"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_HeightFieldShapeSettings_SetSampleCount(JPH_HeightFieldShapeSettings* settings, [NativeTypeName("uint32_t")] uint value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HeightFieldShapeSettings_GetMinHeightValue"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_HeightFieldShapeSettings_GetMinHeightValue([NativeTypeName("const JPH_HeightFieldShapeSettings *")] JPH_HeightFieldShapeSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HeightFieldShapeSettings_SetMinHeightValue"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_HeightFieldShapeSettings_SetMinHeightValue(JPH_HeightFieldShapeSettings* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HeightFieldShapeSettings_GetMaxHeightValue"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_HeightFieldShapeSettings_GetMaxHeightValue([NativeTypeName("const JPH_HeightFieldShapeSettings *")] JPH_HeightFieldShapeSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HeightFieldShapeSettings_SetMaxHeightValue"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_HeightFieldShapeSettings_SetMaxHeightValue(JPH_HeightFieldShapeSettings* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HeightFieldShapeSettings_GetBlockSize"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_HeightFieldShapeSettings_GetBlockSize([NativeTypeName("const JPH_HeightFieldShapeSettings *")] JPH_HeightFieldShapeSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HeightFieldShapeSettings_SetBlockSize"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_HeightFieldShapeSettings_SetBlockSize(JPH_HeightFieldShapeSettings* settings, [NativeTypeName("uint32_t")] uint value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HeightFieldShapeSettings_GetBitsPerSample"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_HeightFieldShapeSettings_GetBitsPerSample([NativeTypeName("const JPH_HeightFieldShapeSettings *")] JPH_HeightFieldShapeSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HeightFieldShapeSettings_SetBitsPerSample"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_HeightFieldShapeSettings_SetBitsPerSample(JPH_HeightFieldShapeSettings* settings, [NativeTypeName("uint32_t")] uint value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HeightFieldShapeSettings_GetActiveEdgeCosThresholdAngle"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_HeightFieldShapeSettings_GetActiveEdgeCosThresholdAngle([NativeTypeName("const JPH_HeightFieldShapeSettings *")] JPH_HeightFieldShapeSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HeightFieldShapeSettings_SetActiveEdgeCosThresholdAngle"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_HeightFieldShapeSettings_SetActiveEdgeCosThresholdAngle(JPH_HeightFieldShapeSettings* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HeightFieldShapeSettings_CreateShape"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_HeightFieldShape* JPH_HeightFieldShapeSettings_CreateShape(JPH_HeightFieldShapeSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HeightFieldShape_GetSampleCount"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_HeightFieldShape_GetSampleCount([NativeTypeName("const JPH_HeightFieldShape *")] JPH_HeightFieldShape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HeightFieldShape_GetBlockSize"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_HeightFieldShape_GetBlockSize([NativeTypeName("const JPH_HeightFieldShape *")] JPH_HeightFieldShape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HeightFieldShape_GetMaterial"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_PhysicsMaterial *")]
    public static extern JPH_PhysicsMaterial* JPH_HeightFieldShape_GetMaterial([NativeTypeName("const JPH_HeightFieldShape *")] JPH_HeightFieldShape* shape, [NativeTypeName("uint32_t")] uint x, [NativeTypeName("uint32_t")] uint y);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HeightFieldShape_GetPosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_HeightFieldShape_GetPosition([NativeTypeName("const JPH_HeightFieldShape *")] JPH_HeightFieldShape* shape, [NativeTypeName("uint32_t")] uint x, [NativeTypeName("uint32_t")] uint y, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HeightFieldShape_IsNoCollision"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_HeightFieldShape_IsNoCollision([NativeTypeName("const JPH_HeightFieldShape *")] JPH_HeightFieldShape* shape, [NativeTypeName("uint32_t")] uint x, [NativeTypeName("uint32_t")] uint y);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HeightFieldShape_ProjectOntoSurface"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_HeightFieldShape_ProjectOntoSurface([NativeTypeName("const JPH_HeightFieldShape *")] JPH_HeightFieldShape* shape, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* localPosition, JPH_Vec3* outSurfacePosition, [NativeTypeName("JPH_SubShapeID *")] uint* outSubShapeID);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HeightFieldShape_GetMinHeightValue"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_HeightFieldShape_GetMinHeightValue([NativeTypeName("const JPH_HeightFieldShape *")] JPH_HeightFieldShape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HeightFieldShape_GetMaxHeightValue"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_HeightFieldShape_GetMaxHeightValue([NativeTypeName("const JPH_HeightFieldShape *")] JPH_HeightFieldShape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TaperedCapsuleShapeSettings_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_TaperedCapsuleShapeSettings* JPH_TaperedCapsuleShapeSettings_Create(float halfHeightOfTaperedCylinder, float topRadius, float bottomRadius);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TaperedCapsuleShapeSettings_CreateShape"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_TaperedCapsuleShape* JPH_TaperedCapsuleShapeSettings_CreateShape(JPH_TaperedCapsuleShapeSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TaperedCapsuleShape_GetTopRadius"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_TaperedCapsuleShape_GetTopRadius([NativeTypeName("const JPH_TaperedCapsuleShape *")] JPH_TaperedCapsuleShape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TaperedCapsuleShape_GetBottomRadius"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_TaperedCapsuleShape_GetBottomRadius([NativeTypeName("const JPH_TaperedCapsuleShape *")] JPH_TaperedCapsuleShape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TaperedCapsuleShape_GetHalfHeight"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_TaperedCapsuleShape_GetHalfHeight([NativeTypeName("const JPH_TaperedCapsuleShape *")] JPH_TaperedCapsuleShape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CompoundShapeSettings_AddShape"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CompoundShapeSettings_AddShape(JPH_CompoundShapeSettings* settings, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* position, [NativeTypeName("const JPH_Quat *")] JPH_Quat* rotation, [NativeTypeName("const JPH_ShapeSettings *")] JPH_ShapeSettings* shapeSettings, [NativeTypeName("uint32_t")] uint userData);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CompoundShapeSettings_AddShape2"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CompoundShapeSettings_AddShape2(JPH_CompoundShapeSettings* settings, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* position, [NativeTypeName("const JPH_Quat *")] JPH_Quat* rotation, [NativeTypeName("const JPH_Shape *")] JPH_Shape* shape, [NativeTypeName("uint32_t")] uint userData);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CompoundShape_GetNumSubShapes"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_CompoundShape_GetNumSubShapes([NativeTypeName("const JPH_CompoundShape *")] JPH_CompoundShape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CompoundShape_GetSubShape"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CompoundShape_GetSubShape([NativeTypeName("const JPH_CompoundShape *")] JPH_CompoundShape* shape, [NativeTypeName("uint32_t")] uint index, [NativeTypeName("const JPH_Shape **")] JPH_Shape** subShape, JPH_Vec3* positionCOM, JPH_Quat* rotation, [NativeTypeName("uint32_t *")] uint* userData);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CompoundShape_GetSubShapeIndexFromID"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_CompoundShape_GetSubShapeIndexFromID([NativeTypeName("const JPH_CompoundShape *")] JPH_CompoundShape* shape, [NativeTypeName("JPH_SubShapeID")] uint id, [NativeTypeName("JPH_SubShapeID *")] uint* remainder);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_StaticCompoundShapeSettings_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_StaticCompoundShapeSettings* JPH_StaticCompoundShapeSettings_Create();

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_StaticCompoundShape_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_StaticCompoundShape* JPH_StaticCompoundShape_Create([NativeTypeName("const JPH_StaticCompoundShapeSettings *")] JPH_StaticCompoundShapeSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MutableCompoundShapeSettings_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_MutableCompoundShapeSettings* JPH_MutableCompoundShapeSettings_Create();

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MutableCompoundShape_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_MutableCompoundShape* JPH_MutableCompoundShape_Create([NativeTypeName("const JPH_MutableCompoundShapeSettings *")] JPH_MutableCompoundShapeSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MutableCompoundShape_AddShape"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_MutableCompoundShape_AddShape(JPH_MutableCompoundShape* shape, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* position, [NativeTypeName("const JPH_Quat *")] JPH_Quat* rotation, [NativeTypeName("const JPH_Shape *")] JPH_Shape* child, [NativeTypeName("uint32_t")] uint userData, [NativeTypeName("uint32_t")] uint index);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MutableCompoundShape_RemoveShape"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_MutableCompoundShape_RemoveShape(JPH_MutableCompoundShape* shape, [NativeTypeName("uint32_t")] uint index);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MutableCompoundShape_ModifyShape"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_MutableCompoundShape_ModifyShape(JPH_MutableCompoundShape* shape, [NativeTypeName("uint32_t")] uint index, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* position, [NativeTypeName("const JPH_Quat *")] JPH_Quat* rotation);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MutableCompoundShape_ModifyShape2"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_MutableCompoundShape_ModifyShape2(JPH_MutableCompoundShape* shape, [NativeTypeName("uint32_t")] uint index, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* position, [NativeTypeName("const JPH_Quat *")] JPH_Quat* rotation, [NativeTypeName("const JPH_Shape *")] JPH_Shape* newShape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MutableCompoundShape_AdjustCenterOfMass"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_MutableCompoundShape_AdjustCenterOfMass(JPH_MutableCompoundShape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DecoratedShape_GetInnerShape"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_Shape *")]
    public static extern JPH_Shape* JPH_DecoratedShape_GetInnerShape([NativeTypeName("const JPH_DecoratedShape *")] JPH_DecoratedShape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_RotatedTranslatedShapeSettings_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_RotatedTranslatedShapeSettings* JPH_RotatedTranslatedShapeSettings_Create([NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* position, [NativeTypeName("const JPH_Quat *")] JPH_Quat* rotation, [NativeTypeName("const JPH_ShapeSettings *")] JPH_ShapeSettings* shapeSettings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_RotatedTranslatedShapeSettings_Create2"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_RotatedTranslatedShapeSettings* JPH_RotatedTranslatedShapeSettings_Create2([NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* position, [NativeTypeName("const JPH_Quat *")] JPH_Quat* rotation, [NativeTypeName("const JPH_Shape *")] JPH_Shape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_RotatedTranslatedShapeSettings_CreateShape"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_RotatedTranslatedShape* JPH_RotatedTranslatedShapeSettings_CreateShape([NativeTypeName("const JPH_RotatedTranslatedShapeSettings *")] JPH_RotatedTranslatedShapeSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_RotatedTranslatedShape_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_RotatedTranslatedShape* JPH_RotatedTranslatedShape_Create([NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* position, [NativeTypeName("const JPH_Quat *")] JPH_Quat* rotation, [NativeTypeName("const JPH_Shape *")] JPH_Shape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_RotatedTranslatedShape_GetPosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_RotatedTranslatedShape_GetPosition([NativeTypeName("const JPH_RotatedTranslatedShape *")] JPH_RotatedTranslatedShape* shape, JPH_Vec3* position);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_RotatedTranslatedShape_GetRotation"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_RotatedTranslatedShape_GetRotation([NativeTypeName("const JPH_RotatedTranslatedShape *")] JPH_RotatedTranslatedShape* shape, JPH_Quat* rotation);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ScaledShapeSettings_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_ScaledShapeSettings* JPH_ScaledShapeSettings_Create([NativeTypeName("const JPH_ShapeSettings *")] JPH_ShapeSettings* shapeSettings, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* scale);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ScaledShapeSettings_Create2"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_ScaledShapeSettings* JPH_ScaledShapeSettings_Create2([NativeTypeName("const JPH_Shape *")] JPH_Shape* shape, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* scale);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ScaledShapeSettings_CreateShape"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_ScaledShape* JPH_ScaledShapeSettings_CreateShape([NativeTypeName("const JPH_ScaledShapeSettings *")] JPH_ScaledShapeSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ScaledShape_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_ScaledShape* JPH_ScaledShape_Create([NativeTypeName("const JPH_Shape *")] JPH_Shape* shape, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* scale);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ScaledShape_GetScale"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_ScaledShape_GetScale([NativeTypeName("const JPH_ScaledShape *")] JPH_ScaledShape* shape, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_OffsetCenterOfMassShapeSettings_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_OffsetCenterOfMassShapeSettings* JPH_OffsetCenterOfMassShapeSettings_Create([NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* offset, [NativeTypeName("const JPH_ShapeSettings *")] JPH_ShapeSettings* shapeSettings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_OffsetCenterOfMassShapeSettings_Create2"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_OffsetCenterOfMassShapeSettings* JPH_OffsetCenterOfMassShapeSettings_Create2([NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* offset, [NativeTypeName("const JPH_Shape *")] JPH_Shape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_OffsetCenterOfMassShapeSettings_CreateShape"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_OffsetCenterOfMassShape* JPH_OffsetCenterOfMassShapeSettings_CreateShape([NativeTypeName("const JPH_OffsetCenterOfMassShapeSettings *")] JPH_OffsetCenterOfMassShapeSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_OffsetCenterOfMassShape_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_OffsetCenterOfMassShape* JPH_OffsetCenterOfMassShape_Create([NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* offset, [NativeTypeName("const JPH_Shape *")] JPH_Shape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_OffsetCenterOfMassShape_GetOffset"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_OffsetCenterOfMassShape_GetOffset([NativeTypeName("const JPH_OffsetCenterOfMassShape *")] JPH_OffsetCenterOfMassShape* shape, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_EmptyShapeSettings_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_EmptyShapeSettings* JPH_EmptyShapeSettings_Create([NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* centerOfMass);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_EmptyShapeSettings_CreateShape"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_EmptyShape* JPH_EmptyShapeSettings_CreateShape([NativeTypeName("const JPH_EmptyShapeSettings *")] JPH_EmptyShapeSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_BodyCreationSettings* JPH_BodyCreationSettings_Create();

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_Create2"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_BodyCreationSettings* JPH_BodyCreationSettings_Create2([NativeTypeName("const JPH_ShapeSettings *")] JPH_ShapeSettings* settings, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* position, [NativeTypeName("const JPH_Quat *")] JPH_Quat* rotation, JPH_MotionType motionType, [NativeTypeName("JPH_ObjectLayer")] uint objectLayer);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_Create3"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_BodyCreationSettings* JPH_BodyCreationSettings_Create3([NativeTypeName("const JPH_Shape *")] JPH_Shape* shape, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* position, [NativeTypeName("const JPH_Quat *")] JPH_Quat* rotation, JPH_MotionType motionType, [NativeTypeName("JPH_ObjectLayer")] uint objectLayer);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyCreationSettings_Destroy(JPH_BodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_GetPosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyCreationSettings_GetPosition(JPH_BodyCreationSettings* settings, [NativeTypeName("JPH_RVec3 *")] JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_SetPosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyCreationSettings_SetPosition(JPH_BodyCreationSettings* settings, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_GetRotation"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyCreationSettings_GetRotation(JPH_BodyCreationSettings* settings, JPH_Quat* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_SetRotation"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyCreationSettings_SetRotation(JPH_BodyCreationSettings* settings, [NativeTypeName("const JPH_Quat *")] JPH_Quat* value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_GetLinearVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyCreationSettings_GetLinearVelocity(JPH_BodyCreationSettings* settings, JPH_Vec3* velocity);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_SetLinearVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyCreationSettings_SetLinearVelocity(JPH_BodyCreationSettings* settings, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* velocity);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_GetAngularVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyCreationSettings_GetAngularVelocity(JPH_BodyCreationSettings* settings, JPH_Vec3* velocity);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_SetAngularVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyCreationSettings_SetAngularVelocity(JPH_BodyCreationSettings* settings, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* velocity);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_GetUserData"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint64_t")]
    public static extern ulong JPH_BodyCreationSettings_GetUserData([NativeTypeName("const JPH_BodyCreationSettings *")] JPH_BodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_SetUserData"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyCreationSettings_SetUserData(JPH_BodyCreationSettings* settings, [NativeTypeName("uint64_t")] ulong value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_GetObjectLayer"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("JPH_ObjectLayer")]
    public static extern uint JPH_BodyCreationSettings_GetObjectLayer([NativeTypeName("const JPH_BodyCreationSettings *")] JPH_BodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_SetObjectLayer"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyCreationSettings_SetObjectLayer(JPH_BodyCreationSettings* settings, [NativeTypeName("JPH_ObjectLayer")] uint value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_GetCollisionGroup"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyCreationSettings_GetCollisionGroup([NativeTypeName("const JPH_BodyCreationSettings *")] JPH_BodyCreationSettings* settings, JPH_CollisionGroup* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_SetCollisionGroup"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyCreationSettings_SetCollisionGroup(JPH_BodyCreationSettings* settings, [NativeTypeName("const JPH_CollisionGroup *")] JPH_CollisionGroup* value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_GetMotionType"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_MotionType JPH_BodyCreationSettings_GetMotionType([NativeTypeName("const JPH_BodyCreationSettings *")] JPH_BodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_SetMotionType"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyCreationSettings_SetMotionType(JPH_BodyCreationSettings* settings, JPH_MotionType value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_GetAllowedDOFs"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_AllowedDOFs JPH_BodyCreationSettings_GetAllowedDOFs([NativeTypeName("const JPH_BodyCreationSettings *")] JPH_BodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_SetAllowedDOFs"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyCreationSettings_SetAllowedDOFs(JPH_BodyCreationSettings* settings, JPH_AllowedDOFs value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_GetAllowDynamicOrKinematic"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_BodyCreationSettings_GetAllowDynamicOrKinematic([NativeTypeName("const JPH_BodyCreationSettings *")] JPH_BodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_SetAllowDynamicOrKinematic"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyCreationSettings_SetAllowDynamicOrKinematic(JPH_BodyCreationSettings* settings, [NativeTypeName("_Bool")] bool value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_GetIsSensor"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_BodyCreationSettings_GetIsSensor([NativeTypeName("const JPH_BodyCreationSettings *")] JPH_BodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_SetIsSensor"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyCreationSettings_SetIsSensor(JPH_BodyCreationSettings* settings, [NativeTypeName("_Bool")] bool value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_GetCollideKinematicVsNonDynamic"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_BodyCreationSettings_GetCollideKinematicVsNonDynamic([NativeTypeName("const JPH_BodyCreationSettings *")] JPH_BodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_SetCollideKinematicVsNonDynamic"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyCreationSettings_SetCollideKinematicVsNonDynamic(JPH_BodyCreationSettings* settings, [NativeTypeName("_Bool")] bool value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_GetUseManifoldReduction"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_BodyCreationSettings_GetUseManifoldReduction([NativeTypeName("const JPH_BodyCreationSettings *")] JPH_BodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_SetUseManifoldReduction"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyCreationSettings_SetUseManifoldReduction(JPH_BodyCreationSettings* settings, [NativeTypeName("_Bool")] bool value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_GetApplyGyroscopicForce"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_BodyCreationSettings_GetApplyGyroscopicForce([NativeTypeName("const JPH_BodyCreationSettings *")] JPH_BodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_SetApplyGyroscopicForce"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyCreationSettings_SetApplyGyroscopicForce(JPH_BodyCreationSettings* settings, [NativeTypeName("_Bool")] bool value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_GetMotionQuality"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_MotionQuality JPH_BodyCreationSettings_GetMotionQuality([NativeTypeName("const JPH_BodyCreationSettings *")] JPH_BodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_SetMotionQuality"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyCreationSettings_SetMotionQuality(JPH_BodyCreationSettings* settings, JPH_MotionQuality value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_GetEnhancedInternalEdgeRemoval"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_BodyCreationSettings_GetEnhancedInternalEdgeRemoval([NativeTypeName("const JPH_BodyCreationSettings *")] JPH_BodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_SetEnhancedInternalEdgeRemoval"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyCreationSettings_SetEnhancedInternalEdgeRemoval(JPH_BodyCreationSettings* settings, [NativeTypeName("_Bool")] bool value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_GetAllowSleeping"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_BodyCreationSettings_GetAllowSleeping([NativeTypeName("const JPH_BodyCreationSettings *")] JPH_BodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_SetAllowSleeping"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyCreationSettings_SetAllowSleeping(JPH_BodyCreationSettings* settings, [NativeTypeName("_Bool")] bool value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_GetFriction"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_BodyCreationSettings_GetFriction([NativeTypeName("const JPH_BodyCreationSettings *")] JPH_BodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_SetFriction"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyCreationSettings_SetFriction(JPH_BodyCreationSettings* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_GetRestitution"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_BodyCreationSettings_GetRestitution([NativeTypeName("const JPH_BodyCreationSettings *")] JPH_BodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_SetRestitution"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyCreationSettings_SetRestitution(JPH_BodyCreationSettings* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_GetLinearDamping"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_BodyCreationSettings_GetLinearDamping([NativeTypeName("const JPH_BodyCreationSettings *")] JPH_BodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_SetLinearDamping"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyCreationSettings_SetLinearDamping(JPH_BodyCreationSettings* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_GetAngularDamping"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_BodyCreationSettings_GetAngularDamping([NativeTypeName("const JPH_BodyCreationSettings *")] JPH_BodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_SetAngularDamping"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyCreationSettings_SetAngularDamping(JPH_BodyCreationSettings* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_GetMaxLinearVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_BodyCreationSettings_GetMaxLinearVelocity([NativeTypeName("const JPH_BodyCreationSettings *")] JPH_BodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_SetMaxLinearVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyCreationSettings_SetMaxLinearVelocity(JPH_BodyCreationSettings* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_GetMaxAngularVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_BodyCreationSettings_GetMaxAngularVelocity([NativeTypeName("const JPH_BodyCreationSettings *")] JPH_BodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_SetMaxAngularVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyCreationSettings_SetMaxAngularVelocity(JPH_BodyCreationSettings* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_GetGravityFactor"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_BodyCreationSettings_GetGravityFactor([NativeTypeName("const JPH_BodyCreationSettings *")] JPH_BodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_SetGravityFactor"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyCreationSettings_SetGravityFactor(JPH_BodyCreationSettings* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_GetNumVelocityStepsOverride"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_BodyCreationSettings_GetNumVelocityStepsOverride([NativeTypeName("const JPH_BodyCreationSettings *")] JPH_BodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_SetNumVelocityStepsOverride"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyCreationSettings_SetNumVelocityStepsOverride(JPH_BodyCreationSettings* settings, [NativeTypeName("uint32_t")] uint value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_GetNumPositionStepsOverride"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_BodyCreationSettings_GetNumPositionStepsOverride([NativeTypeName("const JPH_BodyCreationSettings *")] JPH_BodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_SetNumPositionStepsOverride"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyCreationSettings_SetNumPositionStepsOverride(JPH_BodyCreationSettings* settings, [NativeTypeName("uint32_t")] uint value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_GetOverrideMassProperties"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_OverrideMassProperties JPH_BodyCreationSettings_GetOverrideMassProperties([NativeTypeName("const JPH_BodyCreationSettings *")] JPH_BodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_SetOverrideMassProperties"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyCreationSettings_SetOverrideMassProperties(JPH_BodyCreationSettings* settings, JPH_OverrideMassProperties value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_GetInertiaMultiplier"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_BodyCreationSettings_GetInertiaMultiplier([NativeTypeName("const JPH_BodyCreationSettings *")] JPH_BodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_SetInertiaMultiplier"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyCreationSettings_SetInertiaMultiplier(JPH_BodyCreationSettings* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_GetMassPropertiesOverride"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyCreationSettings_GetMassPropertiesOverride([NativeTypeName("const JPH_BodyCreationSettings *")] JPH_BodyCreationSettings* settings, JPH_MassProperties* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyCreationSettings_SetMassPropertiesOverride"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyCreationSettings_SetMassPropertiesOverride(JPH_BodyCreationSettings* settings, [NativeTypeName("const JPH_MassProperties *")] JPH_MassProperties* massProperties);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Constraint_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Constraint_Destroy(JPH_Constraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Constraint_GetType"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_ConstraintType JPH_Constraint_GetType([NativeTypeName("const JPH_Constraint *")] JPH_Constraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Constraint_GetSubType"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_ConstraintSubType JPH_Constraint_GetSubType([NativeTypeName("const JPH_Constraint *")] JPH_Constraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Constraint_GetConstraintPriority"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_Constraint_GetConstraintPriority([NativeTypeName("const JPH_Constraint *")] JPH_Constraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Constraint_SetConstraintPriority"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Constraint_SetConstraintPriority(JPH_Constraint* constraint, [NativeTypeName("uint32_t")] uint priority);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Constraint_GetNumVelocityStepsOverride"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_Constraint_GetNumVelocityStepsOverride([NativeTypeName("const JPH_Constraint *")] JPH_Constraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Constraint_SetNumVelocityStepsOverride"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Constraint_SetNumVelocityStepsOverride(JPH_Constraint* constraint, [NativeTypeName("uint32_t")] uint value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Constraint_GetNumPositionStepsOverride"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_Constraint_GetNumPositionStepsOverride([NativeTypeName("const JPH_Constraint *")] JPH_Constraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Constraint_SetNumPositionStepsOverride"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Constraint_SetNumPositionStepsOverride(JPH_Constraint* constraint, [NativeTypeName("uint32_t")] uint value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Constraint_GetEnabled"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_Constraint_GetEnabled([NativeTypeName("const JPH_Constraint *")] JPH_Constraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Constraint_SetEnabled"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Constraint_SetEnabled(JPH_Constraint* constraint, [NativeTypeName("_Bool")] bool enabled);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Constraint_GetUserData"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint64_t")]
    public static extern ulong JPH_Constraint_GetUserData([NativeTypeName("const JPH_Constraint *")] JPH_Constraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Constraint_SetUserData"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Constraint_SetUserData(JPH_Constraint* constraint, [NativeTypeName("uint64_t")] ulong userData);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Constraint_NotifyShapeChanged"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Constraint_NotifyShapeChanged(JPH_Constraint* constraint, [NativeTypeName("JPH_BodyID")] uint bodyID, JPH_Vec3* deltaCOM);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Constraint_ResetWarmStart"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Constraint_ResetWarmStart(JPH_Constraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Constraint_IsActive"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_Constraint_IsActive([NativeTypeName("const JPH_Constraint *")] JPH_Constraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Constraint_SetupVelocityConstraint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Constraint_SetupVelocityConstraint(JPH_Constraint* constraint, float deltaTime);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Constraint_WarmStartVelocityConstraint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Constraint_WarmStartVelocityConstraint(JPH_Constraint* constraint, float warmStartImpulseRatio);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Constraint_SolveVelocityConstraint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_Constraint_SolveVelocityConstraint(JPH_Constraint* constraint, float deltaTime);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Constraint_SolvePositionConstraint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_Constraint_SolvePositionConstraint(JPH_Constraint* constraint, float deltaTime, float baumgarte);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TwoBodyConstraint_GetBody1"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_Body* JPH_TwoBodyConstraint_GetBody1([NativeTypeName("const JPH_TwoBodyConstraint *")] JPH_TwoBodyConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TwoBodyConstraint_GetBody2"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_Body* JPH_TwoBodyConstraint_GetBody2([NativeTypeName("const JPH_TwoBodyConstraint *")] JPH_TwoBodyConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TwoBodyConstraint_GetConstraintToBody1Matrix"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_TwoBodyConstraint_GetConstraintToBody1Matrix([NativeTypeName("const JPH_TwoBodyConstraint *")] JPH_TwoBodyConstraint* constraint, JPH_Mat4* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TwoBodyConstraint_GetConstraintToBody2Matrix"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_TwoBodyConstraint_GetConstraintToBody2Matrix([NativeTypeName("const JPH_TwoBodyConstraint *")] JPH_TwoBodyConstraint* constraint, JPH_Mat4* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_FixedConstraintSettings_Init"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_FixedConstraintSettings_Init(JPH_FixedConstraintSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_FixedConstraint_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_FixedConstraint* JPH_FixedConstraint_Create([NativeTypeName("const JPH_FixedConstraintSettings *")] JPH_FixedConstraintSettings* settings, JPH_Body* body1, JPH_Body* body2);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_FixedConstraint_GetSettings"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_FixedConstraint_GetSettings([NativeTypeName("const JPH_FixedConstraint *")] JPH_FixedConstraint* constraint, JPH_FixedConstraintSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_FixedConstraint_GetTotalLambdaPosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_FixedConstraint_GetTotalLambdaPosition([NativeTypeName("const JPH_FixedConstraint *")] JPH_FixedConstraint* constraint, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_FixedConstraint_GetTotalLambdaRotation"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_FixedConstraint_GetTotalLambdaRotation([NativeTypeName("const JPH_FixedConstraint *")] JPH_FixedConstraint* constraint, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DistanceConstraintSettings_Init"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_DistanceConstraintSettings_Init(JPH_DistanceConstraintSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DistanceConstraint_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_DistanceConstraint* JPH_DistanceConstraint_Create([NativeTypeName("const JPH_DistanceConstraintSettings *")] JPH_DistanceConstraintSettings* settings, JPH_Body* body1, JPH_Body* body2);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DistanceConstraint_GetSettings"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_DistanceConstraint_GetSettings([NativeTypeName("const JPH_DistanceConstraint *")] JPH_DistanceConstraint* constraint, JPH_DistanceConstraintSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DistanceConstraint_SetDistance"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_DistanceConstraint_SetDistance(JPH_DistanceConstraint* constraint, float minDistance, float maxDistance);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DistanceConstraint_GetMinDistance"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_DistanceConstraint_GetMinDistance(JPH_DistanceConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DistanceConstraint_GetMaxDistance"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_DistanceConstraint_GetMaxDistance(JPH_DistanceConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DistanceConstraint_GetLimitsSpringSettings"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_DistanceConstraint_GetLimitsSpringSettings(JPH_DistanceConstraint* constraint, JPH_SpringSettings* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DistanceConstraint_SetLimitsSpringSettings"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_DistanceConstraint_SetLimitsSpringSettings(JPH_DistanceConstraint* constraint, JPH_SpringSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DistanceConstraint_GetTotalLambdaPosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_DistanceConstraint_GetTotalLambdaPosition([NativeTypeName("const JPH_DistanceConstraint *")] JPH_DistanceConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PointConstraintSettings_Init"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_PointConstraintSettings_Init(JPH_PointConstraintSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PointConstraint_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_PointConstraint* JPH_PointConstraint_Create([NativeTypeName("const JPH_PointConstraintSettings *")] JPH_PointConstraintSettings* settings, JPH_Body* body1, JPH_Body* body2);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PointConstraint_GetSettings"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_PointConstraint_GetSettings([NativeTypeName("const JPH_PointConstraint *")] JPH_PointConstraint* constraint, JPH_PointConstraintSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PointConstraint_SetPoint1"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_PointConstraint_SetPoint1(JPH_PointConstraint* constraint, JPH_ConstraintSpace space, [NativeTypeName("JPH_RVec3 *")] JPH_Vec3* value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PointConstraint_SetPoint2"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_PointConstraint_SetPoint2(JPH_PointConstraint* constraint, JPH_ConstraintSpace space, [NativeTypeName("JPH_RVec3 *")] JPH_Vec3* value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PointConstraint_GetLocalSpacePoint1"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_PointConstraint_GetLocalSpacePoint1([NativeTypeName("const JPH_PointConstraint *")] JPH_PointConstraint* constraint, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PointConstraint_GetLocalSpacePoint2"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_PointConstraint_GetLocalSpacePoint2([NativeTypeName("const JPH_PointConstraint *")] JPH_PointConstraint* constraint, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PointConstraint_GetTotalLambdaPosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_PointConstraint_GetTotalLambdaPosition([NativeTypeName("const JPH_PointConstraint *")] JPH_PointConstraint* constraint, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HingeConstraintSettings_Init"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_HingeConstraintSettings_Init(JPH_HingeConstraintSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HingeConstraint_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_HingeConstraint* JPH_HingeConstraint_Create([NativeTypeName("const JPH_HingeConstraintSettings *")] JPH_HingeConstraintSettings* settings, JPH_Body* body1, JPH_Body* body2);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HingeConstraint_GetSettings"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_HingeConstraint_GetSettings(JPH_HingeConstraint* constraint, JPH_HingeConstraintSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HingeConstraint_GetLocalSpacePoint1"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_HingeConstraint_GetLocalSpacePoint1([NativeTypeName("const JPH_HingeConstraint *")] JPH_HingeConstraint* constraint, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HingeConstraint_GetLocalSpacePoint2"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_HingeConstraint_GetLocalSpacePoint2([NativeTypeName("const JPH_HingeConstraint *")] JPH_HingeConstraint* constraint, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HingeConstraint_GetLocalSpaceHingeAxis1"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_HingeConstraint_GetLocalSpaceHingeAxis1([NativeTypeName("const JPH_HingeConstraint *")] JPH_HingeConstraint* constraint, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HingeConstraint_GetLocalSpaceHingeAxis2"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_HingeConstraint_GetLocalSpaceHingeAxis2([NativeTypeName("const JPH_HingeConstraint *")] JPH_HingeConstraint* constraint, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HingeConstraint_GetLocalSpaceNormalAxis1"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_HingeConstraint_GetLocalSpaceNormalAxis1([NativeTypeName("const JPH_HingeConstraint *")] JPH_HingeConstraint* constraint, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HingeConstraint_GetLocalSpaceNormalAxis2"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_HingeConstraint_GetLocalSpaceNormalAxis2([NativeTypeName("const JPH_HingeConstraint *")] JPH_HingeConstraint* constraint, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HingeConstraint_GetCurrentAngle"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_HingeConstraint_GetCurrentAngle(JPH_HingeConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HingeConstraint_SetMaxFrictionTorque"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_HingeConstraint_SetMaxFrictionTorque(JPH_HingeConstraint* constraint, float frictionTorque);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HingeConstraint_GetMaxFrictionTorque"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_HingeConstraint_GetMaxFrictionTorque(JPH_HingeConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HingeConstraint_SetMotorSettings"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_HingeConstraint_SetMotorSettings(JPH_HingeConstraint* constraint, JPH_MotorSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HingeConstraint_GetMotorSettings"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_HingeConstraint_GetMotorSettings(JPH_HingeConstraint* constraint, JPH_MotorSettings* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HingeConstraint_SetMotorState"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_HingeConstraint_SetMotorState(JPH_HingeConstraint* constraint, JPH_MotorState state);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HingeConstraint_GetMotorState"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_MotorState JPH_HingeConstraint_GetMotorState(JPH_HingeConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HingeConstraint_SetTargetAngularVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_HingeConstraint_SetTargetAngularVelocity(JPH_HingeConstraint* constraint, float angularVelocity);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HingeConstraint_GetTargetAngularVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_HingeConstraint_GetTargetAngularVelocity(JPH_HingeConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HingeConstraint_SetTargetAngle"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_HingeConstraint_SetTargetAngle(JPH_HingeConstraint* constraint, float angle);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HingeConstraint_GetTargetAngle"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_HingeConstraint_GetTargetAngle(JPH_HingeConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HingeConstraint_SetLimits"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_HingeConstraint_SetLimits(JPH_HingeConstraint* constraint, float inLimitsMin, float inLimitsMax);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HingeConstraint_GetLimitsMin"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_HingeConstraint_GetLimitsMin(JPH_HingeConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HingeConstraint_GetLimitsMax"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_HingeConstraint_GetLimitsMax(JPH_HingeConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HingeConstraint_HasLimits"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_HingeConstraint_HasLimits(JPH_HingeConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HingeConstraint_GetLimitsSpringSettings"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_HingeConstraint_GetLimitsSpringSettings(JPH_HingeConstraint* constraint, JPH_SpringSettings* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HingeConstraint_SetLimitsSpringSettings"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_HingeConstraint_SetLimitsSpringSettings(JPH_HingeConstraint* constraint, JPH_SpringSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HingeConstraint_GetTotalLambdaPosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_HingeConstraint_GetTotalLambdaPosition([NativeTypeName("const JPH_HingeConstraint *")] JPH_HingeConstraint* constraint, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HingeConstraint_GetTotalLambdaRotation"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_HingeConstraint_GetTotalLambdaRotation([NativeTypeName("const JPH_HingeConstraint *")] JPH_HingeConstraint* constraint, [NativeTypeName("float[2]")] float* rotation);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HingeConstraint_GetTotalLambdaRotationLimits"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_HingeConstraint_GetTotalLambdaRotationLimits([NativeTypeName("const JPH_HingeConstraint *")] JPH_HingeConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_HingeConstraint_GetTotalLambdaMotor"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_HingeConstraint_GetTotalLambdaMotor([NativeTypeName("const JPH_HingeConstraint *")] JPH_HingeConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SliderConstraintSettings_Init"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SliderConstraintSettings_Init(JPH_SliderConstraintSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SliderConstraintSettings_SetSliderAxis"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SliderConstraintSettings_SetSliderAxis(JPH_SliderConstraintSettings* settings, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* axis);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SliderConstraint_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_SliderConstraint* JPH_SliderConstraint_Create([NativeTypeName("const JPH_SliderConstraintSettings *")] JPH_SliderConstraintSettings* settings, JPH_Body* body1, JPH_Body* body2);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SliderConstraint_GetSettings"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SliderConstraint_GetSettings(JPH_SliderConstraint* constraint, JPH_SliderConstraintSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SliderConstraint_GetCurrentPosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_SliderConstraint_GetCurrentPosition(JPH_SliderConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SliderConstraint_SetMaxFrictionForce"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SliderConstraint_SetMaxFrictionForce(JPH_SliderConstraint* constraint, float frictionForce);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SliderConstraint_GetMaxFrictionForce"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_SliderConstraint_GetMaxFrictionForce(JPH_SliderConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SliderConstraint_SetMotorSettings"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SliderConstraint_SetMotorSettings(JPH_SliderConstraint* constraint, JPH_MotorSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SliderConstraint_GetMotorSettings"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SliderConstraint_GetMotorSettings([NativeTypeName("const JPH_SliderConstraint *")] JPH_SliderConstraint* constraint, JPH_MotorSettings* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SliderConstraint_SetMotorState"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SliderConstraint_SetMotorState(JPH_SliderConstraint* constraint, JPH_MotorState state);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SliderConstraint_GetMotorState"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_MotorState JPH_SliderConstraint_GetMotorState(JPH_SliderConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SliderConstraint_SetTargetVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SliderConstraint_SetTargetVelocity(JPH_SliderConstraint* constraint, float velocity);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SliderConstraint_GetTargetVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_SliderConstraint_GetTargetVelocity(JPH_SliderConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SliderConstraint_SetTargetPosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SliderConstraint_SetTargetPosition(JPH_SliderConstraint* constraint, float position);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SliderConstraint_GetTargetPosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_SliderConstraint_GetTargetPosition(JPH_SliderConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SliderConstraint_SetLimits"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SliderConstraint_SetLimits(JPH_SliderConstraint* constraint, float inLimitsMin, float inLimitsMax);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SliderConstraint_GetLimitsMin"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_SliderConstraint_GetLimitsMin(JPH_SliderConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SliderConstraint_GetLimitsMax"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_SliderConstraint_GetLimitsMax(JPH_SliderConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SliderConstraint_HasLimits"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SliderConstraint_HasLimits(JPH_SliderConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SliderConstraint_GetLimitsSpringSettings"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SliderConstraint_GetLimitsSpringSettings(JPH_SliderConstraint* constraint, JPH_SpringSettings* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SliderConstraint_SetLimitsSpringSettings"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SliderConstraint_SetLimitsSpringSettings(JPH_SliderConstraint* constraint, JPH_SpringSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SliderConstraint_GetTotalLambdaPosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SliderConstraint_GetTotalLambdaPosition([NativeTypeName("const JPH_SliderConstraint *")] JPH_SliderConstraint* constraint, [NativeTypeName("float[2]")] float* position);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SliderConstraint_GetTotalLambdaPositionLimits"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_SliderConstraint_GetTotalLambdaPositionLimits([NativeTypeName("const JPH_SliderConstraint *")] JPH_SliderConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SliderConstraint_GetTotalLambdaRotation"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SliderConstraint_GetTotalLambdaRotation([NativeTypeName("const JPH_SliderConstraint *")] JPH_SliderConstraint* constraint, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SliderConstraint_GetTotalLambdaMotor"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_SliderConstraint_GetTotalLambdaMotor([NativeTypeName("const JPH_SliderConstraint *")] JPH_SliderConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ConeConstraintSettings_Init"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_ConeConstraintSettings_Init(JPH_ConeConstraintSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ConeConstraint_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_ConeConstraint* JPH_ConeConstraint_Create([NativeTypeName("const JPH_ConeConstraintSettings *")] JPH_ConeConstraintSettings* settings, JPH_Body* body1, JPH_Body* body2);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ConeConstraint_GetSettings"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_ConeConstraint_GetSettings(JPH_ConeConstraint* constraint, JPH_ConeConstraintSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ConeConstraint_SetHalfConeAngle"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_ConeConstraint_SetHalfConeAngle(JPH_ConeConstraint* constraint, float halfConeAngle);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ConeConstraint_GetCosHalfConeAngle"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_ConeConstraint_GetCosHalfConeAngle([NativeTypeName("const JPH_ConeConstraint *")] JPH_ConeConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ConeConstraint_GetTotalLambdaPosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_ConeConstraint_GetTotalLambdaPosition([NativeTypeName("const JPH_ConeConstraint *")] JPH_ConeConstraint* constraint, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ConeConstraint_GetTotalLambdaRotation"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_ConeConstraint_GetTotalLambdaRotation([NativeTypeName("const JPH_ConeConstraint *")] JPH_ConeConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SwingTwistConstraintSettings_Init"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SwingTwistConstraintSettings_Init(JPH_SwingTwistConstraintSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SwingTwistConstraint_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_SwingTwistConstraint* JPH_SwingTwistConstraint_Create([NativeTypeName("const JPH_SwingTwistConstraintSettings *")] JPH_SwingTwistConstraintSettings* settings, JPH_Body* body1, JPH_Body* body2);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SwingTwistConstraint_GetSettings"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SwingTwistConstraint_GetSettings(JPH_SwingTwistConstraint* constraint, JPH_SwingTwistConstraintSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SwingTwistConstraint_GetNormalHalfConeAngle"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_SwingTwistConstraint_GetNormalHalfConeAngle(JPH_SwingTwistConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SwingTwistConstraint_GetTotalLambdaPosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SwingTwistConstraint_GetTotalLambdaPosition([NativeTypeName("const JPH_SwingTwistConstraint *")] JPH_SwingTwistConstraint* constraint, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SwingTwistConstraint_GetTotalLambdaTwist"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_SwingTwistConstraint_GetTotalLambdaTwist([NativeTypeName("const JPH_SwingTwistConstraint *")] JPH_SwingTwistConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SwingTwistConstraint_GetTotalLambdaSwingY"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_SwingTwistConstraint_GetTotalLambdaSwingY([NativeTypeName("const JPH_SwingTwistConstraint *")] JPH_SwingTwistConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SwingTwistConstraint_GetTotalLambdaSwingZ"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_SwingTwistConstraint_GetTotalLambdaSwingZ([NativeTypeName("const JPH_SwingTwistConstraint *")] JPH_SwingTwistConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SwingTwistConstraint_GetTotalLambdaMotor"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SwingTwistConstraint_GetTotalLambdaMotor([NativeTypeName("const JPH_SwingTwistConstraint *")] JPH_SwingTwistConstraint* constraint, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SixDOFConstraintSettings_Init"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SixDOFConstraintSettings_Init(JPH_SixDOFConstraintSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SixDOFConstraintSettings_MakeFreeAxis"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SixDOFConstraintSettings_MakeFreeAxis(JPH_SixDOFConstraintSettings* settings, JPH_SixDOFConstraintAxis axis);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SixDOFConstraintSettings_IsFreeAxis"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SixDOFConstraintSettings_IsFreeAxis([NativeTypeName("const JPH_SixDOFConstraintSettings *")] JPH_SixDOFConstraintSettings* settings, JPH_SixDOFConstraintAxis axis);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SixDOFConstraintSettings_MakeFixedAxis"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SixDOFConstraintSettings_MakeFixedAxis(JPH_SixDOFConstraintSettings* settings, JPH_SixDOFConstraintAxis axis);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SixDOFConstraintSettings_IsFixedAxis"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SixDOFConstraintSettings_IsFixedAxis([NativeTypeName("const JPH_SixDOFConstraintSettings *")] JPH_SixDOFConstraintSettings* settings, JPH_SixDOFConstraintAxis axis);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SixDOFConstraintSettings_SetLimitedAxis"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SixDOFConstraintSettings_SetLimitedAxis(JPH_SixDOFConstraintSettings* settings, JPH_SixDOFConstraintAxis axis, float min, float max);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SixDOFConstraint_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_SixDOFConstraint* JPH_SixDOFConstraint_Create([NativeTypeName("const JPH_SixDOFConstraintSettings *")] JPH_SixDOFConstraintSettings* settings, JPH_Body* body1, JPH_Body* body2);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SixDOFConstraint_GetSettings"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SixDOFConstraint_GetSettings(JPH_SixDOFConstraint* constraint, JPH_SixDOFConstraintSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SixDOFConstraint_GetLimitsMin"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_SixDOFConstraint_GetLimitsMin(JPH_SixDOFConstraint* constraint, JPH_SixDOFConstraintAxis axis);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SixDOFConstraint_GetLimitsMax"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_SixDOFConstraint_GetLimitsMax(JPH_SixDOFConstraint* constraint, JPH_SixDOFConstraintAxis axis);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SixDOFConstraint_GetTotalLambdaPosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SixDOFConstraint_GetTotalLambdaPosition([NativeTypeName("const JPH_SixDOFConstraint *")] JPH_SixDOFConstraint* constraint, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SixDOFConstraint_GetTotalLambdaRotation"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SixDOFConstraint_GetTotalLambdaRotation([NativeTypeName("const JPH_SixDOFConstraint *")] JPH_SixDOFConstraint* constraint, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SixDOFConstraint_GetTotalLambdaMotorTranslation"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SixDOFConstraint_GetTotalLambdaMotorTranslation([NativeTypeName("const JPH_SixDOFConstraint *")] JPH_SixDOFConstraint* constraint, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SixDOFConstraint_GetTotalLambdaMotorRotation"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SixDOFConstraint_GetTotalLambdaMotorRotation([NativeTypeName("const JPH_SixDOFConstraint *")] JPH_SixDOFConstraint* constraint, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SixDOFConstraint_GetTranslationLimitsMin"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SixDOFConstraint_GetTranslationLimitsMin([NativeTypeName("const JPH_SixDOFConstraint *")] JPH_SixDOFConstraint* constraint, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SixDOFConstraint_GetTranslationLimitsMax"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SixDOFConstraint_GetTranslationLimitsMax([NativeTypeName("const JPH_SixDOFConstraint *")] JPH_SixDOFConstraint* constraint, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SixDOFConstraint_GetRotationLimitsMin"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SixDOFConstraint_GetRotationLimitsMin([NativeTypeName("const JPH_SixDOFConstraint *")] JPH_SixDOFConstraint* constraint, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SixDOFConstraint_GetRotationLimitsMax"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SixDOFConstraint_GetRotationLimitsMax([NativeTypeName("const JPH_SixDOFConstraint *")] JPH_SixDOFConstraint* constraint, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SixDOFConstraint_IsFixedAxis"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SixDOFConstraint_IsFixedAxis([NativeTypeName("const JPH_SixDOFConstraint *")] JPH_SixDOFConstraint* constraint, JPH_SixDOFConstraintAxis axis);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SixDOFConstraint_IsFreeAxis"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SixDOFConstraint_IsFreeAxis([NativeTypeName("const JPH_SixDOFConstraint *")] JPH_SixDOFConstraint* constraint, JPH_SixDOFConstraintAxis axis);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SixDOFConstraint_GetLimitsSpringSettings"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SixDOFConstraint_GetLimitsSpringSettings(JPH_SixDOFConstraint* constraint, JPH_SpringSettings* result, JPH_SixDOFConstraintAxis axis);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SixDOFConstraint_SetLimitsSpringSettings"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SixDOFConstraint_SetLimitsSpringSettings(JPH_SixDOFConstraint* constraint, JPH_SpringSettings* settings, JPH_SixDOFConstraintAxis axis);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SixDOFConstraint_SetMaxFriction"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SixDOFConstraint_SetMaxFriction(JPH_SixDOFConstraint* constraint, JPH_SixDOFConstraintAxis axis, float inFriction);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SixDOFConstraint_GetMaxFriction"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_SixDOFConstraint_GetMaxFriction(JPH_SixDOFConstraint* constraint, JPH_SixDOFConstraintAxis axis);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SixDOFConstraint_GetRotationInConstraintSpace"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SixDOFConstraint_GetRotationInConstraintSpace(JPH_SixDOFConstraint* constraint, JPH_Quat* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SixDOFConstraint_GetMotorSettings"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SixDOFConstraint_GetMotorSettings(JPH_SixDOFConstraint* constraint, JPH_SixDOFConstraintAxis axis, JPH_MotorSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SixDOFConstraint_SetMotorState"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SixDOFConstraint_SetMotorState(JPH_SixDOFConstraint* constraint, JPH_SixDOFConstraintAxis axis, JPH_MotorState state);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SixDOFConstraint_GetMotorState"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_MotorState JPH_SixDOFConstraint_GetMotorState(JPH_SixDOFConstraint* constraint, JPH_SixDOFConstraintAxis axis);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SixDOFConstraint_SetTargetVelocityCS"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SixDOFConstraint_SetTargetVelocityCS(JPH_SixDOFConstraint* constraint, JPH_Vec3* inVelocity);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SixDOFConstraint_GetTargetVelocityCS"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SixDOFConstraint_GetTargetVelocityCS(JPH_SixDOFConstraint* constraint, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SixDOFConstraint_SetTargetAngularVelocityCS"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SixDOFConstraint_SetTargetAngularVelocityCS(JPH_SixDOFConstraint* constraint, JPH_Vec3* inAngularVelocity);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SixDOFConstraint_GetTargetAngularVelocityCS"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SixDOFConstraint_GetTargetAngularVelocityCS(JPH_SixDOFConstraint* constraint, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SixDOFConstraint_SetTargetPositionCS"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SixDOFConstraint_SetTargetPositionCS(JPH_SixDOFConstraint* constraint, JPH_Vec3* inPosition);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SixDOFConstraint_GetTargetPositionCS"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SixDOFConstraint_GetTargetPositionCS(JPH_SixDOFConstraint* constraint, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SixDOFConstraint_SetTargetOrientationCS"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SixDOFConstraint_SetTargetOrientationCS(JPH_SixDOFConstraint* constraint, JPH_Quat* inOrientation);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SixDOFConstraint_GetTargetOrientationCS"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SixDOFConstraint_GetTargetOrientationCS(JPH_SixDOFConstraint* constraint, JPH_Quat* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SixDOFConstraint_SetTargetOrientationBS"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SixDOFConstraint_SetTargetOrientationBS(JPH_SixDOFConstraint* constraint, JPH_Quat* inOrientation);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_GearConstraintSettings_Init"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_GearConstraintSettings_Init(JPH_GearConstraintSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_GearConstraint_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_GearConstraint* JPH_GearConstraint_Create([NativeTypeName("const JPH_GearConstraintSettings *")] JPH_GearConstraintSettings* settings, JPH_Body* body1, JPH_Body* body2);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_GearConstraint_GetSettings"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_GearConstraint_GetSettings(JPH_GearConstraint* constraint, JPH_GearConstraintSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_GearConstraint_SetConstraints"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_GearConstraint_SetConstraints(JPH_GearConstraint* constraint, [NativeTypeName("const JPH_Constraint *")] JPH_Constraint* gear1, [NativeTypeName("const JPH_Constraint *")] JPH_Constraint* gear2);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_GearConstraint_GetTotalLambda"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_GearConstraint_GetTotalLambda([NativeTypeName("const JPH_GearConstraint *")] JPH_GearConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_DestroyBody"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_DestroyBody(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyID);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_CreateAndAddBody"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("JPH_BodyID")]
    public static extern uint JPH_BodyInterface_CreateAndAddBody(JPH_BodyInterface* bodyInterface, [NativeTypeName("const JPH_BodyCreationSettings *")] JPH_BodyCreationSettings* settings, JPH_Activation activationMode);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_CreateBody"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_Body* JPH_BodyInterface_CreateBody(JPH_BodyInterface* bodyInterface, [NativeTypeName("const JPH_BodyCreationSettings *")] JPH_BodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_CreateBodyWithID"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_Body* JPH_BodyInterface_CreateBodyWithID(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyID, [NativeTypeName("const JPH_BodyCreationSettings *")] JPH_BodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_CreateBodyWithoutID"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_Body* JPH_BodyInterface_CreateBodyWithoutID(JPH_BodyInterface* bodyInterface, [NativeTypeName("const JPH_BodyCreationSettings *")] JPH_BodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_DestroyBodyWithoutID"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_DestroyBodyWithoutID(JPH_BodyInterface* bodyInterface, JPH_Body* body);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_AssignBodyID"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_BodyInterface_AssignBodyID(JPH_BodyInterface* bodyInterface, JPH_Body* body);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_AssignBodyID2"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_BodyInterface_AssignBodyID2(JPH_BodyInterface* bodyInterface, JPH_Body* body, [NativeTypeName("JPH_BodyID")] uint bodyID);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_UnassignBodyID"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_Body* JPH_BodyInterface_UnassignBodyID(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyID);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_CreateSoftBody"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_Body* JPH_BodyInterface_CreateSoftBody(JPH_BodyInterface* bodyInterface, [NativeTypeName("const JPH_SoftBodyCreationSettings *")] JPH_SoftBodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_CreateSoftBodyWithID"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_Body* JPH_BodyInterface_CreateSoftBodyWithID(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyID, [NativeTypeName("const JPH_SoftBodyCreationSettings *")] JPH_SoftBodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_CreateSoftBodyWithoutID"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_Body* JPH_BodyInterface_CreateSoftBodyWithoutID(JPH_BodyInterface* bodyInterface, [NativeTypeName("const JPH_SoftBodyCreationSettings *")] JPH_SoftBodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_CreateAndAddSoftBody"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("JPH_BodyID")]
    public static extern uint JPH_BodyInterface_CreateAndAddSoftBody(JPH_BodyInterface* bodyInterface, [NativeTypeName("const JPH_SoftBodyCreationSettings *")] JPH_SoftBodyCreationSettings* settings, JPH_Activation activationMode);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_AddBody"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_AddBody(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyID, JPH_Activation activationMode);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_RemoveBody"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_RemoveBody(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyID);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_RemoveAndDestroyBody"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_RemoveAndDestroyBody(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyID);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_IsAdded"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_BodyInterface_IsAdded(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyID);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_GetBodyType"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_BodyType JPH_BodyInterface_GetBodyType(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyID);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_GetBodyPtr"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_Body *")]
    public static extern JPH_Body* JPH_PhysicsSystem_GetBodyPtr([NativeTypeName("const JPH_PhysicsSystem *")] JPH_PhysicsSystem* system, [NativeTypeName("JPH_BodyID")] uint bodyID);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_SetLinearVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_SetLinearVelocity(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyID, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* velocity);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_GetLinearVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_GetLinearVelocity(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyID, JPH_Vec3* velocity);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_GetCenterOfMassPosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_GetCenterOfMassPosition(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyID, [NativeTypeName("JPH_RVec3 *")] JPH_Vec3* position);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_GetMotionType"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_MotionType JPH_BodyInterface_GetMotionType(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyID);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_SetMotionType"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_SetMotionType(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyID, JPH_MotionType motionType, JPH_Activation activationMode);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_GetRestitution"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_BodyInterface_GetRestitution([NativeTypeName("const JPH_BodyInterface *")] JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyID);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_SetRestitution"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_SetRestitution(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyID, float restitution);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_GetFriction"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_BodyInterface_GetFriction([NativeTypeName("const JPH_BodyInterface *")] JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyID);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_SetFriction"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_SetFriction(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyID, float friction);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_SetPosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_SetPosition(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, [NativeTypeName("JPH_RVec3 *")] JPH_Vec3* position, JPH_Activation activationMode);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_GetPosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_GetPosition(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, [NativeTypeName("JPH_RVec3 *")] JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_SetRotation"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_SetRotation(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, JPH_Quat* rotation, JPH_Activation activationMode);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_GetRotation"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_GetRotation(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, JPH_Quat* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_SetPositionAndRotation"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_SetPositionAndRotation(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* position, [NativeTypeName("const JPH_Quat *")] JPH_Quat* rotation, JPH_Activation activationMode);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_SetPositionAndRotationWhenChanged"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_SetPositionAndRotationWhenChanged(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* position, [NativeTypeName("const JPH_Quat *")] JPH_Quat* rotation, JPH_Activation activationMode);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_GetPositionAndRotation"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_GetPositionAndRotation(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, [NativeTypeName("JPH_RVec3 *")] JPH_Vec3* position, JPH_Quat* rotation);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_SetPositionRotationAndVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_SetPositionRotationAndVelocity(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, [NativeTypeName("JPH_RVec3 *")] JPH_Vec3* position, JPH_Quat* rotation, JPH_Vec3* linearVelocity, JPH_Vec3* angularVelocity);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_GetCollisionGroup"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_GetCollisionGroup(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, JPH_CollisionGroup* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_SetCollisionGroup"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_SetCollisionGroup(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, [NativeTypeName("const JPH_CollisionGroup *")] JPH_CollisionGroup* group);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_GetShape"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_Shape *")]
    public static extern JPH_Shape* JPH_BodyInterface_GetShape(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_SetShape"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_SetShape(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, [NativeTypeName("const JPH_Shape *")] JPH_Shape* shape, [NativeTypeName("_Bool")] bool updateMassProperties, JPH_Activation activationMode);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_NotifyShapeChanged"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_NotifyShapeChanged(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, JPH_Vec3* previousCenterOfMass, [NativeTypeName("_Bool")] bool updateMassProperties, JPH_Activation activationMode);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_ActivateBody"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_ActivateBody(JPH_BodyInterface* bodyInterface, [NativeTypeName("const JPH_BodyID")] uint bodyId);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_ActivateBodies"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_ActivateBodies(JPH_BodyInterface* bodyInterface, [NativeTypeName("const JPH_BodyID *")] uint* bodyIDs, [NativeTypeName("uint32_t")] uint count);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_ActivateBodiesInAABox"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_ActivateBodiesInAABox(JPH_BodyInterface* bodyInterface, [NativeTypeName("const JPH_AABox *")] JPH_AABox* box, [NativeTypeName("const JPH_BroadPhaseLayerFilter *")] JPH_BroadPhaseLayerFilter* broadPhaseLayerFilter, [NativeTypeName("const JPH_ObjectLayerFilter *")] JPH_ObjectLayerFilter* objectLayerFilter);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_DeactivateBody"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_DeactivateBody(JPH_BodyInterface* bodyInterface, [NativeTypeName("const JPH_BodyID")] uint bodyId);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_DeactivateBodies"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_DeactivateBodies(JPH_BodyInterface* bodyInterface, [NativeTypeName("const JPH_BodyID *")] uint* bodyIDs, [NativeTypeName("uint32_t")] uint count);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_IsActive"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_BodyInterface_IsActive([NativeTypeName("const JPH_BodyInterface *")] JPH_BodyInterface* bodyInterface, [NativeTypeName("const JPH_BodyID")] uint bodyID);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_ResetSleepTimer"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_ResetSleepTimer(JPH_BodyInterface* bodyInterface, [NativeTypeName("const JPH_BodyID")] uint bodyID);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_GetObjectLayer"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("JPH_ObjectLayer")]
    public static extern uint JPH_BodyInterface_GetObjectLayer(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_SetObjectLayer"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_SetObjectLayer(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, [NativeTypeName("JPH_ObjectLayer")] uint layer);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_GetWorldTransform"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_GetWorldTransform(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, [NativeTypeName("JPH_RMat4 *")] JPH_Mat4* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_GetCenterOfMassTransform"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_GetCenterOfMassTransform(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, [NativeTypeName("JPH_RMat4 *")] JPH_Mat4* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_MoveKinematic"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_MoveKinematic(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, [NativeTypeName("JPH_RVec3 *")] JPH_Vec3* targetPosition, JPH_Quat* targetRotation, float deltaTime);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_ApplyBuoyancyImpulse"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_BodyInterface_ApplyBuoyancyImpulse(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* surfacePosition, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* surfaceNormal, float buoyancy, float linearDrag, float angularDrag, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* fluidVelocity, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* gravity, float deltaTime);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_SetLinearAndAngularVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_SetLinearAndAngularVelocity(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, JPH_Vec3* linearVelocity, JPH_Vec3* angularVelocity);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_GetLinearAndAngularVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_GetLinearAndAngularVelocity(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, JPH_Vec3* linearVelocity, JPH_Vec3* angularVelocity);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_AddLinearVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_AddLinearVelocity(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, JPH_Vec3* linearVelocity);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_AddLinearAndAngularVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_AddLinearAndAngularVelocity(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, JPH_Vec3* linearVelocity, JPH_Vec3* angularVelocity);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_SetAngularVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_SetAngularVelocity(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, JPH_Vec3* angularVelocity);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_GetAngularVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_GetAngularVelocity(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, JPH_Vec3* angularVelocity);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_GetPointVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_GetPointVelocity(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, [NativeTypeName("JPH_RVec3 *")] JPH_Vec3* point, JPH_Vec3* velocity);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_AddForce"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_AddForce(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, JPH_Vec3* force);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_AddForce2"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_AddForce2(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, JPH_Vec3* force, [NativeTypeName("JPH_RVec3 *")] JPH_Vec3* point);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_AddTorque"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_AddTorque(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, JPH_Vec3* torque);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_AddForceAndTorque"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_AddForceAndTorque(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, JPH_Vec3* force, JPH_Vec3* torque);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_AddImpulse"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_AddImpulse(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, JPH_Vec3* impulse);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_AddImpulse2"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_AddImpulse2(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, JPH_Vec3* impulse, [NativeTypeName("JPH_RVec3 *")] JPH_Vec3* point);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_AddAngularImpulse"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_AddAngularImpulse(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, JPH_Vec3* angularImpulse);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_SetMotionQuality"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_SetMotionQuality(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, JPH_MotionQuality quality);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_GetMotionQuality"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_MotionQuality JPH_BodyInterface_GetMotionQuality(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_GetInverseInertia"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_GetInverseInertia(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, JPH_Mat4* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_SetGravityFactor"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_SetGravityFactor(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_GetGravityFactor"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_BodyInterface_GetGravityFactor(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_SetUseManifoldReduction"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_SetUseManifoldReduction(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, [NativeTypeName("_Bool")] bool value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_GetUseManifoldReduction"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_BodyInterface_GetUseManifoldReduction(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_SetUserData"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_SetUserData(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, [NativeTypeName("uint64_t")] ulong inUserData);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_GetUserData"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint64_t")]
    public static extern ulong JPH_BodyInterface_GetUserData(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_SetIsSensor"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_SetIsSensor(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, [NativeTypeName("_Bool")] bool value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_IsSensor"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_BodyInterface_IsSensor(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_GetMaterial"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_PhysicsMaterial *")]
    public static extern JPH_PhysicsMaterial* JPH_BodyInterface_GetMaterial(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId, [NativeTypeName("JPH_SubShapeID")] uint subShapeID);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyInterface_InvalidateContactCache"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyInterface_InvalidateContactCache(JPH_BodyInterface* bodyInterface, [NativeTypeName("JPH_BodyID")] uint bodyId);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyLockInterface_LockRead"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyLockInterface_LockRead([NativeTypeName("const JPH_BodyLockInterface *")] JPH_BodyLockInterface* lockInterface, [NativeTypeName("JPH_BodyID")] uint bodyID, JPH_BodyLockRead* outLock);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyLockInterface_UnlockRead"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyLockInterface_UnlockRead([NativeTypeName("const JPH_BodyLockInterface *")] JPH_BodyLockInterface* lockInterface, JPH_BodyLockRead* ioLock);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyLockInterface_LockWrite"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyLockInterface_LockWrite([NativeTypeName("const JPH_BodyLockInterface *")] JPH_BodyLockInterface* lockInterface, [NativeTypeName("JPH_BodyID")] uint bodyID, JPH_BodyLockWrite* outLock);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyLockInterface_UnlockWrite"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyLockInterface_UnlockWrite([NativeTypeName("const JPH_BodyLockInterface *")] JPH_BodyLockInterface* lockInterface, JPH_BodyLockWrite* ioLock);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyLockInterface_LockMultiRead"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_BodyLockMultiRead* JPH_BodyLockInterface_LockMultiRead([NativeTypeName("const JPH_BodyLockInterface *")] JPH_BodyLockInterface* lockInterface, [NativeTypeName("const JPH_BodyID *")] uint* bodyIDs, [NativeTypeName("uint32_t")] uint count);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyLockMultiRead_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyLockMultiRead_Destroy(JPH_BodyLockMultiRead* ioLock);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyLockMultiRead_GetBody"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_Body *")]
    public static extern JPH_Body* JPH_BodyLockMultiRead_GetBody(JPH_BodyLockMultiRead* ioLock, [NativeTypeName("uint32_t")] uint bodyIndex);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyLockInterface_LockMultiWrite"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_BodyLockMultiWrite* JPH_BodyLockInterface_LockMultiWrite([NativeTypeName("const JPH_BodyLockInterface *")] JPH_BodyLockInterface* lockInterface, [NativeTypeName("const JPH_BodyID *")] uint* bodyIDs, [NativeTypeName("uint32_t")] uint count);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyLockMultiWrite_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyLockMultiWrite_Destroy(JPH_BodyLockMultiWrite* ioLock);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyLockMultiWrite_GetBody"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_Body* JPH_BodyLockMultiWrite_GetBody(JPH_BodyLockMultiWrite* ioLock, [NativeTypeName("uint32_t")] uint bodyIndex);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotionProperties_GetAllowedDOFs"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_AllowedDOFs JPH_MotionProperties_GetAllowedDOFs([NativeTypeName("const JPH_MotionProperties *")] JPH_MotionProperties* properties);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotionProperties_SetLinearDamping"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_MotionProperties_SetLinearDamping(JPH_MotionProperties* properties, float damping);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotionProperties_GetLinearDamping"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_MotionProperties_GetLinearDamping([NativeTypeName("const JPH_MotionProperties *")] JPH_MotionProperties* properties);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotionProperties_SetAngularDamping"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_MotionProperties_SetAngularDamping(JPH_MotionProperties* properties, float damping);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotionProperties_GetAngularDamping"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_MotionProperties_GetAngularDamping([NativeTypeName("const JPH_MotionProperties *")] JPH_MotionProperties* properties);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotionProperties_SetMassProperties"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_MotionProperties_SetMassProperties(JPH_MotionProperties* properties, JPH_AllowedDOFs allowedDOFs, [NativeTypeName("const JPH_MassProperties *")] JPH_MassProperties* massProperties);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotionProperties_GetInverseMassUnchecked"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_MotionProperties_GetInverseMassUnchecked(JPH_MotionProperties* properties);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotionProperties_SetInverseMass"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_MotionProperties_SetInverseMass(JPH_MotionProperties* properties, float inverseMass);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotionProperties_GetInverseInertiaDiagonal"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_MotionProperties_GetInverseInertiaDiagonal(JPH_MotionProperties* properties, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotionProperties_GetInertiaRotation"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_MotionProperties_GetInertiaRotation(JPH_MotionProperties* properties, JPH_Quat* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotionProperties_SetInverseInertia"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_MotionProperties_SetInverseInertia(JPH_MotionProperties* properties, JPH_Vec3* diagonal, JPH_Quat* rot);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotionProperties_ScaleToMass"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_MotionProperties_ScaleToMass(JPH_MotionProperties* properties, float mass);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_RayCast_GetPointOnRay"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_RayCast_GetPointOnRay([NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* origin, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* direction, float fraction, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_RRayCast_GetPointOnRay"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_RRayCast_GetPointOnRay([NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* origin, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* direction, float fraction, [NativeTypeName("JPH_RVec3 *")] JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MassProperties_DecomposePrincipalMomentsOfInertia"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_MassProperties_DecomposePrincipalMomentsOfInertia(JPH_MassProperties* properties, JPH_Mat4* rotation, JPH_Vec3* diagonal);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MassProperties_ScaleToMass"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_MassProperties_ScaleToMass(JPH_MassProperties* properties, float mass);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MassProperties_GetEquivalentSolidBoxSize"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_MassProperties_GetEquivalentSolidBoxSize(float mass, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* inertiaDiagonal, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CollideShapeSettings_Init"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CollideShapeSettings_Init(JPH_CollideShapeSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ShapeCastSettings_Init"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_ShapeCastSettings_Init(JPH_ShapeCastSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BroadPhaseQuery_CastRay"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_BroadPhaseQuery_CastRay([NativeTypeName("const JPH_BroadPhaseQuery *")] JPH_BroadPhaseQuery* query, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* origin, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* direction, [NativeTypeName("JPH_RayCastBodyCollectorCallback *")] delegate* unmanaged[Cdecl]<void*, JPH_BroadPhaseCastResult*, float> callback, void* userData, [NativeTypeName("const JPH_BroadPhaseLayerFilter *")] JPH_BroadPhaseLayerFilter* broadPhaseLayerFilter, [NativeTypeName("const JPH_ObjectLayerFilter *")] JPH_ObjectLayerFilter* objectLayerFilter);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BroadPhaseQuery_CastRay2"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_BroadPhaseQuery_CastRay2([NativeTypeName("const JPH_BroadPhaseQuery *")] JPH_BroadPhaseQuery* query, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* origin, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* direction, JPH_CollisionCollectorType collectorType, [NativeTypeName("JPH_RayCastBodyResultCallback *")] delegate* unmanaged[Cdecl]<void*, JPH_BroadPhaseCastResult*, void> callback, void* userData, [NativeTypeName("const JPH_BroadPhaseLayerFilter *")] JPH_BroadPhaseLayerFilter* broadPhaseLayerFilter, [NativeTypeName("const JPH_ObjectLayerFilter *")] JPH_ObjectLayerFilter* objectLayerFilter);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BroadPhaseQuery_CollideAABox"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_BroadPhaseQuery_CollideAABox([NativeTypeName("const JPH_BroadPhaseQuery *")] JPH_BroadPhaseQuery* query, [NativeTypeName("const JPH_AABox *")] JPH_AABox* box, [NativeTypeName("JPH_CollideShapeBodyCollectorCallback *")] delegate* unmanaged[Cdecl]<void*, uint, float> callback, void* userData, [NativeTypeName("const JPH_BroadPhaseLayerFilter *")] JPH_BroadPhaseLayerFilter* broadPhaseLayerFilter, [NativeTypeName("const JPH_ObjectLayerFilter *")] JPH_ObjectLayerFilter* objectLayerFilter);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BroadPhaseQuery_CollideSphere"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_BroadPhaseQuery_CollideSphere([NativeTypeName("const JPH_BroadPhaseQuery *")] JPH_BroadPhaseQuery* query, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* center, float radius, [NativeTypeName("JPH_CollideShapeBodyCollectorCallback *")] delegate* unmanaged[Cdecl]<void*, uint, float> callback, void* userData, [NativeTypeName("const JPH_BroadPhaseLayerFilter *")] JPH_BroadPhaseLayerFilter* broadPhaseLayerFilter, [NativeTypeName("const JPH_ObjectLayerFilter *")] JPH_ObjectLayerFilter* objectLayerFilter);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BroadPhaseQuery_CollidePoint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_BroadPhaseQuery_CollidePoint([NativeTypeName("const JPH_BroadPhaseQuery *")] JPH_BroadPhaseQuery* query, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* point, [NativeTypeName("JPH_CollideShapeBodyCollectorCallback *")] delegate* unmanaged[Cdecl]<void*, uint, float> callback, void* userData, [NativeTypeName("const JPH_BroadPhaseLayerFilter *")] JPH_BroadPhaseLayerFilter* broadPhaseLayerFilter, [NativeTypeName("const JPH_ObjectLayerFilter *")] JPH_ObjectLayerFilter* objectLayerFilter);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_NarrowPhaseQuery_CastRay"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_NarrowPhaseQuery_CastRay([NativeTypeName("const JPH_NarrowPhaseQuery *")] JPH_NarrowPhaseQuery* query, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* origin, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* direction, JPH_RayCastResult* hit, [NativeTypeName("const JPH_BroadPhaseLayerFilter *")] JPH_BroadPhaseLayerFilter* broadPhaseLayerFilter, [NativeTypeName("const JPH_ObjectLayerFilter *")] JPH_ObjectLayerFilter* objectLayerFilter, [NativeTypeName("const JPH_BodyFilter *")] JPH_BodyFilter* bodyFilter);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_NarrowPhaseQuery_CastRay2"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_NarrowPhaseQuery_CastRay2([NativeTypeName("const JPH_NarrowPhaseQuery *")] JPH_NarrowPhaseQuery* query, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* origin, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* direction, [NativeTypeName("const JPH_RayCastSettings *")] JPH_RayCastSettings* rayCastSettings, [NativeTypeName("JPH_CastRayCollectorCallback *")] delegate* unmanaged[Cdecl]<void*, JPH_RayCastResult*, float> callback, void* userData, [NativeTypeName("const JPH_BroadPhaseLayerFilter *")] JPH_BroadPhaseLayerFilter* broadPhaseLayerFilter, [NativeTypeName("const JPH_ObjectLayerFilter *")] JPH_ObjectLayerFilter* objectLayerFilter, [NativeTypeName("const JPH_BodyFilter *")] JPH_BodyFilter* bodyFilter, [NativeTypeName("const JPH_ShapeFilter *")] JPH_ShapeFilter* shapeFilter);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_NarrowPhaseQuery_CastRay3"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_NarrowPhaseQuery_CastRay3([NativeTypeName("const JPH_NarrowPhaseQuery *")] JPH_NarrowPhaseQuery* query, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* origin, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* direction, [NativeTypeName("const JPH_RayCastSettings *")] JPH_RayCastSettings* rayCastSettings, JPH_CollisionCollectorType collectorType, [NativeTypeName("JPH_CastRayResultCallback *")] delegate* unmanaged[Cdecl]<void*, JPH_RayCastResult*, void> callback, void* userData, [NativeTypeName("const JPH_BroadPhaseLayerFilter *")] JPH_BroadPhaseLayerFilter* broadPhaseLayerFilter, [NativeTypeName("const JPH_ObjectLayerFilter *")] JPH_ObjectLayerFilter* objectLayerFilter, [NativeTypeName("const JPH_BodyFilter *")] JPH_BodyFilter* bodyFilter, [NativeTypeName("const JPH_ShapeFilter *")] JPH_ShapeFilter* shapeFilter);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_NarrowPhaseQuery_CollidePoint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_NarrowPhaseQuery_CollidePoint([NativeTypeName("const JPH_NarrowPhaseQuery *")] JPH_NarrowPhaseQuery* query, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* point, [NativeTypeName("JPH_CollidePointCollectorCallback *")] delegate* unmanaged[Cdecl]<void*, JPH_CollidePointResult*, float> callback, void* userData, [NativeTypeName("const JPH_BroadPhaseLayerFilter *")] JPH_BroadPhaseLayerFilter* broadPhaseLayerFilter, [NativeTypeName("const JPH_ObjectLayerFilter *")] JPH_ObjectLayerFilter* objectLayerFilter, [NativeTypeName("const JPH_BodyFilter *")] JPH_BodyFilter* bodyFilter, [NativeTypeName("const JPH_ShapeFilter *")] JPH_ShapeFilter* shapeFilter);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_NarrowPhaseQuery_CollidePoint2"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_NarrowPhaseQuery_CollidePoint2([NativeTypeName("const JPH_NarrowPhaseQuery *")] JPH_NarrowPhaseQuery* query, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* point, JPH_CollisionCollectorType collectorType, [NativeTypeName("JPH_CollidePointResultCallback *")] delegate* unmanaged[Cdecl]<void*, JPH_CollidePointResult*, void> callback, void* userData, [NativeTypeName("const JPH_BroadPhaseLayerFilter *")] JPH_BroadPhaseLayerFilter* broadPhaseLayerFilter, [NativeTypeName("const JPH_ObjectLayerFilter *")] JPH_ObjectLayerFilter* objectLayerFilter, [NativeTypeName("const JPH_BodyFilter *")] JPH_BodyFilter* bodyFilter, [NativeTypeName("const JPH_ShapeFilter *")] JPH_ShapeFilter* shapeFilter);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_NarrowPhaseQuery_CollideShape"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_NarrowPhaseQuery_CollideShape([NativeTypeName("const JPH_NarrowPhaseQuery *")] JPH_NarrowPhaseQuery* query, [NativeTypeName("const JPH_Shape *")] JPH_Shape* shape, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* scale, [NativeTypeName("const JPH_RMat4 *")] JPH_Mat4* centerOfMassTransform, [NativeTypeName("const JPH_CollideShapeSettings *")] JPH_CollideShapeSettings* settings, [NativeTypeName("JPH_RVec3 *")] JPH_Vec3* baseOffset, [NativeTypeName("JPH_CollideShapeCollectorCallback *")] delegate* unmanaged[Cdecl]<void*, JPH_CollideShapeResult*, float> callback, void* userData, [NativeTypeName("const JPH_BroadPhaseLayerFilter *")] JPH_BroadPhaseLayerFilter* broadPhaseLayerFilter, [NativeTypeName("const JPH_ObjectLayerFilter *")] JPH_ObjectLayerFilter* objectLayerFilter, [NativeTypeName("const JPH_BodyFilter *")] JPH_BodyFilter* bodyFilter, [NativeTypeName("const JPH_ShapeFilter *")] JPH_ShapeFilter* shapeFilter);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_NarrowPhaseQuery_CollideShape2"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_NarrowPhaseQuery_CollideShape2([NativeTypeName("const JPH_NarrowPhaseQuery *")] JPH_NarrowPhaseQuery* query, [NativeTypeName("const JPH_Shape *")] JPH_Shape* shape, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* scale, [NativeTypeName("const JPH_RMat4 *")] JPH_Mat4* centerOfMassTransform, [NativeTypeName("const JPH_CollideShapeSettings *")] JPH_CollideShapeSettings* settings, [NativeTypeName("JPH_RVec3 *")] JPH_Vec3* baseOffset, JPH_CollisionCollectorType collectorType, [NativeTypeName("JPH_CollideShapeResultCallback *")] delegate* unmanaged[Cdecl]<void*, JPH_CollideShapeResult*, void> callback, void* userData, [NativeTypeName("const JPH_BroadPhaseLayerFilter *")] JPH_BroadPhaseLayerFilter* broadPhaseLayerFilter, [NativeTypeName("const JPH_ObjectLayerFilter *")] JPH_ObjectLayerFilter* objectLayerFilter, [NativeTypeName("const JPH_BodyFilter *")] JPH_BodyFilter* bodyFilter, [NativeTypeName("const JPH_ShapeFilter *")] JPH_ShapeFilter* shapeFilter);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_NarrowPhaseQuery_CastShape"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_NarrowPhaseQuery_CastShape([NativeTypeName("const JPH_NarrowPhaseQuery *")] JPH_NarrowPhaseQuery* query, [NativeTypeName("const JPH_Shape *")] JPH_Shape* shape, [NativeTypeName("const JPH_RMat4 *")] JPH_Mat4* worldTransform, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* direction, [NativeTypeName("const JPH_ShapeCastSettings *")] JPH_ShapeCastSettings* settings, [NativeTypeName("JPH_RVec3 *")] JPH_Vec3* baseOffset, [NativeTypeName("JPH_CastShapeCollectorCallback *")] delegate* unmanaged[Cdecl]<void*, JPH_ShapeCastResult*, float> callback, void* userData, [NativeTypeName("const JPH_BroadPhaseLayerFilter *")] JPH_BroadPhaseLayerFilter* broadPhaseLayerFilter, [NativeTypeName("const JPH_ObjectLayerFilter *")] JPH_ObjectLayerFilter* objectLayerFilter, [NativeTypeName("const JPH_BodyFilter *")] JPH_BodyFilter* bodyFilter, [NativeTypeName("const JPH_ShapeFilter *")] JPH_ShapeFilter* shapeFilter);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_NarrowPhaseQuery_CastShape2"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_NarrowPhaseQuery_CastShape2([NativeTypeName("const JPH_NarrowPhaseQuery *")] JPH_NarrowPhaseQuery* query, [NativeTypeName("const JPH_Shape *")] JPH_Shape* shape, [NativeTypeName("const JPH_RMat4 *")] JPH_Mat4* worldTransform, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* direction, [NativeTypeName("const JPH_ShapeCastSettings *")] JPH_ShapeCastSettings* settings, [NativeTypeName("JPH_RVec3 *")] JPH_Vec3* baseOffset, JPH_CollisionCollectorType collectorType, [NativeTypeName("JPH_CastShapeResultCallback *")] delegate* unmanaged[Cdecl]<void*, JPH_ShapeCastResult*, void> callback, void* userData, [NativeTypeName("const JPH_BroadPhaseLayerFilter *")] JPH_BroadPhaseLayerFilter* broadPhaseLayerFilter, [NativeTypeName("const JPH_ObjectLayerFilter *")] JPH_ObjectLayerFilter* objectLayerFilter, [NativeTypeName("const JPH_BodyFilter *")] JPH_BodyFilter* bodyFilter, [NativeTypeName("const JPH_ShapeFilter *")] JPH_ShapeFilter* shapeFilter);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetID"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("JPH_BodyID")]
    public static extern uint JPH_Body_GetID([NativeTypeName("const JPH_Body *")] JPH_Body* body);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetBodyType"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_BodyType JPH_Body_GetBodyType([NativeTypeName("const JPH_Body *")] JPH_Body* body);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_IsRigidBody"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_Body_IsRigidBody([NativeTypeName("const JPH_Body *")] JPH_Body* body);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_IsSoftBody"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_Body_IsSoftBody([NativeTypeName("const JPH_Body *")] JPH_Body* body);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_IsActive"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_Body_IsActive([NativeTypeName("const JPH_Body *")] JPH_Body* body);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_IsStatic"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_Body_IsStatic([NativeTypeName("const JPH_Body *")] JPH_Body* body);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_IsKinematic"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_Body_IsKinematic([NativeTypeName("const JPH_Body *")] JPH_Body* body);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_IsDynamic"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_Body_IsDynamic([NativeTypeName("const JPH_Body *")] JPH_Body* body);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_CanBeKinematicOrDynamic"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_Body_CanBeKinematicOrDynamic([NativeTypeName("const JPH_Body *")] JPH_Body* body);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_SetIsSensor"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_SetIsSensor(JPH_Body* body, [NativeTypeName("_Bool")] bool value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_IsSensor"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_Body_IsSensor([NativeTypeName("const JPH_Body *")] JPH_Body* body);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_SetCollideKinematicVsNonDynamic"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_SetCollideKinematicVsNonDynamic(JPH_Body* body, [NativeTypeName("_Bool")] bool value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetCollideKinematicVsNonDynamic"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_Body_GetCollideKinematicVsNonDynamic([NativeTypeName("const JPH_Body *")] JPH_Body* body);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_SetUseManifoldReduction"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_SetUseManifoldReduction(JPH_Body* body, [NativeTypeName("_Bool")] bool value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetUseManifoldReduction"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_Body_GetUseManifoldReduction([NativeTypeName("const JPH_Body *")] JPH_Body* body);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetUseManifoldReductionWithBody"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_Body_GetUseManifoldReductionWithBody([NativeTypeName("const JPH_Body *")] JPH_Body* body, [NativeTypeName("const JPH_Body *")] JPH_Body* other);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_SetApplyGyroscopicForce"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_SetApplyGyroscopicForce(JPH_Body* body, [NativeTypeName("_Bool")] bool value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetApplyGyroscopicForce"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_Body_GetApplyGyroscopicForce([NativeTypeName("const JPH_Body *")] JPH_Body* body);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_SetEnhancedInternalEdgeRemoval"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_SetEnhancedInternalEdgeRemoval(JPH_Body* body, [NativeTypeName("_Bool")] bool value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetEnhancedInternalEdgeRemoval"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_Body_GetEnhancedInternalEdgeRemoval([NativeTypeName("const JPH_Body *")] JPH_Body* body);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetEnhancedInternalEdgeRemovalWithBody"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_Body_GetEnhancedInternalEdgeRemovalWithBody([NativeTypeName("const JPH_Body *")] JPH_Body* body, [NativeTypeName("const JPH_Body *")] JPH_Body* other);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetMotionType"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_MotionType JPH_Body_GetMotionType([NativeTypeName("const JPH_Body *")] JPH_Body* body);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_SetMotionType"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_SetMotionType(JPH_Body* body, JPH_MotionType motionType);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetBroadPhaseLayer"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("JPH_BroadPhaseLayer")]
    public static extern byte JPH_Body_GetBroadPhaseLayer([NativeTypeName("const JPH_Body *")] JPH_Body* body);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetObjectLayer"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("JPH_ObjectLayer")]
    public static extern uint JPH_Body_GetObjectLayer([NativeTypeName("const JPH_Body *")] JPH_Body* body);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetCollisionGroup"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_GetCollisionGroup([NativeTypeName("const JPH_Body *")] JPH_Body* body, JPH_CollisionGroup* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_SetCollisionGroup"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_SetCollisionGroup(JPH_Body* body, [NativeTypeName("const JPH_CollisionGroup *")] JPH_CollisionGroup* value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetAllowSleeping"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_Body_GetAllowSleeping(JPH_Body* body);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_SetAllowSleeping"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_SetAllowSleeping(JPH_Body* body, [NativeTypeName("_Bool")] bool allowSleeping);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_ResetSleepTimer"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_ResetSleepTimer(JPH_Body* body);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetFriction"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_Body_GetFriction([NativeTypeName("const JPH_Body *")] JPH_Body* body);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_SetFriction"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_SetFriction(JPH_Body* body, float friction);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetRestitution"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_Body_GetRestitution([NativeTypeName("const JPH_Body *")] JPH_Body* body);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_SetRestitution"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_SetRestitution(JPH_Body* body, float restitution);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetLinearVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_GetLinearVelocity(JPH_Body* body, JPH_Vec3* velocity);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_SetLinearVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_SetLinearVelocity(JPH_Body* body, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* velocity);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_SetLinearVelocityClamped"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_SetLinearVelocityClamped(JPH_Body* body, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* velocity);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetAngularVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_GetAngularVelocity(JPH_Body* body, JPH_Vec3* velocity);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_SetAngularVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_SetAngularVelocity(JPH_Body* body, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* velocity);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_SetAngularVelocityClamped"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_SetAngularVelocityClamped(JPH_Body* body, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* velocity);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetPointVelocityCOM"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_GetPointVelocityCOM(JPH_Body* body, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* pointRelativeToCOM, JPH_Vec3* velocity);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetPointVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_GetPointVelocity(JPH_Body* body, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* point, JPH_Vec3* velocity);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_AddForce"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_AddForce(JPH_Body* body, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* force);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_AddForceAtPosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_AddForceAtPosition(JPH_Body* body, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* force, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* position);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_AddTorque"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_AddTorque(JPH_Body* body, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* force);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetAccumulatedForce"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_GetAccumulatedForce(JPH_Body* body, JPH_Vec3* force);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetAccumulatedTorque"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_GetAccumulatedTorque(JPH_Body* body, JPH_Vec3* force);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_ResetForce"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_ResetForce(JPH_Body* body);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_ResetTorque"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_ResetTorque(JPH_Body* body);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_ResetMotion"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_ResetMotion(JPH_Body* body);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetInverseInertia"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_GetInverseInertia(JPH_Body* body, JPH_Mat4* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_AddImpulse"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_AddImpulse(JPH_Body* body, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* impulse);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_AddImpulseAtPosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_AddImpulseAtPosition(JPH_Body* body, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* impulse, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* position);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_AddAngularImpulse"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_AddAngularImpulse(JPH_Body* body, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* angularImpulse);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_MoveKinematic"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_MoveKinematic(JPH_Body* body, [NativeTypeName("JPH_RVec3 *")] JPH_Vec3* targetPosition, JPH_Quat* targetRotation, float deltaTime);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_ApplyBuoyancyImpulse"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_Body_ApplyBuoyancyImpulse(JPH_Body* body, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* surfacePosition, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* surfaceNormal, float buoyancy, float linearDrag, float angularDrag, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* fluidVelocity, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* gravity, float deltaTime);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_IsInBroadPhase"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_Body_IsInBroadPhase(JPH_Body* body);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_IsCollisionCacheInvalid"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_Body_IsCollisionCacheInvalid(JPH_Body* body);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetShape"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_Shape *")]
    public static extern JPH_Shape* JPH_Body_GetShape(JPH_Body* body);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetPosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_GetPosition([NativeTypeName("const JPH_Body *")] JPH_Body* body, [NativeTypeName("JPH_RVec3 *")] JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetRotation"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_GetRotation([NativeTypeName("const JPH_Body *")] JPH_Body* body, JPH_Quat* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetWorldTransform"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_GetWorldTransform([NativeTypeName("const JPH_Body *")] JPH_Body* body, [NativeTypeName("JPH_RMat4 *")] JPH_Mat4* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetCenterOfMassPosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_GetCenterOfMassPosition([NativeTypeName("const JPH_Body *")] JPH_Body* body, [NativeTypeName("JPH_RVec3 *")] JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetCenterOfMassTransform"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_GetCenterOfMassTransform([NativeTypeName("const JPH_Body *")] JPH_Body* body, [NativeTypeName("JPH_RMat4 *")] JPH_Mat4* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetInverseCenterOfMassTransform"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_GetInverseCenterOfMassTransform([NativeTypeName("const JPH_Body *")] JPH_Body* body, [NativeTypeName("JPH_RMat4 *")] JPH_Mat4* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetWorldSpaceBounds"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_GetWorldSpaceBounds([NativeTypeName("const JPH_Body *")] JPH_Body* body, JPH_AABox* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetWorldSpaceSurfaceNormal"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_GetWorldSpaceSurfaceNormal([NativeTypeName("const JPH_Body *")] JPH_Body* body, [NativeTypeName("JPH_SubShapeID")] uint subShapeID, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* position, JPH_Vec3* normal);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetMotionProperties"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_MotionProperties* JPH_Body_GetMotionProperties(JPH_Body* body);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetMotionPropertiesUnchecked"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_MotionProperties* JPH_Body_GetMotionPropertiesUnchecked(JPH_Body* body);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_SetUserData"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_SetUserData(JPH_Body* body, [NativeTypeName("uint64_t")] ulong userData);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetUserData"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint64_t")]
    public static extern ulong JPH_Body_GetUserData(JPH_Body* body);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetFixedToWorldBody"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_Body* JPH_Body_GetFixedToWorldBody();

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetSoftBodyVertexCount"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_Body_GetSoftBodyVertexCount([NativeTypeName("const JPH_Body *")] JPH_Body* body);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetSoftBodyVertexPosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_GetSoftBodyVertexPosition([NativeTypeName("const JPH_Body *")] JPH_Body* body, [NativeTypeName("uint32_t")] uint index, JPH_Vec3* outPos);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetSoftBodyVertexPositions"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Body_GetSoftBodyVertexPositions([NativeTypeName("const JPH_Body *")] JPH_Body* body, JPH_Vec3* outPositions, [NativeTypeName("uint32_t")] uint capacity, [NativeTypeName("uint32_t *")] uint* outCount);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BroadPhaseLayerFilter_SetProcs"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BroadPhaseLayerFilter_SetProcs([NativeTypeName("const JPH_BroadPhaseLayerFilter_Procs *")] JPH_BroadPhaseLayerFilter_Procs* procs);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BroadPhaseLayerFilter_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_BroadPhaseLayerFilter* JPH_BroadPhaseLayerFilter_Create(void* userData);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BroadPhaseLayerFilter_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BroadPhaseLayerFilter_Destroy(JPH_BroadPhaseLayerFilter* filter);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ObjectLayerFilter_SetProcs"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_ObjectLayerFilter_SetProcs([NativeTypeName("const JPH_ObjectLayerFilter_Procs *")] JPH_ObjectLayerFilter_Procs* procs);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ObjectLayerFilter_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_ObjectLayerFilter* JPH_ObjectLayerFilter_Create(void* userData);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ObjectLayerFilter_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_ObjectLayerFilter_Destroy(JPH_ObjectLayerFilter* filter);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyFilter_SetProcs"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyFilter_SetProcs([NativeTypeName("const JPH_BodyFilter_Procs *")] JPH_BodyFilter_Procs* procs);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyFilter_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_BodyFilter* JPH_BodyFilter_Create(void* userData);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyFilter_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyFilter_Destroy(JPH_BodyFilter* filter);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ShapeFilter_SetProcs"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_ShapeFilter_SetProcs([NativeTypeName("const JPH_ShapeFilter_Procs *")] JPH_ShapeFilter_Procs* procs);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ShapeFilter_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_ShapeFilter* JPH_ShapeFilter_Create(void* userData);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ShapeFilter_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_ShapeFilter_Destroy(JPH_ShapeFilter* filter);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ShapeFilter_GetBodyID2"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("JPH_BodyID")]
    public static extern uint JPH_ShapeFilter_GetBodyID2(JPH_ShapeFilter* filter);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ShapeFilter_SetBodyID2"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_ShapeFilter_SetBodyID2(JPH_ShapeFilter* filter, [NativeTypeName("JPH_BodyID")] uint id);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SimShapeFilter_SetProcs"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SimShapeFilter_SetProcs([NativeTypeName("const JPH_SimShapeFilter_Procs *")] JPH_SimShapeFilter_Procs* procs);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SimShapeFilter_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_SimShapeFilter* JPH_SimShapeFilter_Create(void* userData);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SimShapeFilter_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SimShapeFilter_Destroy(JPH_SimShapeFilter* filter);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ContactListener_SetProcs"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_ContactListener_SetProcs([NativeTypeName("const JPH_ContactListener_Procs *")] JPH_ContactListener_Procs* procs);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ContactListener_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_ContactListener* JPH_ContactListener_Create(void* userData);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ContactListener_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_ContactListener_Destroy(JPH_ContactListener* listener);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyActivationListener_SetProcs"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyActivationListener_SetProcs([NativeTypeName("const JPH_BodyActivationListener_Procs *")] JPH_BodyActivationListener_Procs* procs);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyActivationListener_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_BodyActivationListener* JPH_BodyActivationListener_Create(void* userData);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyActivationListener_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyActivationListener_Destroy(JPH_BodyActivationListener* listener);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyDrawFilter_SetProcs"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyDrawFilter_SetProcs([NativeTypeName("const JPH_BodyDrawFilter_Procs *")] JPH_BodyDrawFilter_Procs* procs);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyDrawFilter_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_BodyDrawFilter* JPH_BodyDrawFilter_Create(void* userData);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_BodyDrawFilter_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_BodyDrawFilter_Destroy(JPH_BodyDrawFilter* filter);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ContactManifold_GetWorldSpaceNormal"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_ContactManifold_GetWorldSpaceNormal([NativeTypeName("const JPH_ContactManifold *")] JPH_ContactManifold* manifold, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ContactManifold_GetPenetrationDepth"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_ContactManifold_GetPenetrationDepth([NativeTypeName("const JPH_ContactManifold *")] JPH_ContactManifold* manifold);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ContactManifold_GetSubShapeID1"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("JPH_SubShapeID")]
    public static extern uint JPH_ContactManifold_GetSubShapeID1([NativeTypeName("const JPH_ContactManifold *")] JPH_ContactManifold* manifold);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ContactManifold_GetSubShapeID2"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("JPH_SubShapeID")]
    public static extern uint JPH_ContactManifold_GetSubShapeID2([NativeTypeName("const JPH_ContactManifold *")] JPH_ContactManifold* manifold);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ContactManifold_GetPointCount"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_ContactManifold_GetPointCount([NativeTypeName("const JPH_ContactManifold *")] JPH_ContactManifold* manifold);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ContactManifold_GetWorldSpaceContactPointOn1"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_ContactManifold_GetWorldSpaceContactPointOn1([NativeTypeName("const JPH_ContactManifold *")] JPH_ContactManifold* manifold, [NativeTypeName("uint32_t")] uint index, [NativeTypeName("JPH_RVec3 *")] JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_ContactManifold_GetWorldSpaceContactPointOn2"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_ContactManifold_GetWorldSpaceContactPointOn2([NativeTypeName("const JPH_ContactManifold *")] JPH_ContactManifold* manifold, [NativeTypeName("uint32_t")] uint index, [NativeTypeName("JPH_RVec3 *")] JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterBase_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterBase_Destroy(JPH_CharacterBase* character);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterBase_GetCosMaxSlopeAngle"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_CharacterBase_GetCosMaxSlopeAngle(JPH_CharacterBase* character);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterBase_SetMaxSlopeAngle"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterBase_SetMaxSlopeAngle(JPH_CharacterBase* character, float maxSlopeAngle);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterBase_GetUp"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterBase_GetUp(JPH_CharacterBase* character, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterBase_SetUp"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterBase_SetUp(JPH_CharacterBase* character, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterBase_IsSlopeTooSteep"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_CharacterBase_IsSlopeTooSteep(JPH_CharacterBase* character, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterBase_GetShape"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_Shape *")]
    public static extern JPH_Shape* JPH_CharacterBase_GetShape(JPH_CharacterBase* character);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterBase_GetGroundState"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_GroundState JPH_CharacterBase_GetGroundState(JPH_CharacterBase* character);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterBase_IsSupported"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_CharacterBase_IsSupported(JPH_CharacterBase* character);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterBase_GetGroundPosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterBase_GetGroundPosition(JPH_CharacterBase* character, [NativeTypeName("JPH_RVec3 *")] JPH_Vec3* position);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterBase_GetGroundNormal"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterBase_GetGroundNormal(JPH_CharacterBase* character, JPH_Vec3* normal);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterBase_GetGroundVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterBase_GetGroundVelocity(JPH_CharacterBase* character, JPH_Vec3* velocity);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterBase_GetGroundMaterial"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_PhysicsMaterial *")]
    public static extern JPH_PhysicsMaterial* JPH_CharacterBase_GetGroundMaterial(JPH_CharacterBase* character);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterBase_GetGroundBodyId"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("JPH_BodyID")]
    public static extern uint JPH_CharacterBase_GetGroundBodyId(JPH_CharacterBase* character);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterBase_GetGroundSubShapeId"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("JPH_SubShapeID")]
    public static extern uint JPH_CharacterBase_GetGroundSubShapeId(JPH_CharacterBase* character);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterBase_GetGroundUserData"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint64_t")]
    public static extern ulong JPH_CharacterBase_GetGroundUserData(JPH_CharacterBase* character);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterSettings_Init"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterSettings_Init(JPH_CharacterSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Character_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_Character* JPH_Character_Create([NativeTypeName("const JPH_CharacterSettings *")] JPH_CharacterSettings* settings, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* position, [NativeTypeName("const JPH_Quat *")] JPH_Quat* rotation, [NativeTypeName("uint64_t")] ulong userData, JPH_PhysicsSystem* system);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Character_AddToPhysicsSystem"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Character_AddToPhysicsSystem(JPH_Character* character, JPH_Activation activationMode, [NativeTypeName("_Bool")] bool lockBodies);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Character_RemoveFromPhysicsSystem"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Character_RemoveFromPhysicsSystem(JPH_Character* character, [NativeTypeName("_Bool")] bool lockBodies);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Character_Activate"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Character_Activate(JPH_Character* character, [NativeTypeName("_Bool")] bool lockBodies);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Character_PostSimulation"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Character_PostSimulation(JPH_Character* character, float maxSeparationDistance, [NativeTypeName("_Bool")] bool lockBodies);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Character_SetLinearAndAngularVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Character_SetLinearAndAngularVelocity(JPH_Character* character, JPH_Vec3* linearVelocity, JPH_Vec3* angularVelocity, [NativeTypeName("_Bool")] bool lockBodies);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Character_GetLinearVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Character_GetLinearVelocity(JPH_Character* character, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Character_SetLinearVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Character_SetLinearVelocity(JPH_Character* character, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* value, [NativeTypeName("_Bool")] bool lockBodies);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Character_AddLinearVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Character_AddLinearVelocity(JPH_Character* character, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* value, [NativeTypeName("_Bool")] bool lockBodies);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Character_AddImpulse"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Character_AddImpulse(JPH_Character* character, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* value, [NativeTypeName("_Bool")] bool lockBodies);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Character_GetBodyID"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("JPH_BodyID")]
    public static extern uint JPH_Character_GetBodyID([NativeTypeName("const JPH_Character *")] JPH_Character* character);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Character_GetPositionAndRotation"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Character_GetPositionAndRotation(JPH_Character* character, [NativeTypeName("JPH_RVec3 *")] JPH_Vec3* position, JPH_Quat* rotation, [NativeTypeName("_Bool")] bool lockBodies);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Character_SetPositionAndRotation"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Character_SetPositionAndRotation(JPH_Character* character, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* position, [NativeTypeName("const JPH_Quat *")] JPH_Quat* rotation, JPH_Activation activationMode, [NativeTypeName("_Bool")] bool lockBodies);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Character_GetPosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Character_GetPosition(JPH_Character* character, [NativeTypeName("JPH_RVec3 *")] JPH_Vec3* position, [NativeTypeName("_Bool")] bool lockBodies);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Character_SetPosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Character_SetPosition(JPH_Character* character, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* position, JPH_Activation activationMode, [NativeTypeName("_Bool")] bool lockBodies);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Character_GetRotation"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Character_GetRotation(JPH_Character* character, JPH_Quat* rotation, [NativeTypeName("_Bool")] bool lockBodies);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Character_SetRotation"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Character_SetRotation(JPH_Character* character, [NativeTypeName("const JPH_Quat *")] JPH_Quat* rotation, JPH_Activation activationMode, [NativeTypeName("_Bool")] bool lockBodies);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Character_GetCenterOfMassPosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Character_GetCenterOfMassPosition(JPH_Character* character, [NativeTypeName("JPH_RVec3 *")] JPH_Vec3* result, [NativeTypeName("_Bool")] bool lockBodies);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Character_GetWorldTransform"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Character_GetWorldTransform(JPH_Character* character, [NativeTypeName("JPH_RMat4 *")] JPH_Mat4* result, [NativeTypeName("_Bool")] bool lockBodies);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Character_GetLayer"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("JPH_ObjectLayer")]
    public static extern uint JPH_Character_GetLayer([NativeTypeName("const JPH_Character *")] JPH_Character* character);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Character_SetLayer"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Character_SetLayer(JPH_Character* character, [NativeTypeName("JPH_ObjectLayer")] uint value, [NativeTypeName("_Bool")] bool lockBodies);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Character_SetShape"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Character_SetShape(JPH_Character* character, [NativeTypeName("const JPH_Shape *")] JPH_Shape* shape, float maxPenetrationDepth, [NativeTypeName("_Bool")] bool lockBodies);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtualSettings_Init"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterVirtualSettings_Init(JPH_CharacterVirtualSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_CharacterVirtual* JPH_CharacterVirtual_Create([NativeTypeName("const JPH_CharacterVirtualSettings *")] JPH_CharacterVirtualSettings* settings, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* position, [NativeTypeName("const JPH_Quat *")] JPH_Quat* rotation, [NativeTypeName("uint64_t")] ulong userData, JPH_PhysicsSystem* system);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_GetID"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("JPH_CharacterID")]
    public static extern uint JPH_CharacterVirtual_GetID([NativeTypeName("const JPH_CharacterVirtual *")] JPH_CharacterVirtual* character);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_SetListener"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterVirtual_SetListener(JPH_CharacterVirtual* character, JPH_CharacterContactListener* listener);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_SetCharacterVsCharacterCollision"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterVirtual_SetCharacterVsCharacterCollision(JPH_CharacterVirtual* character, JPH_CharacterVsCharacterCollision* characterVsCharacterCollision);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_GetLinearVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterVirtual_GetLinearVelocity(JPH_CharacterVirtual* character, JPH_Vec3* velocity);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_SetLinearVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterVirtual_SetLinearVelocity(JPH_CharacterVirtual* character, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* velocity);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_GetPosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterVirtual_GetPosition(JPH_CharacterVirtual* character, [NativeTypeName("JPH_RVec3 *")] JPH_Vec3* position);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_SetPosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterVirtual_SetPosition(JPH_CharacterVirtual* character, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* position);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_GetRotation"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterVirtual_GetRotation(JPH_CharacterVirtual* character, JPH_Quat* rotation);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_SetRotation"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterVirtual_SetRotation(JPH_CharacterVirtual* character, [NativeTypeName("const JPH_Quat *")] JPH_Quat* rotation);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_GetWorldTransform"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterVirtual_GetWorldTransform(JPH_CharacterVirtual* character, [NativeTypeName("JPH_RMat4 *")] JPH_Mat4* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_GetCenterOfMassTransform"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterVirtual_GetCenterOfMassTransform(JPH_CharacterVirtual* character, [NativeTypeName("JPH_RMat4 *")] JPH_Mat4* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_GetMass"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_CharacterVirtual_GetMass(JPH_CharacterVirtual* character);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_SetMass"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterVirtual_SetMass(JPH_CharacterVirtual* character, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_GetMaxStrength"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_CharacterVirtual_GetMaxStrength(JPH_CharacterVirtual* character);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_SetMaxStrength"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterVirtual_SetMaxStrength(JPH_CharacterVirtual* character, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_GetPenetrationRecoverySpeed"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_CharacterVirtual_GetPenetrationRecoverySpeed(JPH_CharacterVirtual* character);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_SetPenetrationRecoverySpeed"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterVirtual_SetPenetrationRecoverySpeed(JPH_CharacterVirtual* character, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_GetEnhancedInternalEdgeRemoval"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_CharacterVirtual_GetEnhancedInternalEdgeRemoval(JPH_CharacterVirtual* character);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_SetEnhancedInternalEdgeRemoval"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterVirtual_SetEnhancedInternalEdgeRemoval(JPH_CharacterVirtual* character, [NativeTypeName("_Bool")] bool value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_GetCharacterPadding"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_CharacterVirtual_GetCharacterPadding(JPH_CharacterVirtual* character);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_GetMaxNumHits"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_CharacterVirtual_GetMaxNumHits(JPH_CharacterVirtual* character);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_SetMaxNumHits"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterVirtual_SetMaxNumHits(JPH_CharacterVirtual* character, [NativeTypeName("uint32_t")] uint value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_GetHitReductionCosMaxAngle"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_CharacterVirtual_GetHitReductionCosMaxAngle(JPH_CharacterVirtual* character);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_SetHitReductionCosMaxAngle"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterVirtual_SetHitReductionCosMaxAngle(JPH_CharacterVirtual* character, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_GetMaxHitsExceeded"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_CharacterVirtual_GetMaxHitsExceeded(JPH_CharacterVirtual* character);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_GetShapeOffset"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterVirtual_GetShapeOffset(JPH_CharacterVirtual* character, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_SetShapeOffset"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterVirtual_SetShapeOffset(JPH_CharacterVirtual* character, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_GetUserData"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint64_t")]
    public static extern ulong JPH_CharacterVirtual_GetUserData([NativeTypeName("const JPH_CharacterVirtual *")] JPH_CharacterVirtual* character);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_SetUserData"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterVirtual_SetUserData(JPH_CharacterVirtual* character, [NativeTypeName("uint64_t")] ulong value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_GetInnerBodyID"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("JPH_BodyID")]
    public static extern uint JPH_CharacterVirtual_GetInnerBodyID([NativeTypeName("const JPH_CharacterVirtual *")] JPH_CharacterVirtual* character);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_CancelVelocityTowardsSteepSlopes"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterVirtual_CancelVelocityTowardsSteepSlopes(JPH_CharacterVirtual* character, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* desiredVelocity, JPH_Vec3* velocity);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_StartTrackingContactChanges"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterVirtual_StartTrackingContactChanges(JPH_CharacterVirtual* character);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_FinishTrackingContactChanges"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterVirtual_FinishTrackingContactChanges(JPH_CharacterVirtual* character);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_Update"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterVirtual_Update(JPH_CharacterVirtual* character, float deltaTime, [NativeTypeName("JPH_ObjectLayer")] uint layer, JPH_PhysicsSystem* system, [NativeTypeName("const JPH_BodyFilter *")] JPH_BodyFilter* bodyFilter, [NativeTypeName("const JPH_ShapeFilter *")] JPH_ShapeFilter* shapeFilter, JPH_TempAllocator* tempAllocator);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_ExtendedUpdate"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterVirtual_ExtendedUpdate(JPH_CharacterVirtual* character, float deltaTime, [NativeTypeName("const JPH_ExtendedUpdateSettings *")] JPH_ExtendedUpdateSettings* settings, [NativeTypeName("JPH_ObjectLayer")] uint layer, JPH_PhysicsSystem* system, [NativeTypeName("const JPH_BodyFilter *")] JPH_BodyFilter* bodyFilter, [NativeTypeName("const JPH_ShapeFilter *")] JPH_ShapeFilter* shapeFilter, JPH_TempAllocator* tempAllocator);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_RefreshContacts"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterVirtual_RefreshContacts(JPH_CharacterVirtual* character, [NativeTypeName("JPH_ObjectLayer")] uint layer, JPH_PhysicsSystem* system, [NativeTypeName("const JPH_BodyFilter *")] JPH_BodyFilter* bodyFilter, [NativeTypeName("const JPH_ShapeFilter *")] JPH_ShapeFilter* shapeFilter, JPH_TempAllocator* tempAllocator);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_CanWalkStairs"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_CharacterVirtual_CanWalkStairs(JPH_CharacterVirtual* character, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* linearVelocity);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_WalkStairs"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_CharacterVirtual_WalkStairs(JPH_CharacterVirtual* character, float deltaTime, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* stepUp, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* stepForward, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* stepForwardTest, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* stepDownExtra, [NativeTypeName("JPH_ObjectLayer")] uint layer, JPH_PhysicsSystem* system, [NativeTypeName("const JPH_BodyFilter *")] JPH_BodyFilter* bodyFilter, [NativeTypeName("const JPH_ShapeFilter *")] JPH_ShapeFilter* shapeFilter, JPH_TempAllocator* tempAllocator);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_StickToFloor"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_CharacterVirtual_StickToFloor(JPH_CharacterVirtual* character, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* stepDown, [NativeTypeName("JPH_ObjectLayer")] uint layer, JPH_PhysicsSystem* system, [NativeTypeName("const JPH_BodyFilter *")] JPH_BodyFilter* bodyFilter, [NativeTypeName("const JPH_ShapeFilter *")] JPH_ShapeFilter* shapeFilter, JPH_TempAllocator* tempAllocator);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_UpdateGroundVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterVirtual_UpdateGroundVelocity(JPH_CharacterVirtual* character);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_SetShape"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_CharacterVirtual_SetShape(JPH_CharacterVirtual* character, [NativeTypeName("const JPH_Shape *")] JPH_Shape* shape, float maxPenetrationDepth, [NativeTypeName("JPH_ObjectLayer")] uint layer, JPH_PhysicsSystem* system, [NativeTypeName("const JPH_BodyFilter *")] JPH_BodyFilter* bodyFilter, [NativeTypeName("const JPH_ShapeFilter *")] JPH_ShapeFilter* shapeFilter, JPH_TempAllocator* tempAllocator);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_SetInnerBodyShape"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterVirtual_SetInnerBodyShape(JPH_CharacterVirtual* character, [NativeTypeName("const JPH_Shape *")] JPH_Shape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_GetNumActiveContacts"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_CharacterVirtual_GetNumActiveContacts(JPH_CharacterVirtual* character);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_GetActiveContact"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterVirtual_GetActiveContact(JPH_CharacterVirtual* character, [NativeTypeName("uint32_t")] uint index, JPH_CharacterContact* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_HasCollidedWithBody"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_CharacterVirtual_HasCollidedWithBody(JPH_CharacterVirtual* character, [NativeTypeName("const JPH_BodyID")] uint body);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_HasCollidedWith"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_CharacterVirtual_HasCollidedWith(JPH_CharacterVirtual* character, [NativeTypeName("const JPH_CharacterID")] uint other);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVirtual_HasCollidedWithCharacter"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_CharacterVirtual_HasCollidedWithCharacter(JPH_CharacterVirtual* character, [NativeTypeName("const JPH_CharacterVirtual *")] JPH_CharacterVirtual* other);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterContactListener_SetProcs"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterContactListener_SetProcs([NativeTypeName("const JPH_CharacterContactListener_Procs *")] JPH_CharacterContactListener_Procs* procs);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterContactListener_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_CharacterContactListener* JPH_CharacterContactListener_Create(void* userData);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterContactListener_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterContactListener_Destroy(JPH_CharacterContactListener* listener);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVsCharacterCollision_SetProcs"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterVsCharacterCollision_SetProcs([NativeTypeName("const JPH_CharacterVsCharacterCollision_Procs *")] JPH_CharacterVsCharacterCollision_Procs* procs);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVsCharacterCollision_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_CharacterVsCharacterCollision* JPH_CharacterVsCharacterCollision_Create(void* userData);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVsCharacterCollision_CreateSimple"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_CharacterVsCharacterCollision* JPH_CharacterVsCharacterCollision_CreateSimple();

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVsCharacterCollisionSimple_AddCharacter"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterVsCharacterCollisionSimple_AddCharacter(JPH_CharacterVsCharacterCollision* characterVsCharacter, JPH_CharacterVirtual* character);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVsCharacterCollisionSimple_RemoveCharacter"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterVsCharacterCollisionSimple_RemoveCharacter(JPH_CharacterVsCharacterCollision* characterVsCharacter, JPH_CharacterVirtual* character);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CharacterVsCharacterCollision_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_CharacterVsCharacterCollision_Destroy(JPH_CharacterVsCharacterCollision* listener);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CollisionDispatch_CollideShapeVsShape"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_CollisionDispatch_CollideShapeVsShape([NativeTypeName("const JPH_Shape *")] JPH_Shape* shape1, [NativeTypeName("const JPH_Shape *")] JPH_Shape* shape2, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* scale1, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* scale2, [NativeTypeName("const JPH_Mat4 *")] JPH_Mat4* centerOfMassTransform1, [NativeTypeName("const JPH_Mat4 *")] JPH_Mat4* centerOfMassTransform2, [NativeTypeName("const JPH_CollideShapeSettings *")] JPH_CollideShapeSettings* collideShapeSettings, [NativeTypeName("JPH_CollideShapeCollectorCallback *")] delegate* unmanaged[Cdecl]<void*, JPH_CollideShapeResult*, float> callback, void* userData, [NativeTypeName("const JPH_ShapeFilter *")] JPH_ShapeFilter* shapeFilter);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CollisionDispatch_CastShapeVsShapeLocalSpace"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_CollisionDispatch_CastShapeVsShapeLocalSpace([NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* direction, [NativeTypeName("const JPH_Shape *")] JPH_Shape* shape1, [NativeTypeName("const JPH_Shape *")] JPH_Shape* shape2, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* scale1InShape2LocalSpace, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* scale2, JPH_Mat4* centerOfMassTransform1InShape2LocalSpace, JPH_Mat4* centerOfMassWorldTransform2, [NativeTypeName("const JPH_ShapeCastSettings *")] JPH_ShapeCastSettings* shapeCastSettings, [NativeTypeName("JPH_CastShapeCollectorCallback *")] delegate* unmanaged[Cdecl]<void*, JPH_ShapeCastResult*, float> callback, void* userData, [NativeTypeName("const JPH_ShapeFilter *")] JPH_ShapeFilter* shapeFilter);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CollisionDispatch_CastShapeVsShapeWorldSpace"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_CollisionDispatch_CastShapeVsShapeWorldSpace([NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* direction, [NativeTypeName("const JPH_Shape *")] JPH_Shape* shape1, [NativeTypeName("const JPH_Shape *")] JPH_Shape* shape2, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* scale1, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* inScale2, [NativeTypeName("const JPH_Mat4 *")] JPH_Mat4* centerOfMassWorldTransform1, [NativeTypeName("const JPH_Mat4 *")] JPH_Mat4* centerOfMassWorldTransform2, [NativeTypeName("const JPH_ShapeCastSettings *")] JPH_ShapeCastSettings* shapeCastSettings, [NativeTypeName("JPH_CastShapeCollectorCallback *")] delegate* unmanaged[Cdecl]<void*, JPH_ShapeCastResult*, float> callback, void* userData, [NativeTypeName("const JPH_ShapeFilter *")] JPH_ShapeFilter* shapeFilter);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DebugRenderer_SetProcs"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_DebugRenderer_SetProcs([NativeTypeName("const JPH_DebugRenderer_Procs *")] JPH_DebugRenderer_Procs* procs);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DebugRenderer_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_DebugRenderer* JPH_DebugRenderer_Create(void* userData);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DebugRenderer_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_DebugRenderer_Destroy(JPH_DebugRenderer* renderer);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DebugRenderer_NextFrame"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_DebugRenderer_NextFrame(JPH_DebugRenderer* renderer);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DebugRenderer_SetCameraPos"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_DebugRenderer_SetCameraPos(JPH_DebugRenderer* renderer, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* position);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DebugRenderer_DrawLine"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_DebugRenderer_DrawLine(JPH_DebugRenderer* renderer, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* from, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* to, [NativeTypeName("JPH_Color")] uint color);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DebugRenderer_DrawWireBox"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_DebugRenderer_DrawWireBox(JPH_DebugRenderer* renderer, [NativeTypeName("const JPH_AABox *")] JPH_AABox* box, [NativeTypeName("JPH_Color")] uint color);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DebugRenderer_DrawWireBox2"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_DebugRenderer_DrawWireBox2(JPH_DebugRenderer* renderer, [NativeTypeName("const JPH_RMat4 *")] JPH_Mat4* matrix, [NativeTypeName("const JPH_AABox *")] JPH_AABox* box, [NativeTypeName("JPH_Color")] uint color);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DebugRenderer_DrawMarker"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_DebugRenderer_DrawMarker(JPH_DebugRenderer* renderer, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* position, [NativeTypeName("JPH_Color")] uint color, float size);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DebugRenderer_DrawArrow"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_DebugRenderer_DrawArrow(JPH_DebugRenderer* renderer, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* from, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* to, [NativeTypeName("JPH_Color")] uint color, float size);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DebugRenderer_DrawCoordinateSystem"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_DebugRenderer_DrawCoordinateSystem(JPH_DebugRenderer* renderer, [NativeTypeName("const JPH_RMat4 *")] JPH_Mat4* matrix, float size);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DebugRenderer_DrawPlane"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_DebugRenderer_DrawPlane(JPH_DebugRenderer* renderer, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* point, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* normal, [NativeTypeName("JPH_Color")] uint color, float size);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DebugRenderer_DrawWireTriangle"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_DebugRenderer_DrawWireTriangle(JPH_DebugRenderer* renderer, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* v1, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* v2, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* v3, [NativeTypeName("JPH_Color")] uint color);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DebugRenderer_DrawWireSphere"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_DebugRenderer_DrawWireSphere(JPH_DebugRenderer* renderer, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* center, float radius, [NativeTypeName("JPH_Color")] uint color, int level);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DebugRenderer_DrawWireUnitSphere"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_DebugRenderer_DrawWireUnitSphere(JPH_DebugRenderer* renderer, [NativeTypeName("const JPH_RMat4 *")] JPH_Mat4* matrix, [NativeTypeName("JPH_Color")] uint color, int level);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DebugRenderer_DrawTriangle"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_DebugRenderer_DrawTriangle(JPH_DebugRenderer* renderer, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* v1, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* v2, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* v3, [NativeTypeName("JPH_Color")] uint color, JPH_DebugRenderer_CastShadow castShadow);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DebugRenderer_DrawBox"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_DebugRenderer_DrawBox(JPH_DebugRenderer* renderer, [NativeTypeName("const JPH_AABox *")] JPH_AABox* box, [NativeTypeName("JPH_Color")] uint color, JPH_DebugRenderer_CastShadow castShadow, JPH_DebugRenderer_DrawMode drawMode);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DebugRenderer_DrawBox2"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_DebugRenderer_DrawBox2(JPH_DebugRenderer* renderer, [NativeTypeName("const JPH_RMat4 *")] JPH_Mat4* matrix, [NativeTypeName("const JPH_AABox *")] JPH_AABox* box, [NativeTypeName("JPH_Color")] uint color, JPH_DebugRenderer_CastShadow castShadow, JPH_DebugRenderer_DrawMode drawMode);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DebugRenderer_DrawSphere"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_DebugRenderer_DrawSphere(JPH_DebugRenderer* renderer, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* center, float radius, [NativeTypeName("JPH_Color")] uint color, JPH_DebugRenderer_CastShadow castShadow, JPH_DebugRenderer_DrawMode drawMode);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DebugRenderer_DrawUnitSphere"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_DebugRenderer_DrawUnitSphere(JPH_DebugRenderer* renderer, [NativeTypeName("JPH_RMat4")] JPH_Mat4 matrix, [NativeTypeName("JPH_Color")] uint color, JPH_DebugRenderer_CastShadow castShadow, JPH_DebugRenderer_DrawMode drawMode);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DebugRenderer_DrawCapsule"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_DebugRenderer_DrawCapsule(JPH_DebugRenderer* renderer, [NativeTypeName("const JPH_RMat4 *")] JPH_Mat4* matrix, float halfHeightOfCylinder, float radius, [NativeTypeName("JPH_Color")] uint color, JPH_DebugRenderer_CastShadow castShadow, JPH_DebugRenderer_DrawMode drawMode);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DebugRenderer_DrawCylinder"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_DebugRenderer_DrawCylinder(JPH_DebugRenderer* renderer, [NativeTypeName("const JPH_RMat4 *")] JPH_Mat4* matrix, float halfHeight, float radius, [NativeTypeName("JPH_Color")] uint color, JPH_DebugRenderer_CastShadow castShadow, JPH_DebugRenderer_DrawMode drawMode);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DebugRenderer_DrawOpenCone"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_DebugRenderer_DrawOpenCone(JPH_DebugRenderer* renderer, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* top, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* axis, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* perpendicular, float halfAngle, float length, [NativeTypeName("JPH_Color")] uint color, JPH_DebugRenderer_CastShadow castShadow, JPH_DebugRenderer_DrawMode drawMode);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DebugRenderer_DrawSwingConeLimits"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_DebugRenderer_DrawSwingConeLimits(JPH_DebugRenderer* renderer, [NativeTypeName("const JPH_RMat4 *")] JPH_Mat4* matrix, float swingYHalfAngle, float swingZHalfAngle, float edgeLength, [NativeTypeName("JPH_Color")] uint color, JPH_DebugRenderer_CastShadow castShadow, JPH_DebugRenderer_DrawMode drawMode);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DebugRenderer_DrawSwingPyramidLimits"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_DebugRenderer_DrawSwingPyramidLimits(JPH_DebugRenderer* renderer, [NativeTypeName("const JPH_RMat4 *")] JPH_Mat4* matrix, float minSwingYAngle, float maxSwingYAngle, float minSwingZAngle, float maxSwingZAngle, float edgeLength, [NativeTypeName("JPH_Color")] uint color, JPH_DebugRenderer_CastShadow castShadow, JPH_DebugRenderer_DrawMode drawMode);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DebugRenderer_DrawPie"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_DebugRenderer_DrawPie(JPH_DebugRenderer* renderer, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* center, float radius, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* normal, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* axis, float minAngle, float maxAngle, [NativeTypeName("JPH_Color")] uint color, JPH_DebugRenderer_CastShadow castShadow, JPH_DebugRenderer_DrawMode drawMode);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DebugRenderer_DrawTaperedCylinder"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_DebugRenderer_DrawTaperedCylinder(JPH_DebugRenderer* renderer, [NativeTypeName("const JPH_RMat4 *")] JPH_Mat4* inMatrix, float top, float bottom, float topRadius, float bottomRadius, [NativeTypeName("JPH_Color")] uint color, JPH_DebugRenderer_CastShadow castShadow, JPH_DebugRenderer_DrawMode drawMode);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Skeleton_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_Skeleton* JPH_Skeleton_Create();

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Skeleton_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Skeleton_Destroy(JPH_Skeleton* skeleton);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Skeleton_AddJoint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_Skeleton_AddJoint(JPH_Skeleton* skeleton, [NativeTypeName("const char *")] sbyte* name);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Skeleton_AddJoint2"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_Skeleton_AddJoint2(JPH_Skeleton* skeleton, [NativeTypeName("const char *")] sbyte* name, int parentIndex);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Skeleton_AddJoint3"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_Skeleton_AddJoint3(JPH_Skeleton* skeleton, [NativeTypeName("const char *")] sbyte* name, [NativeTypeName("const char *")] sbyte* parentName);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Skeleton_GetJointCount"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int JPH_Skeleton_GetJointCount([NativeTypeName("const JPH_Skeleton *")] JPH_Skeleton* skeleton);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Skeleton_GetJoint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Skeleton_GetJoint([NativeTypeName("const JPH_Skeleton *")] JPH_Skeleton* skeleton, int index, JPH_SkeletonJoint* joint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Skeleton_GetJointIndex"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int JPH_Skeleton_GetJointIndex([NativeTypeName("const JPH_Skeleton *")] JPH_Skeleton* skeleton, [NativeTypeName("const char *")] sbyte* name);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Skeleton_CalculateParentJointIndices"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Skeleton_CalculateParentJointIndices(JPH_Skeleton* skeleton);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Skeleton_AreJointsCorrectlyOrdered"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_Skeleton_AreJointsCorrectlyOrdered([NativeTypeName("const JPH_Skeleton *")] JPH_Skeleton* skeleton);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SkeletonPose_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_SkeletonPose* JPH_SkeletonPose_Create();

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SkeletonPose_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SkeletonPose_Destroy(JPH_SkeletonPose* pose);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SkeletonPose_SetSkeleton"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SkeletonPose_SetSkeleton(JPH_SkeletonPose* pose, [NativeTypeName("const JPH_Skeleton *")] JPH_Skeleton* skeleton);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SkeletonPose_GetSkeleton"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_Skeleton *")]
    public static extern JPH_Skeleton* JPH_SkeletonPose_GetSkeleton([NativeTypeName("const JPH_SkeletonPose *")] JPH_SkeletonPose* pose);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SkeletonPose_SetRootOffset"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SkeletonPose_SetRootOffset(JPH_SkeletonPose* pose, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* offset);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SkeletonPose_GetRootOffset"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SkeletonPose_GetRootOffset([NativeTypeName("const JPH_SkeletonPose *")] JPH_SkeletonPose* pose, [NativeTypeName("JPH_RVec3 *")] JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SkeletonPose_GetJointCount"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int JPH_SkeletonPose_GetJointCount([NativeTypeName("const JPH_SkeletonPose *")] JPH_SkeletonPose* pose);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SkeletonPose_GetJointState"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SkeletonPose_GetJointState([NativeTypeName("const JPH_SkeletonPose *")] JPH_SkeletonPose* pose, int index, JPH_Vec3* outTranslation, JPH_Quat* outRotation);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SkeletonPose_SetJointState"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SkeletonPose_SetJointState(JPH_SkeletonPose* pose, int index, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* translation, [NativeTypeName("const JPH_Quat *")] JPH_Quat* rotation);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SkeletonPose_GetJointMatrix"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SkeletonPose_GetJointMatrix([NativeTypeName("const JPH_SkeletonPose *")] JPH_SkeletonPose* pose, int index, JPH_Mat4* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SkeletonPose_SetJointMatrix"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SkeletonPose_SetJointMatrix(JPH_SkeletonPose* pose, int index, [NativeTypeName("const JPH_Mat4 *")] JPH_Mat4* matrix);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SkeletonPose_GetJointMatrices"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SkeletonPose_GetJointMatrices([NativeTypeName("const JPH_SkeletonPose *")] JPH_SkeletonPose* pose, JPH_Mat4* outMatrices, int count);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SkeletonPose_SetJointMatrices"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SkeletonPose_SetJointMatrices(JPH_SkeletonPose* pose, [NativeTypeName("const JPH_Mat4 *")] JPH_Mat4* matrices, int count);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SkeletonPose_CalculateJointMatrices"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SkeletonPose_CalculateJointMatrices(JPH_SkeletonPose* pose);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SkeletonPose_CalculateJointStates"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SkeletonPose_CalculateJointStates(JPH_SkeletonPose* pose);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SkeletonPose_CalculateLocalSpaceJointMatrices"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SkeletonPose_CalculateLocalSpaceJointMatrices([NativeTypeName("const JPH_SkeletonPose *")] JPH_SkeletonPose* pose, JPH_Mat4* outMatrices);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SkeletalAnimation_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_SkeletalAnimation* JPH_SkeletalAnimation_Create();

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SkeletalAnimation_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SkeletalAnimation_Destroy(JPH_SkeletalAnimation* animation);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SkeletalAnimation_GetDuration"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_SkeletalAnimation_GetDuration([NativeTypeName("const JPH_SkeletalAnimation *")] JPH_SkeletalAnimation* animation);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SkeletalAnimation_IsLooping"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SkeletalAnimation_IsLooping([NativeTypeName("const JPH_SkeletalAnimation *")] JPH_SkeletalAnimation* animation);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SkeletalAnimation_SetIsLooping"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SkeletalAnimation_SetIsLooping(JPH_SkeletalAnimation* animation, [NativeTypeName("_Bool")] bool looping);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SkeletalAnimation_ScaleJoints"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SkeletalAnimation_ScaleJoints(JPH_SkeletalAnimation* animation, float scale);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SkeletalAnimation_Sample"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SkeletalAnimation_Sample([NativeTypeName("const JPH_SkeletalAnimation *")] JPH_SkeletalAnimation* animation, float time, JPH_SkeletonPose* pose);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SkeletalAnimation_GetAnimatedJointCount"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int JPH_SkeletalAnimation_GetAnimatedJointCount([NativeTypeName("const JPH_SkeletalAnimation *")] JPH_SkeletalAnimation* animation);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SkeletalAnimation_AddAnimatedJoint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SkeletalAnimation_AddAnimatedJoint(JPH_SkeletalAnimation* animation, [NativeTypeName("const char *")] sbyte* jointName);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SkeletalAnimation_AddKeyframe"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SkeletalAnimation_AddKeyframe(JPH_SkeletalAnimation* animation, int jointIndex, float time, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* translation, [NativeTypeName("const JPH_Quat *")] JPH_Quat* rotation);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SkeletonMapper_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_SkeletonMapper* JPH_SkeletonMapper_Create();

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SkeletonMapper_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SkeletonMapper_Destroy(JPH_SkeletonMapper* mapper);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SkeletonMapper_Initialize"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SkeletonMapper_Initialize(JPH_SkeletonMapper* mapper, [NativeTypeName("const JPH_Skeleton *")] JPH_Skeleton* skeleton1, [NativeTypeName("const JPH_Mat4 *")] JPH_Mat4* neutralPose1, [NativeTypeName("const JPH_Skeleton *")] JPH_Skeleton* skeleton2, [NativeTypeName("const JPH_Mat4 *")] JPH_Mat4* neutralPose2);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SkeletonMapper_LockAllTranslations"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SkeletonMapper_LockAllTranslations(JPH_SkeletonMapper* mapper, [NativeTypeName("const JPH_Skeleton *")] JPH_Skeleton* skeleton2, [NativeTypeName("const JPH_Mat4 *")] JPH_Mat4* neutralPose2);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SkeletonMapper_LockTranslations"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SkeletonMapper_LockTranslations(JPH_SkeletonMapper* mapper, [NativeTypeName("const JPH_Skeleton *")] JPH_Skeleton* skeleton2, [NativeTypeName("const _Bool *")] bool* lockedTranslations, [NativeTypeName("const JPH_Mat4 *")] JPH_Mat4* neutralPose2);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SkeletonMapper_Map"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SkeletonMapper_Map([NativeTypeName("const JPH_SkeletonMapper *")] JPH_SkeletonMapper* mapper, [NativeTypeName("const JPH_Mat4 *")] JPH_Mat4* pose1ModelSpace, [NativeTypeName("const JPH_Mat4 *")] JPH_Mat4* pose2LocalSpace, JPH_Mat4* outPose2ModelSpace);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SkeletonMapper_MapReverse"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SkeletonMapper_MapReverse([NativeTypeName("const JPH_SkeletonMapper *")] JPH_SkeletonMapper* mapper, [NativeTypeName("const JPH_Mat4 *")] JPH_Mat4* pose2ModelSpace, JPH_Mat4* outPose1ModelSpace);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SkeletonMapper_GetMappedJointIndex"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int JPH_SkeletonMapper_GetMappedJointIndex([NativeTypeName("const JPH_SkeletonMapper *")] JPH_SkeletonMapper* mapper, int joint1Index);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SkeletonMapper_IsJointTranslationLocked"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SkeletonMapper_IsJointTranslationLocked([NativeTypeName("const JPH_SkeletonMapper *")] JPH_SkeletonMapper* mapper, int joint2Index);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_RagdollSettings_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_RagdollSettings* JPH_RagdollSettings_Create();

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_RagdollSettings_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_RagdollSettings_Destroy(JPH_RagdollSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_RagdollSettings_GetSkeleton"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_Skeleton *")]
    public static extern JPH_Skeleton* JPH_RagdollSettings_GetSkeleton([NativeTypeName("const JPH_RagdollSettings *")] JPH_RagdollSettings* character);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_RagdollSettings_SetSkeleton"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_RagdollSettings_SetSkeleton(JPH_RagdollSettings* character, JPH_Skeleton* skeleton);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_RagdollSettings_Stabilize"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_RagdollSettings_Stabilize(JPH_RagdollSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_RagdollSettings_DisableParentChildCollisions"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_RagdollSettings_DisableParentChildCollisions(JPH_RagdollSettings* settings, [NativeTypeName("const JPH_Mat4 *")] JPH_Mat4* jointMatrices, float minSeparationDistance);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_RagdollSettings_CalculateBodyIndexToConstraintIndex"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_RagdollSettings_CalculateBodyIndexToConstraintIndex(JPH_RagdollSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_RagdollSettings_GetConstraintIndexForBodyIndex"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int JPH_RagdollSettings_GetConstraintIndexForBodyIndex(JPH_RagdollSettings* settings, int bodyIndex);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_RagdollSettings_CalculateConstraintIndexToBodyIdxPair"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_RagdollSettings_CalculateConstraintIndexToBodyIdxPair(JPH_RagdollSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_RagdollSettings_ResizeParts"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_RagdollSettings_ResizeParts(JPH_RagdollSettings* settings, int count);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_RagdollSettings_GetPartCount"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int JPH_RagdollSettings_GetPartCount([NativeTypeName("const JPH_RagdollSettings *")] JPH_RagdollSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_RagdollSettings_SetPartShape"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_RagdollSettings_SetPartShape(JPH_RagdollSettings* settings, int partIndex, [NativeTypeName("const JPH_Shape *")] JPH_Shape* shape);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_RagdollSettings_SetPartPosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_RagdollSettings_SetPartPosition(JPH_RagdollSettings* settings, int partIndex, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* position);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_RagdollSettings_SetPartRotation"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_RagdollSettings_SetPartRotation(JPH_RagdollSettings* settings, int partIndex, [NativeTypeName("const JPH_Quat *")] JPH_Quat* rotation);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_RagdollSettings_SetPartMotionType"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_RagdollSettings_SetPartMotionType(JPH_RagdollSettings* settings, int partIndex, JPH_MotionType motionType);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_RagdollSettings_SetPartObjectLayer"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_RagdollSettings_SetPartObjectLayer(JPH_RagdollSettings* settings, int partIndex, [NativeTypeName("JPH_ObjectLayer")] uint layer);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_RagdollSettings_SetPartMassProperties"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_RagdollSettings_SetPartMassProperties(JPH_RagdollSettings* settings, int partIndex, float mass);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_RagdollSettings_SetPartToParent"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_RagdollSettings_SetPartToParent(JPH_RagdollSettings* settings, int partIndex, [NativeTypeName("const JPH_SwingTwistConstraintSettings *")] JPH_SwingTwistConstraintSettings* constraintSettings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_RagdollSettings_CreateRagdoll"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_Ragdoll* JPH_RagdollSettings_CreateRagdoll(JPH_RagdollSettings* settings, JPH_PhysicsSystem* system, [NativeTypeName("JPH_CollisionGroupID")] uint collisionGroup, [NativeTypeName("uint64_t")] ulong userData);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Ragdoll_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Ragdoll_Destroy(JPH_Ragdoll* ragdoll);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Ragdoll_AddToPhysicsSystem"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Ragdoll_AddToPhysicsSystem(JPH_Ragdoll* ragdoll, JPH_Activation activationMode, [NativeTypeName("_Bool")] bool lockBodies);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Ragdoll_RemoveFromPhysicsSystem"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Ragdoll_RemoveFromPhysicsSystem(JPH_Ragdoll* ragdoll, [NativeTypeName("_Bool")] bool lockBodies);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Ragdoll_Activate"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Ragdoll_Activate(JPH_Ragdoll* ragdoll, [NativeTypeName("_Bool")] bool lockBodies);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Ragdoll_IsActive"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_Ragdoll_IsActive([NativeTypeName("const JPH_Ragdoll *")] JPH_Ragdoll* ragdoll, [NativeTypeName("_Bool")] bool lockBodies);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Ragdoll_ResetWarmStart"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Ragdoll_ResetWarmStart(JPH_Ragdoll* ragdoll);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Ragdoll_SetPose"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Ragdoll_SetPose(JPH_Ragdoll* ragdoll, [NativeTypeName("const JPH_SkeletonPose *")] JPH_SkeletonPose* pose, [NativeTypeName("_Bool")] bool lockBodies);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Ragdoll_SetPose2"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Ragdoll_SetPose2(JPH_Ragdoll* ragdoll, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* rootOffset, [NativeTypeName("const JPH_Mat4 *")] JPH_Mat4* jointMatrices, [NativeTypeName("_Bool")] bool lockBodies);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Ragdoll_GetPose"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Ragdoll_GetPose([NativeTypeName("const JPH_Ragdoll *")] JPH_Ragdoll* ragdoll, JPH_SkeletonPose* outPose, [NativeTypeName("_Bool")] bool lockBodies);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Ragdoll_GetPose2"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Ragdoll_GetPose2([NativeTypeName("const JPH_Ragdoll *")] JPH_Ragdoll* ragdoll, [NativeTypeName("JPH_RVec3 *")] JPH_Vec3* outRootOffset, JPH_Mat4* outJointMatrices, [NativeTypeName("_Bool")] bool lockBodies);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Ragdoll_DriveToPoseUsingMotors"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Ragdoll_DriveToPoseUsingMotors(JPH_Ragdoll* ragdoll, [NativeTypeName("const JPH_SkeletonPose *")] JPH_SkeletonPose* pose);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Ragdoll_DriveToPoseUsingKinematics"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Ragdoll_DriveToPoseUsingKinematics(JPH_Ragdoll* ragdoll, [NativeTypeName("const JPH_SkeletonPose *")] JPH_SkeletonPose* pose, float deltaTime, [NativeTypeName("_Bool")] bool lockBodies);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Ragdoll_GetBodyCount"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int JPH_Ragdoll_GetBodyCount([NativeTypeName("const JPH_Ragdoll *")] JPH_Ragdoll* ragdoll);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Ragdoll_GetBodyID"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("JPH_BodyID")]
    public static extern uint JPH_Ragdoll_GetBodyID([NativeTypeName("const JPH_Ragdoll *")] JPH_Ragdoll* ragdoll, int bodyIndex);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Ragdoll_GetConstraintCount"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int JPH_Ragdoll_GetConstraintCount([NativeTypeName("const JPH_Ragdoll *")] JPH_Ragdoll* ragdoll);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Ragdoll_GetConstraint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_TwoBodyConstraint* JPH_Ragdoll_GetConstraint(JPH_Ragdoll* ragdoll, int constraintIndex);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Ragdoll_GetRootTransform"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Ragdoll_GetRootTransform([NativeTypeName("const JPH_Ragdoll *")] JPH_Ragdoll* ragdoll, [NativeTypeName("JPH_RVec3 *")] JPH_Vec3* outPosition, JPH_Quat* outRotation, [NativeTypeName("_Bool")] bool lockBodies);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Ragdoll_GetRagdollSettings"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_RagdollSettings *")]
    public static extern JPH_RagdollSettings* JPH_Ragdoll_GetRagdollSettings([NativeTypeName("const JPH_Ragdoll *")] JPH_Ragdoll* ragdoll);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_EstimateCollisionResponse"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_EstimateCollisionResponse([NativeTypeName("const JPH_Body *")] JPH_Body* body1, [NativeTypeName("const JPH_Body *")] JPH_Body* body2, [NativeTypeName("const JPH_ContactManifold *")] JPH_ContactManifold* manifold, [NativeTypeName("const JPH_ContactSettings *")] JPH_ContactSettings* contactSettings, float minVelocityForRestitution, [NativeTypeName("uint32_t")] uint numIterations, JPH_CollisionEstimationResult* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleConstraintSettings_Init"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleConstraintSettings_Init(JPH_VehicleConstraintSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleConstraint_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_VehicleConstraint* JPH_VehicleConstraint_Create(JPH_Body* body, [NativeTypeName("const JPH_VehicleConstraintSettings *")] JPH_VehicleConstraintSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleConstraint_AsPhysicsStepListener"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_PhysicsStepListener* JPH_VehicleConstraint_AsPhysicsStepListener(JPH_VehicleConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleConstraint_SetMaxPitchRollAngle"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleConstraint_SetMaxPitchRollAngle(JPH_VehicleConstraint* constraint, float maxPitchRollAngle);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleConstraint_SetVehicleCollisionTester"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleConstraint_SetVehicleCollisionTester(JPH_VehicleConstraint* constraint, [NativeTypeName("const JPH_VehicleCollisionTester *")] JPH_VehicleCollisionTester* tester);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleConstraint_OverrideGravity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleConstraint_OverrideGravity(JPH_VehicleConstraint* constraint, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleConstraint_IsGravityOverridden"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_VehicleConstraint_IsGravityOverridden([NativeTypeName("const JPH_VehicleConstraint *")] JPH_VehicleConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleConstraint_GetGravityOverride"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleConstraint_GetGravityOverride([NativeTypeName("const JPH_VehicleConstraint *")] JPH_VehicleConstraint* constraint, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleConstraint_ResetGravityOverride"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleConstraint_ResetGravityOverride(JPH_VehicleConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleConstraint_GetLocalForward"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleConstraint_GetLocalForward([NativeTypeName("const JPH_VehicleConstraint *")] JPH_VehicleConstraint* constraint, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleConstraint_GetLocalUp"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleConstraint_GetLocalUp([NativeTypeName("const JPH_VehicleConstraint *")] JPH_VehicleConstraint* constraint, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleConstraint_GetWorldUp"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleConstraint_GetWorldUp([NativeTypeName("const JPH_VehicleConstraint *")] JPH_VehicleConstraint* constraint, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleConstraint_GetVehicleBody"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_Body *")]
    public static extern JPH_Body* JPH_VehicleConstraint_GetVehicleBody([NativeTypeName("const JPH_VehicleConstraint *")] JPH_VehicleConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleConstraint_GetController"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_VehicleController* JPH_VehicleConstraint_GetController(JPH_VehicleConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleConstraint_GetWheelsCount"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_VehicleConstraint_GetWheelsCount(JPH_VehicleConstraint* constraint);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleConstraint_GetWheel"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_Wheel* JPH_VehicleConstraint_GetWheel(JPH_VehicleConstraint* constraint, [NativeTypeName("uint32_t")] uint index);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleConstraint_GetWheelLocalBasis"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleConstraint_GetWheelLocalBasis(JPH_VehicleConstraint* constraint, [NativeTypeName("const JPH_Wheel *")] JPH_Wheel* wheel, JPH_Vec3* outForward, JPH_Vec3* outUp, JPH_Vec3* outRight);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleConstraint_GetWheelLocalTransform"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleConstraint_GetWheelLocalTransform(JPH_VehicleConstraint* constraint, [NativeTypeName("uint32_t")] uint wheelIndex, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* wheelRight, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* wheelUp, JPH_Mat4* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleConstraint_GetWheelWorldTransform"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleConstraint_GetWheelWorldTransform(JPH_VehicleConstraint* constraint, [NativeTypeName("uint32_t")] uint wheelIndex, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* wheelRight, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* wheelUp, [NativeTypeName("JPH_RMat4 *")] JPH_Mat4* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettings_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_WheelSettings* JPH_WheelSettings_Create();

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettings_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheelSettings_Destroy(JPH_WheelSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettings_GetPosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheelSettings_GetPosition([NativeTypeName("const JPH_WheelSettings *")] JPH_WheelSettings* settings, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettings_SetPosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheelSettings_SetPosition(JPH_WheelSettings* settings, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettings_GetSuspensionForcePoint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheelSettings_GetSuspensionForcePoint([NativeTypeName("const JPH_WheelSettings *")] JPH_WheelSettings* settings, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettings_SetSuspensionForcePoint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheelSettings_SetSuspensionForcePoint(JPH_WheelSettings* settings, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettings_GetSuspensionDirection"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheelSettings_GetSuspensionDirection([NativeTypeName("const JPH_WheelSettings *")] JPH_WheelSettings* settings, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettings_SetSuspensionDirection"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheelSettings_SetSuspensionDirection(JPH_WheelSettings* settings, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettings_GetSteeringAxis"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheelSettings_GetSteeringAxis([NativeTypeName("const JPH_WheelSettings *")] JPH_WheelSettings* settings, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettings_SetSteeringAxis"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheelSettings_SetSteeringAxis(JPH_WheelSettings* settings, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettings_GetWheelUp"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheelSettings_GetWheelUp([NativeTypeName("const JPH_WheelSettings *")] JPH_WheelSettings* settings, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettings_SetWheelUp"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheelSettings_SetWheelUp(JPH_WheelSettings* settings, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettings_GetWheelForward"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheelSettings_GetWheelForward([NativeTypeName("const JPH_WheelSettings *")] JPH_WheelSettings* settings, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettings_SetWheelForward"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheelSettings_SetWheelForward(JPH_WheelSettings* settings, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettings_GetSuspensionMinLength"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_WheelSettings_GetSuspensionMinLength([NativeTypeName("const JPH_WheelSettings *")] JPH_WheelSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettings_SetSuspensionMinLength"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheelSettings_SetSuspensionMinLength(JPH_WheelSettings* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettings_GetSuspensionMaxLength"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_WheelSettings_GetSuspensionMaxLength([NativeTypeName("const JPH_WheelSettings *")] JPH_WheelSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettings_SetSuspensionMaxLength"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheelSettings_SetSuspensionMaxLength(JPH_WheelSettings* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettings_GetSuspensionPreloadLength"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_WheelSettings_GetSuspensionPreloadLength([NativeTypeName("const JPH_WheelSettings *")] JPH_WheelSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettings_SetSuspensionPreloadLength"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheelSettings_SetSuspensionPreloadLength(JPH_WheelSettings* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettings_GetSuspensionSpring"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheelSettings_GetSuspensionSpring([NativeTypeName("const JPH_WheelSettings *")] JPH_WheelSettings* settings, JPH_SpringSettings* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettings_SetSuspensionSpring"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheelSettings_SetSuspensionSpring(JPH_WheelSettings* settings, JPH_SpringSettings* springSettings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettings_GetRadius"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_WheelSettings_GetRadius([NativeTypeName("const JPH_WheelSettings *")] JPH_WheelSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettings_SetRadius"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheelSettings_SetRadius(JPH_WheelSettings* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettings_GetWidth"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_WheelSettings_GetWidth([NativeTypeName("const JPH_WheelSettings *")] JPH_WheelSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettings_SetWidth"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheelSettings_SetWidth(JPH_WheelSettings* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettings_GetEnableSuspensionForcePoint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_WheelSettings_GetEnableSuspensionForcePoint([NativeTypeName("const JPH_WheelSettings *")] JPH_WheelSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettings_SetEnableSuspensionForcePoint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheelSettings_SetEnableSuspensionForcePoint(JPH_WheelSettings* settings, [NativeTypeName("_Bool")] bool value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Wheel_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_Wheel* JPH_Wheel_Create([NativeTypeName("const JPH_WheelSettings *")] JPH_WheelSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Wheel_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Wheel_Destroy(JPH_Wheel* wheel);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Wheel_GetSettings"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_WheelSettings *")]
    public static extern JPH_WheelSettings* JPH_Wheel_GetSettings([NativeTypeName("const JPH_Wheel *")] JPH_Wheel* wheel);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Wheel_GetAngularVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_Wheel_GetAngularVelocity([NativeTypeName("const JPH_Wheel *")] JPH_Wheel* wheel);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Wheel_SetAngularVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Wheel_SetAngularVelocity(JPH_Wheel* wheel, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Wheel_GetRotationAngle"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_Wheel_GetRotationAngle([NativeTypeName("const JPH_Wheel *")] JPH_Wheel* wheel);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Wheel_SetRotationAngle"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Wheel_SetRotationAngle(JPH_Wheel* wheel, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Wheel_GetSteerAngle"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_Wheel_GetSteerAngle([NativeTypeName("const JPH_Wheel *")] JPH_Wheel* wheel);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Wheel_SetSteerAngle"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Wheel_SetSteerAngle(JPH_Wheel* wheel, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Wheel_HasContact"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_Wheel_HasContact([NativeTypeName("const JPH_Wheel *")] JPH_Wheel* wheel);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Wheel_GetContactBodyID"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("JPH_BodyID")]
    public static extern uint JPH_Wheel_GetContactBodyID([NativeTypeName("const JPH_Wheel *")] JPH_Wheel* wheel);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Wheel_GetContactSubShapeID"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("JPH_SubShapeID")]
    public static extern uint JPH_Wheel_GetContactSubShapeID([NativeTypeName("const JPH_Wheel *")] JPH_Wheel* wheel);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Wheel_GetContactPosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Wheel_GetContactPosition([NativeTypeName("const JPH_Wheel *")] JPH_Wheel* wheel, [NativeTypeName("JPH_RVec3 *")] JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Wheel_GetContactPointVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Wheel_GetContactPointVelocity([NativeTypeName("const JPH_Wheel *")] JPH_Wheel* wheel, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Wheel_GetContactNormal"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Wheel_GetContactNormal([NativeTypeName("const JPH_Wheel *")] JPH_Wheel* wheel, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Wheel_GetContactLongitudinal"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Wheel_GetContactLongitudinal([NativeTypeName("const JPH_Wheel *")] JPH_Wheel* wheel, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Wheel_GetContactLateral"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_Wheel_GetContactLateral([NativeTypeName("const JPH_Wheel *")] JPH_Wheel* wheel, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Wheel_GetSuspensionLength"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_Wheel_GetSuspensionLength([NativeTypeName("const JPH_Wheel *")] JPH_Wheel* wheel);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Wheel_GetSuspensionLambda"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_Wheel_GetSuspensionLambda([NativeTypeName("const JPH_Wheel *")] JPH_Wheel* wheel);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Wheel_GetLongitudinalLambda"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_Wheel_GetLongitudinalLambda([NativeTypeName("const JPH_Wheel *")] JPH_Wheel* wheel);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Wheel_GetLateralLambda"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_Wheel_GetLateralLambda([NativeTypeName("const JPH_Wheel *")] JPH_Wheel* wheel);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Wheel_HasHitHardPoint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_Wheel_HasHitHardPoint([NativeTypeName("const JPH_Wheel *")] JPH_Wheel* wheel);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleAntiRollBar_Init"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleAntiRollBar_Init(JPH_VehicleAntiRollBar* antiRollBar);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleEngineSettings_Init"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleEngineSettings_Init(JPH_VehicleEngineSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleEngine_ClampRPM"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleEngine_ClampRPM(JPH_VehicleEngine* engine);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleEngine_GetCurrentRPM"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_VehicleEngine_GetCurrentRPM([NativeTypeName("const JPH_VehicleEngine *")] JPH_VehicleEngine* engine);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleEngine_SetCurrentRPM"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleEngine_SetCurrentRPM(JPH_VehicleEngine* engine, float rpm);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleEngine_GetAngularVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_VehicleEngine_GetAngularVelocity([NativeTypeName("const JPH_VehicleEngine *")] JPH_VehicleEngine* engine);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleEngine_GetTorque"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_VehicleEngine_GetTorque([NativeTypeName("const JPH_VehicleEngine *")] JPH_VehicleEngine* engine, float acceleration);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleEngine_ApplyTorque"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleEngine_ApplyTorque(JPH_VehicleEngine* engine, float torque, float deltaTime);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleEngine_ApplyDamping"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleEngine_ApplyDamping(JPH_VehicleEngine* engine, float deltaTime);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleEngine_AllowSleep"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_VehicleEngine_AllowSleep([NativeTypeName("const JPH_VehicleEngine *")] JPH_VehicleEngine* engine);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleDifferentialSettings_Init"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleDifferentialSettings_Init(JPH_VehicleDifferentialSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTransmissionSettings_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_VehicleTransmissionSettings* JPH_VehicleTransmissionSettings_Create();

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTransmissionSettings_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleTransmissionSettings_Destroy(JPH_VehicleTransmissionSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTransmissionSettings_GetMode"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_TransmissionMode JPH_VehicleTransmissionSettings_GetMode([NativeTypeName("const JPH_VehicleTransmissionSettings *")] JPH_VehicleTransmissionSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTransmissionSettings_SetMode"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleTransmissionSettings_SetMode(JPH_VehicleTransmissionSettings* settings, JPH_TransmissionMode value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTransmissionSettings_GetGearRatioCount"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_VehicleTransmissionSettings_GetGearRatioCount([NativeTypeName("const JPH_VehicleTransmissionSettings *")] JPH_VehicleTransmissionSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTransmissionSettings_GetGearRatio"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_VehicleTransmissionSettings_GetGearRatio([NativeTypeName("const JPH_VehicleTransmissionSettings *")] JPH_VehicleTransmissionSettings* settings, [NativeTypeName("uint32_t")] uint index);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTransmissionSettings_SetGearRatio"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleTransmissionSettings_SetGearRatio(JPH_VehicleTransmissionSettings* settings, [NativeTypeName("uint32_t")] uint index, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTransmissionSettings_GetGearRatios"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const float *")]
    public static extern float* JPH_VehicleTransmissionSettings_GetGearRatios([NativeTypeName("const JPH_VehicleTransmissionSettings *")] JPH_VehicleTransmissionSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTransmissionSettings_SetGearRatios"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleTransmissionSettings_SetGearRatios(JPH_VehicleTransmissionSettings* settings, [NativeTypeName("const float *")] float* values, [NativeTypeName("uint32_t")] uint count);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTransmissionSettings_GetReverseGearRatioCount"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_VehicleTransmissionSettings_GetReverseGearRatioCount([NativeTypeName("const JPH_VehicleTransmissionSettings *")] JPH_VehicleTransmissionSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTransmissionSettings_GetReverseGearRatio"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_VehicleTransmissionSettings_GetReverseGearRatio([NativeTypeName("const JPH_VehicleTransmissionSettings *")] JPH_VehicleTransmissionSettings* settings, [NativeTypeName("uint32_t")] uint index);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTransmissionSettings_SetReverseGearRatio"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleTransmissionSettings_SetReverseGearRatio(JPH_VehicleTransmissionSettings* settings, [NativeTypeName("uint32_t")] uint index, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTransmissionSettings_GetReverseGearRatios"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const float *")]
    public static extern float* JPH_VehicleTransmissionSettings_GetReverseGearRatios([NativeTypeName("const JPH_VehicleTransmissionSettings *")] JPH_VehicleTransmissionSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTransmissionSettings_SetReverseGearRatios"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleTransmissionSettings_SetReverseGearRatios(JPH_VehicleTransmissionSettings* settings, [NativeTypeName("const float *")] float* values, [NativeTypeName("uint32_t")] uint count);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTransmissionSettings_GetSwitchTime"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_VehicleTransmissionSettings_GetSwitchTime([NativeTypeName("const JPH_VehicleTransmissionSettings *")] JPH_VehicleTransmissionSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTransmissionSettings_SetSwitchTime"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleTransmissionSettings_SetSwitchTime(JPH_VehicleTransmissionSettings* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTransmissionSettings_GetClutchReleaseTime"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_VehicleTransmissionSettings_GetClutchReleaseTime([NativeTypeName("const JPH_VehicleTransmissionSettings *")] JPH_VehicleTransmissionSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTransmissionSettings_SetClutchReleaseTime"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleTransmissionSettings_SetClutchReleaseTime(JPH_VehicleTransmissionSettings* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTransmissionSettings_GetSwitchLatency"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_VehicleTransmissionSettings_GetSwitchLatency([NativeTypeName("const JPH_VehicleTransmissionSettings *")] JPH_VehicleTransmissionSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTransmissionSettings_SetSwitchLatency"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleTransmissionSettings_SetSwitchLatency(JPH_VehicleTransmissionSettings* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTransmissionSettings_GetShiftUpRPM"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_VehicleTransmissionSettings_GetShiftUpRPM([NativeTypeName("const JPH_VehicleTransmissionSettings *")] JPH_VehicleTransmissionSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTransmissionSettings_SetShiftUpRPM"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleTransmissionSettings_SetShiftUpRPM(JPH_VehicleTransmissionSettings* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTransmissionSettings_GetShiftDownRPM"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_VehicleTransmissionSettings_GetShiftDownRPM([NativeTypeName("const JPH_VehicleTransmissionSettings *")] JPH_VehicleTransmissionSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTransmissionSettings_SetShiftDownRPM"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleTransmissionSettings_SetShiftDownRPM(JPH_VehicleTransmissionSettings* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTransmissionSettings_GetClutchStrength"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_VehicleTransmissionSettings_GetClutchStrength([NativeTypeName("const JPH_VehicleTransmissionSettings *")] JPH_VehicleTransmissionSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTransmissionSettings_SetClutchStrength"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleTransmissionSettings_SetClutchStrength(JPH_VehicleTransmissionSettings* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTransmission_SetMode"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleTransmission_SetMode(JPH_VehicleTransmission* transmission, JPH_TransmissionMode mode);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTransmission_Set"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleTransmission_Set(JPH_VehicleTransmission* transmission, int currentGear, float clutchFriction);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTransmission_Update"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleTransmission_Update(JPH_VehicleTransmission* transmission, float deltaTime, float currentRPM, float forwardInput, [NativeTypeName("_Bool")] bool canShiftUp);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTransmission_GetCurrentGear"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int JPH_VehicleTransmission_GetCurrentGear([NativeTypeName("const JPH_VehicleTransmission *")] JPH_VehicleTransmission* transmission);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTransmission_GetClutchFriction"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_VehicleTransmission_GetClutchFriction([NativeTypeName("const JPH_VehicleTransmission *")] JPH_VehicleTransmission* transmission);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTransmission_IsSwitchingGear"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_VehicleTransmission_IsSwitchingGear([NativeTypeName("const JPH_VehicleTransmission *")] JPH_VehicleTransmission* transmission);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTransmission_GetCurrentRatio"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_VehicleTransmission_GetCurrentRatio([NativeTypeName("const JPH_VehicleTransmission *")] JPH_VehicleTransmission* transmission);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTransmission_AllowSleep"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_VehicleTransmission_AllowSleep([NativeTypeName("const JPH_VehicleTransmission *")] JPH_VehicleTransmission* transmission);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleCollisionTester_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleCollisionTester_Destroy(JPH_VehicleCollisionTester* tester);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleCollisionTester_GetObjectLayer"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("JPH_ObjectLayer")]
    public static extern uint JPH_VehicleCollisionTester_GetObjectLayer([NativeTypeName("const JPH_VehicleCollisionTester *")] JPH_VehicleCollisionTester* tester);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleCollisionTester_SetObjectLayer"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleCollisionTester_SetObjectLayer(JPH_VehicleCollisionTester* tester, [NativeTypeName("JPH_ObjectLayer")] uint value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleCollisionTesterRay_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_VehicleCollisionTesterRay* JPH_VehicleCollisionTesterRay_Create([NativeTypeName("JPH_ObjectLayer")] uint layer, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* up, float maxSlopeAngle);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleCollisionTesterCastSphere_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_VehicleCollisionTesterCastSphere* JPH_VehicleCollisionTesterCastSphere_Create([NativeTypeName("JPH_ObjectLayer")] uint layer, float radius, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* up, float maxSlopeAngle);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleCollisionTesterCastCylinder_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_VehicleCollisionTesterCastCylinder* JPH_VehicleCollisionTesterCastCylinder_Create([NativeTypeName("JPH_ObjectLayer")] uint layer, float convexRadiusFraction);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleControllerSettings_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleControllerSettings_Destroy(JPH_VehicleControllerSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleController_GetConstraint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_VehicleConstraint *")]
    public static extern JPH_VehicleConstraint* JPH_VehicleController_GetConstraint(JPH_VehicleController* controller);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettingsWV_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_WheelSettingsWV* JPH_WheelSettingsWV_Create();

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettingsWV_GetInertia"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_WheelSettingsWV_GetInertia([NativeTypeName("const JPH_WheelSettingsWV *")] JPH_WheelSettingsWV* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettingsWV_SetInertia"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheelSettingsWV_SetInertia(JPH_WheelSettingsWV* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettingsWV_GetAngularDamping"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_WheelSettingsWV_GetAngularDamping([NativeTypeName("const JPH_WheelSettingsWV *")] JPH_WheelSettingsWV* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettingsWV_SetAngularDamping"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheelSettingsWV_SetAngularDamping(JPH_WheelSettingsWV* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettingsWV_GetMaxSteerAngle"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_WheelSettingsWV_GetMaxSteerAngle([NativeTypeName("const JPH_WheelSettingsWV *")] JPH_WheelSettingsWV* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettingsWV_SetMaxSteerAngle"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheelSettingsWV_SetMaxSteerAngle(JPH_WheelSettingsWV* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettingsWV_GetLongitudinalFriction"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_LinearCurve *")]
    public static extern JPH_LinearCurve* JPH_WheelSettingsWV_GetLongitudinalFriction([NativeTypeName("const JPH_WheelSettingsWV *")] JPH_WheelSettingsWV* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettingsWV_SetLongitudinalFriction"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheelSettingsWV_SetLongitudinalFriction(JPH_WheelSettingsWV* settings, [NativeTypeName("const JPH_LinearCurve *")] JPH_LinearCurve* value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettingsWV_GetLateralFriction"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_LinearCurve *")]
    public static extern JPH_LinearCurve* JPH_WheelSettingsWV_GetLateralFriction([NativeTypeName("const JPH_WheelSettingsWV *")] JPH_WheelSettingsWV* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettingsWV_SetLateralFriction"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheelSettingsWV_SetLateralFriction(JPH_WheelSettingsWV* settings, [NativeTypeName("const JPH_LinearCurve *")] JPH_LinearCurve* value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettingsWV_GetMaxBrakeTorque"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_WheelSettingsWV_GetMaxBrakeTorque([NativeTypeName("const JPH_WheelSettingsWV *")] JPH_WheelSettingsWV* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettingsWV_SetMaxBrakeTorque"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheelSettingsWV_SetMaxBrakeTorque(JPH_WheelSettingsWV* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettingsWV_GetMaxHandBrakeTorque"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_WheelSettingsWV_GetMaxHandBrakeTorque([NativeTypeName("const JPH_WheelSettingsWV *")] JPH_WheelSettingsWV* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettingsWV_SetMaxHandBrakeTorque"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheelSettingsWV_SetMaxHandBrakeTorque(JPH_WheelSettingsWV* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelWV_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_WheelWV* JPH_WheelWV_Create([NativeTypeName("const JPH_WheelSettingsWV *")] JPH_WheelSettingsWV* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelWV_GetSettings"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_WheelSettingsWV *")]
    public static extern JPH_WheelSettingsWV* JPH_WheelWV_GetSettings([NativeTypeName("const JPH_WheelWV *")] JPH_WheelWV* wheel);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelWV_ApplyTorque"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheelWV_ApplyTorque(JPH_WheelWV* wheel, float torque, float deltaTime);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheeledVehicleControllerSettings_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_WheeledVehicleControllerSettings* JPH_WheeledVehicleControllerSettings_Create();

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheeledVehicleControllerSettings_GetEngine"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheeledVehicleControllerSettings_GetEngine([NativeTypeName("const JPH_WheeledVehicleControllerSettings *")] JPH_WheeledVehicleControllerSettings* settings, JPH_VehicleEngineSettings* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheeledVehicleControllerSettings_SetEngine"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheeledVehicleControllerSettings_SetEngine(JPH_WheeledVehicleControllerSettings* settings, [NativeTypeName("const JPH_VehicleEngineSettings *")] JPH_VehicleEngineSettings* value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheeledVehicleControllerSettings_GetTransmission"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_VehicleTransmissionSettings *")]
    public static extern JPH_VehicleTransmissionSettings* JPH_WheeledVehicleControllerSettings_GetTransmission([NativeTypeName("const JPH_WheeledVehicleControllerSettings *")] JPH_WheeledVehicleControllerSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheeledVehicleControllerSettings_SetTransmission"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheeledVehicleControllerSettings_SetTransmission(JPH_WheeledVehicleControllerSettings* settings, [NativeTypeName("const JPH_VehicleTransmissionSettings *")] JPH_VehicleTransmissionSettings* value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheeledVehicleControllerSettings_GetDifferentialsCount"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_WheeledVehicleControllerSettings_GetDifferentialsCount([NativeTypeName("const JPH_WheeledVehicleControllerSettings *")] JPH_WheeledVehicleControllerSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheeledVehicleControllerSettings_SetDifferentialsCount"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheeledVehicleControllerSettings_SetDifferentialsCount(JPH_WheeledVehicleControllerSettings* settings, [NativeTypeName("uint32_t")] uint count);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheeledVehicleControllerSettings_GetDifferential"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheeledVehicleControllerSettings_GetDifferential([NativeTypeName("const JPH_WheeledVehicleControllerSettings *")] JPH_WheeledVehicleControllerSettings* settings, [NativeTypeName("uint32_t")] uint index, JPH_VehicleDifferentialSettings* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheeledVehicleControllerSettings_SetDifferential"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheeledVehicleControllerSettings_SetDifferential(JPH_WheeledVehicleControllerSettings* settings, [NativeTypeName("uint32_t")] uint index, [NativeTypeName("const JPH_VehicleDifferentialSettings *")] JPH_VehicleDifferentialSettings* value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheeledVehicleControllerSettings_SetDifferentials"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheeledVehicleControllerSettings_SetDifferentials(JPH_WheeledVehicleControllerSettings* settings, [NativeTypeName("const JPH_VehicleDifferentialSettings *")] JPH_VehicleDifferentialSettings* values, [NativeTypeName("uint32_t")] uint count);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheeledVehicleControllerSettings_AddDifferential"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheeledVehicleControllerSettings_AddDifferential(JPH_WheeledVehicleControllerSettings* settings, int leftWheel, int rightWheel);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheeledVehicleControllerSettings_GetDifferentialLimitedSlipRatio"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_WheeledVehicleControllerSettings_GetDifferentialLimitedSlipRatio([NativeTypeName("const JPH_WheeledVehicleControllerSettings *")] JPH_WheeledVehicleControllerSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheeledVehicleControllerSettings_SetDifferentialLimitedSlipRatio"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheeledVehicleControllerSettings_SetDifferentialLimitedSlipRatio(JPH_WheeledVehicleControllerSettings* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheeledVehicleController_SetDriverInput"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheeledVehicleController_SetDriverInput(JPH_WheeledVehicleController* controller, float forward, float right, float brake, float handBrake);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheeledVehicleController_SetForwardInput"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheeledVehicleController_SetForwardInput(JPH_WheeledVehicleController* controller, float forward);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheeledVehicleController_GetForwardInput"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_WheeledVehicleController_GetForwardInput([NativeTypeName("const JPH_WheeledVehicleController *")] JPH_WheeledVehicleController* controller);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheeledVehicleController_SetRightInput"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheeledVehicleController_SetRightInput(JPH_WheeledVehicleController* controller, float rightRatio);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheeledVehicleController_GetRightInput"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_WheeledVehicleController_GetRightInput([NativeTypeName("const JPH_WheeledVehicleController *")] JPH_WheeledVehicleController* controller);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheeledVehicleController_SetBrakeInput"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheeledVehicleController_SetBrakeInput(JPH_WheeledVehicleController* controller, float brakeInput);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheeledVehicleController_GetBrakeInput"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_WheeledVehicleController_GetBrakeInput([NativeTypeName("const JPH_WheeledVehicleController *")] JPH_WheeledVehicleController* controller);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheeledVehicleController_SetHandBrakeInput"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheeledVehicleController_SetHandBrakeInput(JPH_WheeledVehicleController* controller, float handBrakeInput);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheeledVehicleController_GetHandBrakeInput"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_WheeledVehicleController_GetHandBrakeInput([NativeTypeName("const JPH_WheeledVehicleController *")] JPH_WheeledVehicleController* controller);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheeledVehicleController_GetWheelSpeedAtClutch"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_WheeledVehicleController_GetWheelSpeedAtClutch([NativeTypeName("const JPH_WheeledVehicleController *")] JPH_WheeledVehicleController* controller);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheeledVehicleController_SetTireMaxImpulseCallback"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheeledVehicleController_SetTireMaxImpulseCallback(JPH_WheeledVehicleController* controller, [NativeTypeName("JPH_TireMaxImpulseCallback")] delegate* unmanaged[Cdecl]<void*, uint, float*, float*, float, float, float, float, float, float, void> tireMaxImpulseCallback, void* userData);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheeledVehicleController_GetEngine"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_VehicleEngine *")]
    public static extern JPH_VehicleEngine* JPH_WheeledVehicleController_GetEngine([NativeTypeName("const JPH_WheeledVehicleController *")] JPH_WheeledVehicleController* controller);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheeledVehicleController_GetTransmission"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_VehicleTransmission *")]
    public static extern JPH_VehicleTransmission* JPH_WheeledVehicleController_GetTransmission([NativeTypeName("const JPH_WheeledVehicleController *")] JPH_WheeledVehicleController* controller);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTrackSettings_Init"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleTrackSettings_Init(JPH_VehicleTrackSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTrack_GetAngularVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_VehicleTrack_GetAngularVelocity([NativeTypeName("const JPH_VehicleTrack *")] JPH_VehicleTrack* track);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTrack_SetAngularVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_VehicleTrack_SetAngularVelocity(JPH_VehicleTrack* track, float velocity);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTrack_GetDrivenWheel"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_VehicleTrack_GetDrivenWheel([NativeTypeName("const JPH_VehicleTrack *")] JPH_VehicleTrack* track);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTrack_GetInertia"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_VehicleTrack_GetInertia([NativeTypeName("const JPH_VehicleTrack *")] JPH_VehicleTrack* track);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTrack_GetAngularDamping"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_VehicleTrack_GetAngularDamping([NativeTypeName("const JPH_VehicleTrack *")] JPH_VehicleTrack* track);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTrack_GetMaxBrakeTorque"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_VehicleTrack_GetMaxBrakeTorque([NativeTypeName("const JPH_VehicleTrack *")] JPH_VehicleTrack* track);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_VehicleTrack_GetDifferentialRatio"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_VehicleTrack_GetDifferentialRatio([NativeTypeName("const JPH_VehicleTrack *")] JPH_VehicleTrack* track);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TrackedVehicleController_GetTrack"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_VehicleTrack *")]
    public static extern JPH_VehicleTrack* JPH_TrackedVehicleController_GetTrack([NativeTypeName("const JPH_TrackedVehicleController *")] JPH_TrackedVehicleController* controller, JPH_TrackSide side);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettingsTV_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_WheelSettingsTV* JPH_WheelSettingsTV_Create();

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettingsTV_GetLongitudinalFriction"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_WheelSettingsTV_GetLongitudinalFriction([NativeTypeName("const JPH_WheelSettingsTV *")] JPH_WheelSettingsTV* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettingsTV_SetLongitudinalFriction"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheelSettingsTV_SetLongitudinalFriction(JPH_WheelSettingsTV* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettingsTV_GetLateralFriction"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_WheelSettingsTV_GetLateralFriction([NativeTypeName("const JPH_WheelSettingsTV *")] JPH_WheelSettingsTV* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelSettingsTV_SetLateralFriction"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_WheelSettingsTV_SetLateralFriction(JPH_WheelSettingsTV* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelTV_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_WheelTV* JPH_WheelTV_Create([NativeTypeName("const JPH_WheelSettingsTV *")] JPH_WheelSettingsTV* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_WheelTV_GetSettings"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_WheelSettingsTV *")]
    public static extern JPH_WheelSettingsTV* JPH_WheelTV_GetSettings([NativeTypeName("const JPH_WheelTV *")] JPH_WheelTV* wheel);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TrackedVehicleControllerSettings_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_TrackedVehicleControllerSettings* JPH_TrackedVehicleControllerSettings_Create();

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TrackedVehicleControllerSettings_GetEngine"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_TrackedVehicleControllerSettings_GetEngine([NativeTypeName("const JPH_TrackedVehicleControllerSettings *")] JPH_TrackedVehicleControllerSettings* settings, JPH_VehicleEngineSettings* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TrackedVehicleControllerSettings_SetEngine"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_TrackedVehicleControllerSettings_SetEngine(JPH_TrackedVehicleControllerSettings* settings, [NativeTypeName("const JPH_VehicleEngineSettings *")] JPH_VehicleEngineSettings* value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TrackedVehicleControllerSettings_GetTransmission"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_VehicleTransmissionSettings *")]
    public static extern JPH_VehicleTransmissionSettings* JPH_TrackedVehicleControllerSettings_GetTransmission([NativeTypeName("const JPH_TrackedVehicleControllerSettings *")] JPH_TrackedVehicleControllerSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TrackedVehicleControllerSettings_SetTransmission"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_TrackedVehicleControllerSettings_SetTransmission(JPH_TrackedVehicleControllerSettings* settings, [NativeTypeName("const JPH_VehicleTransmissionSettings *")] JPH_VehicleTransmissionSettings* value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TrackedVehicleControllerSettings_SetTrack"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_TrackedVehicleControllerSettings_SetTrack(JPH_TrackedVehicleControllerSettings* settings, [NativeTypeName("uint32_t")] uint index, [NativeTypeName("const JPH_VehicleTrackSettings *")] JPH_VehicleTrackSettings* track);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TrackedVehicleController_SetDriverInput"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_TrackedVehicleController_SetDriverInput(JPH_TrackedVehicleController* controller, float forward, float leftRatio, float rightRatio, float brake);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TrackedVehicleController_GetForwardInput"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_TrackedVehicleController_GetForwardInput([NativeTypeName("const JPH_TrackedVehicleController *")] JPH_TrackedVehicleController* controller);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TrackedVehicleController_SetForwardInput"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_TrackedVehicleController_SetForwardInput(JPH_TrackedVehicleController* controller, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TrackedVehicleController_GetLeftRatio"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_TrackedVehicleController_GetLeftRatio([NativeTypeName("const JPH_TrackedVehicleController *")] JPH_TrackedVehicleController* controller);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TrackedVehicleController_SetLeftRatio"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_TrackedVehicleController_SetLeftRatio(JPH_TrackedVehicleController* controller, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TrackedVehicleController_GetRightRatio"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_TrackedVehicleController_GetRightRatio([NativeTypeName("const JPH_TrackedVehicleController *")] JPH_TrackedVehicleController* controller);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TrackedVehicleController_SetRightRatio"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_TrackedVehicleController_SetRightRatio(JPH_TrackedVehicleController* controller, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TrackedVehicleController_GetBrakeInput"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_TrackedVehicleController_GetBrakeInput([NativeTypeName("const JPH_TrackedVehicleController *")] JPH_TrackedVehicleController* controller);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TrackedVehicleController_SetBrakeInput"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_TrackedVehicleController_SetBrakeInput(JPH_TrackedVehicleController* controller, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TrackedVehicleController_GetEngine"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_VehicleEngine *")]
    public static extern JPH_VehicleEngine* JPH_TrackedVehicleController_GetEngine([NativeTypeName("const JPH_TrackedVehicleController *")] JPH_TrackedVehicleController* controller);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TrackedVehicleController_GetTransmission"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_VehicleTransmission *")]
    public static extern JPH_VehicleTransmission* JPH_TrackedVehicleController_GetTransmission([NativeTypeName("const JPH_TrackedVehicleController *")] JPH_TrackedVehicleController* controller);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotorcycleControllerSettings_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_MotorcycleControllerSettings* JPH_MotorcycleControllerSettings_Create();

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotorcycleControllerSettings_GetMaxLeanAngle"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_MotorcycleControllerSettings_GetMaxLeanAngle([NativeTypeName("const JPH_MotorcycleControllerSettings *")] JPH_MotorcycleControllerSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotorcycleControllerSettings_SetMaxLeanAngle"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_MotorcycleControllerSettings_SetMaxLeanAngle(JPH_MotorcycleControllerSettings* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotorcycleControllerSettings_GetLeanSpringConstant"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_MotorcycleControllerSettings_GetLeanSpringConstant([NativeTypeName("const JPH_MotorcycleControllerSettings *")] JPH_MotorcycleControllerSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotorcycleControllerSettings_SetLeanSpringConstant"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_MotorcycleControllerSettings_SetLeanSpringConstant(JPH_MotorcycleControllerSettings* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotorcycleControllerSettings_GetLeanSpringDamping"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_MotorcycleControllerSettings_GetLeanSpringDamping([NativeTypeName("const JPH_MotorcycleControllerSettings *")] JPH_MotorcycleControllerSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotorcycleControllerSettings_SetLeanSpringDamping"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_MotorcycleControllerSettings_SetLeanSpringDamping(JPH_MotorcycleControllerSettings* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotorcycleControllerSettings_GetLeanSpringIntegrationCoefficient"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_MotorcycleControllerSettings_GetLeanSpringIntegrationCoefficient([NativeTypeName("const JPH_MotorcycleControllerSettings *")] JPH_MotorcycleControllerSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotorcycleControllerSettings_SetLeanSpringIntegrationCoefficient"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_MotorcycleControllerSettings_SetLeanSpringIntegrationCoefficient(JPH_MotorcycleControllerSettings* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotorcycleControllerSettings_GetLeanSpringIntegrationCoefficientDecay"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_MotorcycleControllerSettings_GetLeanSpringIntegrationCoefficientDecay([NativeTypeName("const JPH_MotorcycleControllerSettings *")] JPH_MotorcycleControllerSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotorcycleControllerSettings_SetLeanSpringIntegrationCoefficientDecay"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_MotorcycleControllerSettings_SetLeanSpringIntegrationCoefficientDecay(JPH_MotorcycleControllerSettings* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotorcycleControllerSettings_GetLeanSmoothingFactor"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_MotorcycleControllerSettings_GetLeanSmoothingFactor([NativeTypeName("const JPH_MotorcycleControllerSettings *")] JPH_MotorcycleControllerSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotorcycleControllerSettings_SetLeanSmoothingFactor"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_MotorcycleControllerSettings_SetLeanSmoothingFactor(JPH_MotorcycleControllerSettings* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotorcycleController_GetWheelBase"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_MotorcycleController_GetWheelBase([NativeTypeName("const JPH_MotorcycleController *")] JPH_MotorcycleController* controller);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotorcycleController_IsLeanControllerEnabled"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_MotorcycleController_IsLeanControllerEnabled([NativeTypeName("const JPH_MotorcycleController *")] JPH_MotorcycleController* controller);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotorcycleController_EnableLeanController"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_MotorcycleController_EnableLeanController(JPH_MotorcycleController* controller, [NativeTypeName("_Bool")] bool value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotorcycleController_IsLeanSteeringLimitEnabled"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_MotorcycleController_IsLeanSteeringLimitEnabled([NativeTypeName("const JPH_MotorcycleController *")] JPH_MotorcycleController* controller);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotorcycleController_EnableLeanSteeringLimit"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_MotorcycleController_EnableLeanSteeringLimit(JPH_MotorcycleController* controller, [NativeTypeName("_Bool")] bool value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotorcycleController_GetLeanSpringConstant"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_MotorcycleController_GetLeanSpringConstant([NativeTypeName("const JPH_MotorcycleController *")] JPH_MotorcycleController* controller);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotorcycleController_SetLeanSpringConstant"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_MotorcycleController_SetLeanSpringConstant(JPH_MotorcycleController* controller, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotorcycleController_GetLeanSpringDamping"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_MotorcycleController_GetLeanSpringDamping([NativeTypeName("const JPH_MotorcycleController *")] JPH_MotorcycleController* controller);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotorcycleController_SetLeanSpringDamping"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_MotorcycleController_SetLeanSpringDamping(JPH_MotorcycleController* controller, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotorcycleController_GetLeanSpringIntegrationCoefficient"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_MotorcycleController_GetLeanSpringIntegrationCoefficient([NativeTypeName("const JPH_MotorcycleController *")] JPH_MotorcycleController* controller);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotorcycleController_SetLeanSpringIntegrationCoefficient"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_MotorcycleController_SetLeanSpringIntegrationCoefficient(JPH_MotorcycleController* controller, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotorcycleController_GetLeanSpringIntegrationCoefficientDecay"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_MotorcycleController_GetLeanSpringIntegrationCoefficientDecay([NativeTypeName("const JPH_MotorcycleController *")] JPH_MotorcycleController* controller);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotorcycleController_SetLeanSpringIntegrationCoefficientDecay"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_MotorcycleController_SetLeanSpringIntegrationCoefficientDecay(JPH_MotorcycleController* controller, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotorcycleController_GetLeanSmoothingFactor"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_MotorcycleController_GetLeanSmoothingFactor([NativeTypeName("const JPH_MotorcycleController *")] JPH_MotorcycleController* controller);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MotorcycleController_SetLeanSmoothingFactor"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_MotorcycleController_SetLeanSmoothingFactor(JPH_MotorcycleController* controller, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_LinearCurve_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_LinearCurve* JPH_LinearCurve_Create();

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_LinearCurve_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_LinearCurve_Destroy(JPH_LinearCurve* curve);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_LinearCurve_Clear"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_LinearCurve_Clear(JPH_LinearCurve* curve);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_LinearCurve_Reserve"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_LinearCurve_Reserve(JPH_LinearCurve* curve, [NativeTypeName("uint32_t")] uint numPoints);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_LinearCurve_AddPoint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_LinearCurve_AddPoint(JPH_LinearCurve* curve, float x, float y);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_LinearCurve_Sort"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_LinearCurve_Sort(JPH_LinearCurve* curve);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_LinearCurve_GetMinX"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_LinearCurve_GetMinX([NativeTypeName("const JPH_LinearCurve *")] JPH_LinearCurve* curve);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_LinearCurve_GetMaxX"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_LinearCurve_GetMaxX([NativeTypeName("const JPH_LinearCurve *")] JPH_LinearCurve* curve);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_LinearCurve_GetValue"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_LinearCurve_GetValue([NativeTypeName("const JPH_LinearCurve *")] JPH_LinearCurve* curve, float x);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_LinearCurve_GetPointCount"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_LinearCurve_GetPointCount([NativeTypeName("const JPH_LinearCurve *")] JPH_LinearCurve* curve);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_LinearCurve_GetPoint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_LinearCurve_GetPoint([NativeTypeName("const JPH_LinearCurve *")] JPH_LinearCurve* curve, [NativeTypeName("uint32_t")] uint index, JPH_Point* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_LinearCurve_GetPoints"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_LinearCurve_GetPoints([NativeTypeName("const JPH_LinearCurve *")] JPH_LinearCurve* curve, JPH_Point* points, [NativeTypeName("uint32_t *")] uint* count);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TempAllocator_CreateDefault"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_TempAllocator* JPH_TempAllocator_CreateDefault();

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TempAllocatorImpl_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_TempAllocator* JPH_TempAllocatorImpl_Create([NativeTypeName("uint32_t")] uint size);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TempAllocatorImplWithMallocFallback_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_TempAllocator* JPH_TempAllocatorImplWithMallocFallback_Create([NativeTypeName("uint32_t")] uint size);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TempAllocatorMalloc_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_TempAllocator* JPH_TempAllocatorMalloc_Create();

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_TempAllocator_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_TempAllocator_Destroy(JPH_TempAllocator* allocator);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_Update2"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_PhysicsUpdateError JPH_PhysicsSystem_Update2(JPH_PhysicsSystem* system, float deltaTime, int collisionSteps, JPH_TempAllocator* tempAllocator, JPH_JobSystem* jobSystem);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_SoftBodySharedSettings* JPH_SoftBodySharedSettings_Create();

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_CreateCube"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_SoftBodySharedSettings* JPH_SoftBodySharedSettings_CreateCube([NativeTypeName("uint32_t")] uint gridSize, float gridSpacing);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_Clone"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_SoftBodySharedSettings* JPH_SoftBodySharedSettings_Clone([NativeTypeName("const JPH_SoftBodySharedSettings *")] JPH_SoftBodySharedSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodySharedSettings_Destroy(JPH_SoftBodySharedSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_AddVertex"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodySharedSettings_AddVertex(JPH_SoftBodySharedSettings* settings, [NativeTypeName("const JPH_SoftVertex *")] JPH_SoftVertex* vertex);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_AddVertices"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodySharedSettings_AddVertices(JPH_SoftBodySharedSettings* settings, [NativeTypeName("const JPH_SoftVertex *")] JPH_SoftVertex* vertices, [NativeTypeName("uint32_t")] uint count);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_RemoveVertex"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SoftBodySharedSettings_RemoveVertex(JPH_SoftBodySharedSettings* settings, [NativeTypeName("uint32_t")] uint index);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_GetVertexCount"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_SoftBodySharedSettings_GetVertexCount([NativeTypeName("const JPH_SoftBodySharedSettings *")] JPH_SoftBodySharedSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_GetVertex"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SoftBodySharedSettings_GetVertex([NativeTypeName("const JPH_SoftBodySharedSettings *")] JPH_SoftBodySharedSettings* settings, [NativeTypeName("uint32_t")] uint index, JPH_SoftVertex* outVertex);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_AddFace"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodySharedSettings_AddFace(JPH_SoftBodySharedSettings* settings, [NativeTypeName("const JPH_SoftFace *")] JPH_SoftFace* face);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_AddFaces"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodySharedSettings_AddFaces(JPH_SoftBodySharedSettings* settings, [NativeTypeName("const JPH_SoftFace *")] JPH_SoftFace* faces, [NativeTypeName("uint32_t")] uint count);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_RemoveFace"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SoftBodySharedSettings_RemoveFace(JPH_SoftBodySharedSettings* settings, [NativeTypeName("uint32_t")] uint index);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_GetFaceCount"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_SoftBodySharedSettings_GetFaceCount([NativeTypeName("const JPH_SoftBodySharedSettings *")] JPH_SoftBodySharedSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_GetFace"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SoftBodySharedSettings_GetFace([NativeTypeName("const JPH_SoftBodySharedSettings *")] JPH_SoftBodySharedSettings* settings, [NativeTypeName("uint32_t")] uint index, JPH_SoftFace* outFace);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_CreateConstraints"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodySharedSettings_CreateConstraints(JPH_SoftBodySharedSettings* settings, float compliance, JPH_SoftBodyBendType bendType);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_CreateConstraints2"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodySharedSettings_CreateConstraints2(JPH_SoftBodySharedSettings* settings, [NativeTypeName("const JPH_SoftBodyVertexAttributes *")] JPH_SoftBodyVertexAttributes* attributes, [NativeTypeName("uint32_t")] uint attributeCount, JPH_SoftBodyBendType bendType, float angleTolerance);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_CalculateEdgeLengths"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodySharedSettings_CalculateEdgeLengths(JPH_SoftBodySharedSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_CalculateRodProperties"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodySharedSettings_CalculateRodProperties(JPH_SoftBodySharedSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_CalculateLRALengths"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodySharedSettings_CalculateLRALengths(JPH_SoftBodySharedSettings* settings, float maxDistanceMultiplier);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_CalculateBendConstraintConstants"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodySharedSettings_CalculateBendConstraintConstants(JPH_SoftBodySharedSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_CalculateVolumeConstraintVolumes"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodySharedSettings_CalculateVolumeConstraintVolumes(JPH_SoftBodySharedSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_CalculateSkinnedConstraintNormals"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodySharedSettings_CalculateSkinnedConstraintNormals(JPH_SoftBodySharedSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_Optimize"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodySharedSettings_Optimize(JPH_SoftBodySharedSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_AddEdgeConstraint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodySharedSettings_AddEdgeConstraint(JPH_SoftBodySharedSettings* settings, [NativeTypeName("const JPH_SoftEdge *")] JPH_SoftEdge* edge);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_GetEdgeConstraintCount"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_SoftBodySharedSettings_GetEdgeConstraintCount([NativeTypeName("const JPH_SoftBodySharedSettings *")] JPH_SoftBodySharedSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_GetEdgeConstraint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SoftBodySharedSettings_GetEdgeConstraint([NativeTypeName("const JPH_SoftBodySharedSettings *")] JPH_SoftBodySharedSettings* settings, [NativeTypeName("uint32_t")] uint index, JPH_SoftEdge* outEdge);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_SetEdgeRestLength"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SoftBodySharedSettings_SetEdgeRestLength(JPH_SoftBodySharedSettings* settings, [NativeTypeName("uint32_t")] uint index, float restLength);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_AddDihedralBendConstraint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodySharedSettings_AddDihedralBendConstraint(JPH_SoftBodySharedSettings* settings, [NativeTypeName("const JPH_SoftDihedralBend *")] JPH_SoftDihedralBend* bend);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_GetDihedralBendConstraintCount"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_SoftBodySharedSettings_GetDihedralBendConstraintCount([NativeTypeName("const JPH_SoftBodySharedSettings *")] JPH_SoftBodySharedSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_GetDihedralBendConstraint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SoftBodySharedSettings_GetDihedralBendConstraint([NativeTypeName("const JPH_SoftBodySharedSettings *")] JPH_SoftBodySharedSettings* settings, [NativeTypeName("uint32_t")] uint index, JPH_SoftDihedralBend* outBend);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_AddVolumeConstraint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodySharedSettings_AddVolumeConstraint(JPH_SoftBodySharedSettings* settings, [NativeTypeName("const JPH_SoftVolume *")] JPH_SoftVolume* volume);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_GetVolumeConstraintCount"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_SoftBodySharedSettings_GetVolumeConstraintCount([NativeTypeName("const JPH_SoftBodySharedSettings *")] JPH_SoftBodySharedSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_GetVolumeConstraint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SoftBodySharedSettings_GetVolumeConstraint([NativeTypeName("const JPH_SoftBodySharedSettings *")] JPH_SoftBodySharedSettings* settings, [NativeTypeName("uint32_t")] uint index, JPH_SoftVolume* outVolume);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_AddLRAConstraint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodySharedSettings_AddLRAConstraint(JPH_SoftBodySharedSettings* settings, [NativeTypeName("const JPH_SoftLRA *")] JPH_SoftLRA* lra);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_GetLRAConstraintCount"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_SoftBodySharedSettings_GetLRAConstraintCount([NativeTypeName("const JPH_SoftBodySharedSettings *")] JPH_SoftBodySharedSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_GetLRAConstraint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SoftBodySharedSettings_GetLRAConstraint([NativeTypeName("const JPH_SoftBodySharedSettings *")] JPH_SoftBodySharedSettings* settings, [NativeTypeName("uint32_t")] uint index, JPH_SoftLRA* outLRA);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_AddInvBind"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodySharedSettings_AddInvBind(JPH_SoftBodySharedSettings* settings, [NativeTypeName("const JPH_SoftInvBind *")] JPH_SoftInvBind* invBind);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_GetInvBindCount"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_SoftBodySharedSettings_GetInvBindCount([NativeTypeName("const JPH_SoftBodySharedSettings *")] JPH_SoftBodySharedSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_GetInvBind"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SoftBodySharedSettings_GetInvBind([NativeTypeName("const JPH_SoftBodySharedSettings *")] JPH_SoftBodySharedSettings* settings, [NativeTypeName("uint32_t")] uint index, JPH_SoftInvBind* outInvBind);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_AddSkinnedConstraint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodySharedSettings_AddSkinnedConstraint(JPH_SoftBodySharedSettings* settings, [NativeTypeName("const JPH_SoftSkinned *")] JPH_SoftSkinned* skinned);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_GetSkinnedConstraintCount"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_SoftBodySharedSettings_GetSkinnedConstraintCount([NativeTypeName("const JPH_SoftBodySharedSettings *")] JPH_SoftBodySharedSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_GetSkinnedConstraint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SoftBodySharedSettings_GetSkinnedConstraint([NativeTypeName("const JPH_SoftBodySharedSettings *")] JPH_SoftBodySharedSettings* settings, [NativeTypeName("uint32_t")] uint index, JPH_SoftSkinned* outSkinned);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_AddRodStretchShearConstraint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodySharedSettings_AddRodStretchShearConstraint(JPH_SoftBodySharedSettings* settings, [NativeTypeName("const JPH_SoftRodStretchShear *")] JPH_SoftRodStretchShear* rod);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_GetRodStretchShearConstraintCount"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_SoftBodySharedSettings_GetRodStretchShearConstraintCount([NativeTypeName("const JPH_SoftBodySharedSettings *")] JPH_SoftBodySharedSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_GetRodStretchShearConstraint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SoftBodySharedSettings_GetRodStretchShearConstraint([NativeTypeName("const JPH_SoftBodySharedSettings *")] JPH_SoftBodySharedSettings* settings, [NativeTypeName("uint32_t")] uint index, JPH_SoftRodStretchShear* outRod);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_AddRodBendTwistConstraint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodySharedSettings_AddRodBendTwistConstraint(JPH_SoftBodySharedSettings* settings, [NativeTypeName("const JPH_SoftRodBendTwist *")] JPH_SoftRodBendTwist* rod);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_GetRodBendTwistConstraintCount"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_SoftBodySharedSettings_GetRodBendTwistConstraintCount([NativeTypeName("const JPH_SoftBodySharedSettings *")] JPH_SoftBodySharedSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodySharedSettings_GetRodBendTwistConstraint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SoftBodySharedSettings_GetRodBendTwistConstraint([NativeTypeName("const JPH_SoftBodySharedSettings *")] JPH_SoftBodySharedSettings* settings, [NativeTypeName("uint32_t")] uint index, JPH_SoftRodBendTwist* outRod);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_SoftBodyCreationSettings* JPH_SoftBodyCreationSettings_Create();

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_Create2"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_SoftBodyCreationSettings* JPH_SoftBodyCreationSettings_Create2([NativeTypeName("const JPH_SoftBodySharedSettings *")] JPH_SoftBodySharedSettings* settings, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* position, [NativeTypeName("const JPH_Quat *")] JPH_Quat* rotation, [NativeTypeName("JPH_ObjectLayer")] uint objectLayer);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodyCreationSettings_Destroy(JPH_SoftBodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_GetSettings"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_SoftBodySharedSettings *")]
    public static extern JPH_SoftBodySharedSettings* JPH_SoftBodyCreationSettings_GetSettings([NativeTypeName("const JPH_SoftBodyCreationSettings *")] JPH_SoftBodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_SetSettings"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodyCreationSettings_SetSettings(JPH_SoftBodyCreationSettings* settings, [NativeTypeName("const JPH_SoftBodySharedSettings *")] JPH_SoftBodySharedSettings* sharedSettings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_GetPosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodyCreationSettings_GetPosition(JPH_SoftBodyCreationSettings* settings, [NativeTypeName("JPH_RVec3 *")] JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_SetPosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodyCreationSettings_SetPosition(JPH_SoftBodyCreationSettings* settings, [NativeTypeName("const JPH_RVec3 *")] JPH_Vec3* value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_GetRotation"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodyCreationSettings_GetRotation(JPH_SoftBodyCreationSettings* settings, JPH_Quat* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_SetRotation"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodyCreationSettings_SetRotation(JPH_SoftBodyCreationSettings* settings, [NativeTypeName("const JPH_Quat *")] JPH_Quat* value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_GetUserData"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint64_t")]
    public static extern ulong JPH_SoftBodyCreationSettings_GetUserData([NativeTypeName("const JPH_SoftBodyCreationSettings *")] JPH_SoftBodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_SetUserData"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodyCreationSettings_SetUserData(JPH_SoftBodyCreationSettings* settings, [NativeTypeName("uint64_t")] ulong userData);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_GetObjectLayer"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("JPH_ObjectLayer")]
    public static extern uint JPH_SoftBodyCreationSettings_GetObjectLayer([NativeTypeName("const JPH_SoftBodyCreationSettings *")] JPH_SoftBodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_SetObjectLayer"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodyCreationSettings_SetObjectLayer(JPH_SoftBodyCreationSettings* settings, [NativeTypeName("JPH_ObjectLayer")] uint value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_GetCollisionGroup"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodyCreationSettings_GetCollisionGroup([NativeTypeName("const JPH_SoftBodyCreationSettings *")] JPH_SoftBodyCreationSettings* settings, JPH_CollisionGroup* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_SetCollisionGroup"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodyCreationSettings_SetCollisionGroup(JPH_SoftBodyCreationSettings* settings, [NativeTypeName("const JPH_CollisionGroup *")] JPH_CollisionGroup* group);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_GetNumIterations"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_SoftBodyCreationSettings_GetNumIterations([NativeTypeName("const JPH_SoftBodyCreationSettings *")] JPH_SoftBodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_SetNumIterations"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodyCreationSettings_SetNumIterations(JPH_SoftBodyCreationSettings* settings, [NativeTypeName("uint32_t")] uint iterations);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_GetLinearDamping"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_SoftBodyCreationSettings_GetLinearDamping([NativeTypeName("const JPH_SoftBodyCreationSettings *")] JPH_SoftBodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_SetLinearDamping"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodyCreationSettings_SetLinearDamping(JPH_SoftBodyCreationSettings* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_GetMaxLinearVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_SoftBodyCreationSettings_GetMaxLinearVelocity([NativeTypeName("const JPH_SoftBodyCreationSettings *")] JPH_SoftBodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_SetMaxLinearVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodyCreationSettings_SetMaxLinearVelocity(JPH_SoftBodyCreationSettings* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_GetRestitution"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_SoftBodyCreationSettings_GetRestitution([NativeTypeName("const JPH_SoftBodyCreationSettings *")] JPH_SoftBodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_SetRestitution"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodyCreationSettings_SetRestitution(JPH_SoftBodyCreationSettings* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_GetFriction"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_SoftBodyCreationSettings_GetFriction([NativeTypeName("const JPH_SoftBodyCreationSettings *")] JPH_SoftBodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_SetFriction"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodyCreationSettings_SetFriction(JPH_SoftBodyCreationSettings* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_GetPressure"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_SoftBodyCreationSettings_GetPressure([NativeTypeName("const JPH_SoftBodyCreationSettings *")] JPH_SoftBodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_SetPressure"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodyCreationSettings_SetPressure(JPH_SoftBodyCreationSettings* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_GetGravityFactor"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_SoftBodyCreationSettings_GetGravityFactor([NativeTypeName("const JPH_SoftBodyCreationSettings *")] JPH_SoftBodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_SetGravityFactor"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodyCreationSettings_SetGravityFactor(JPH_SoftBodyCreationSettings* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_GetVertexRadius"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_SoftBodyCreationSettings_GetVertexRadius([NativeTypeName("const JPH_SoftBodyCreationSettings *")] JPH_SoftBodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_SetVertexRadius"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodyCreationSettings_SetVertexRadius(JPH_SoftBodyCreationSettings* settings, float value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_GetUpdatePosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SoftBodyCreationSettings_GetUpdatePosition([NativeTypeName("const JPH_SoftBodyCreationSettings *")] JPH_SoftBodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_SetUpdatePosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodyCreationSettings_SetUpdatePosition(JPH_SoftBodyCreationSettings* settings, [NativeTypeName("_Bool")] bool value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_GetMakeRotationIdentity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SoftBodyCreationSettings_GetMakeRotationIdentity([NativeTypeName("const JPH_SoftBodyCreationSettings *")] JPH_SoftBodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_SetMakeRotationIdentity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodyCreationSettings_SetMakeRotationIdentity(JPH_SoftBodyCreationSettings* settings, [NativeTypeName("_Bool")] bool value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_GetAllowSleeping"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SoftBodyCreationSettings_GetAllowSleeping([NativeTypeName("const JPH_SoftBodyCreationSettings *")] JPH_SoftBodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_SetAllowSleeping"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodyCreationSettings_SetAllowSleeping(JPH_SoftBodyCreationSettings* settings, [NativeTypeName("_Bool")] bool value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_GetFacesDoubleSided"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SoftBodyCreationSettings_GetFacesDoubleSided([NativeTypeName("const JPH_SoftBodyCreationSettings *")] JPH_SoftBodyCreationSettings* settings);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyCreationSettings_SetFacesDoubleSided"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodyCreationSettings_SetFacesDoubleSided(JPH_SoftBodyCreationSettings* settings, [NativeTypeName("_Bool")] bool value);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_Body_GetSoftBodyMotionProperties"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_SoftBodyMotionProperties* JPH_Body_GetSoftBodyMotionProperties(JPH_Body* body);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyMotionProperties_GetSettings"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("const JPH_SoftBodySharedSettings *")]
    public static extern JPH_SoftBodySharedSettings* JPH_SoftBodyMotionProperties_GetSettings([NativeTypeName("const JPH_SoftBodyMotionProperties *")] JPH_SoftBodyMotionProperties* properties);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyMotionProperties_GetVertexCount"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_SoftBodyMotionProperties_GetVertexCount([NativeTypeName("const JPH_SoftBodyMotionProperties *")] JPH_SoftBodyMotionProperties* properties);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyMotionProperties_GetVertex"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SoftBodyMotionProperties_GetVertex([NativeTypeName("const JPH_SoftBodyMotionProperties *")] JPH_SoftBodyMotionProperties* properties, [NativeTypeName("uint32_t")] uint index, JPH_SoftBodyVertex* outVertex);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyMotionProperties_GetVertexPosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SoftBodyMotionProperties_GetVertexPosition([NativeTypeName("const JPH_SoftBodyMotionProperties *")] JPH_SoftBodyMotionProperties* properties, [NativeTypeName("uint32_t")] uint index, JPH_Vec3* outPosition);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyMotionProperties_GetVertexVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SoftBodyMotionProperties_GetVertexVelocity([NativeTypeName("const JPH_SoftBodyMotionProperties *")] JPH_SoftBodyMotionProperties* properties, [NativeTypeName("uint32_t")] uint index, JPH_Vec3* outVelocity);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyMotionProperties_SetVertexVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SoftBodyMotionProperties_SetVertexVelocity(JPH_SoftBodyMotionProperties* properties, [NativeTypeName("uint32_t")] uint index, [NativeTypeName("const JPH_Vec3 *")] JPH_Vec3* velocity);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyMotionProperties_GetVertexInvMass"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SoftBodyMotionProperties_GetVertexInvMass([NativeTypeName("const JPH_SoftBodyMotionProperties *")] JPH_SoftBodyMotionProperties* properties, [NativeTypeName("uint32_t")] uint index, float* outInvMass);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyMotionProperties_SetVertexInvMass"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SoftBodyMotionProperties_SetVertexInvMass(JPH_SoftBodyMotionProperties* properties, [NativeTypeName("uint32_t")] uint index, float invMass);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyMotionProperties_GetVertexPositions"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodyMotionProperties_GetVertexPositions([NativeTypeName("const JPH_SoftBodyMotionProperties *")] JPH_SoftBodyMotionProperties* properties, JPH_Vec3* outPositions, [NativeTypeName("uint32_t")] uint capacity, [NativeTypeName("uint32_t *")] uint* outCount);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyMotionProperties_GetFaceCount"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_SoftBodyMotionProperties_GetFaceCount([NativeTypeName("const JPH_SoftBodyMotionProperties *")] JPH_SoftBodyMotionProperties* properties);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyMotionProperties_GetFace"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SoftBodyMotionProperties_GetFace([NativeTypeName("const JPH_SoftBodyMotionProperties *")] JPH_SoftBodyMotionProperties* properties, [NativeTypeName("uint32_t")] uint index, JPH_SoftFace* outFace);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyMotionProperties_GetNumIterations"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_SoftBodyMotionProperties_GetNumIterations([NativeTypeName("const JPH_SoftBodyMotionProperties *")] JPH_SoftBodyMotionProperties* properties);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyMotionProperties_SetNumIterations"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodyMotionProperties_SetNumIterations(JPH_SoftBodyMotionProperties* properties, [NativeTypeName("uint32_t")] uint iterations);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyMotionProperties_GetPressure"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_SoftBodyMotionProperties_GetPressure([NativeTypeName("const JPH_SoftBodyMotionProperties *")] JPH_SoftBodyMotionProperties* properties);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyMotionProperties_SetPressure"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodyMotionProperties_SetPressure(JPH_SoftBodyMotionProperties* properties, float pressure);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyMotionProperties_GetUpdatePosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SoftBodyMotionProperties_GetUpdatePosition([NativeTypeName("const JPH_SoftBodyMotionProperties *")] JPH_SoftBodyMotionProperties* properties);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyMotionProperties_SetUpdatePosition"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodyMotionProperties_SetUpdatePosition(JPH_SoftBodyMotionProperties* properties, [NativeTypeName("_Bool")] bool updatePosition);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyMotionProperties_GetFacesDoubleSided"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SoftBodyMotionProperties_GetFacesDoubleSided([NativeTypeName("const JPH_SoftBodyMotionProperties *")] JPH_SoftBodyMotionProperties* properties);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyMotionProperties_SetFacesDoubleSided"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodyMotionProperties_SetFacesDoubleSided(JPH_SoftBodyMotionProperties* properties, [NativeTypeName("_Bool")] bool facesDoubleSided);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyMotionProperties_GetEnableSkinConstraints"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SoftBodyMotionProperties_GetEnableSkinConstraints([NativeTypeName("const JPH_SoftBodyMotionProperties *")] JPH_SoftBodyMotionProperties* properties);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyMotionProperties_SetEnableSkinConstraints"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodyMotionProperties_SetEnableSkinConstraints(JPH_SoftBodyMotionProperties* properties, [NativeTypeName("_Bool")] bool enabled);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyMotionProperties_GetSkinnedMaxDistanceMultiplier"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_SoftBodyMotionProperties_GetSkinnedMaxDistanceMultiplier([NativeTypeName("const JPH_SoftBodyMotionProperties *")] JPH_SoftBodyMotionProperties* properties);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyMotionProperties_SetSkinnedMaxDistanceMultiplier"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodyMotionProperties_SetSkinnedMaxDistanceMultiplier(JPH_SoftBodyMotionProperties* properties, float multiplier);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyMotionProperties_GetVertexRadius"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_SoftBodyMotionProperties_GetVertexRadius([NativeTypeName("const JPH_SoftBodyMotionProperties *")] JPH_SoftBodyMotionProperties* properties);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyMotionProperties_SetVertexRadius"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodyMotionProperties_SetVertexRadius(JPH_SoftBodyMotionProperties* properties, float radius);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyMotionProperties_GetLocalBounds"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodyMotionProperties_GetLocalBounds([NativeTypeName("const JPH_SoftBodyMotionProperties *")] JPH_SoftBodyMotionProperties* properties, JPH_AABox* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyMotionProperties_GetVolume"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern float JPH_SoftBodyMotionProperties_GetVolume([NativeTypeName("const JPH_SoftBodyMotionProperties *")] JPH_SoftBodyMotionProperties* properties);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyMotionProperties_CalculateMassAndInertia"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodyMotionProperties_CalculateMassAndInertia(JPH_SoftBodyMotionProperties* properties);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyMotionProperties_GetRodCount"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_SoftBodyMotionProperties_GetRodCount([NativeTypeName("const JPH_SoftBodyMotionProperties *")] JPH_SoftBodyMotionProperties* properties);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyMotionProperties_GetRodRotation"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SoftBodyMotionProperties_GetRodRotation([NativeTypeName("const JPH_SoftBodyMotionProperties *")] JPH_SoftBodyMotionProperties* properties, [NativeTypeName("uint32_t")] uint index, JPH_Quat* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyMotionProperties_GetRodAngularVelocity"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SoftBodyMotionProperties_GetRodAngularVelocity([NativeTypeName("const JPH_SoftBodyMotionProperties *")] JPH_SoftBodyMotionProperties* properties, [NativeTypeName("uint32_t")] uint index, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyMotionProperties_SkinVertices"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodyMotionProperties_SkinVertices(JPH_SoftBodyMotionProperties* properties, [NativeTypeName("const JPH_RMat4 *")] JPH_Mat4* centerOfMassTransform, [NativeTypeName("const JPH_Mat4 *")] JPH_Mat4* jointMatrices, [NativeTypeName("uint32_t")] uint jointCount, [NativeTypeName("_Bool")] bool hardSkinAll, JPH_TempAllocator* tempAllocator);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyMotionProperties_CustomUpdate"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodyMotionProperties_CustomUpdate(JPH_SoftBodyMotionProperties* properties, float deltaTime, JPH_Body* body, JPH_PhysicsSystem* system);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyManifold_GetVertexCount"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_SoftBodyManifold_GetVertexCount([NativeTypeName("const JPH_SoftBodyManifold *")] JPH_SoftBodyManifold* manifold);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyManifold_GetVertex"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SoftBodyManifold_GetVertex([NativeTypeName("const JPH_SoftBodyManifold *")] JPH_SoftBodyManifold* manifold, [NativeTypeName("uint32_t")] uint index, JPH_SoftBodyVertex* outVertex);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyManifold_HasContact"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SoftBodyManifold_HasContact([NativeTypeName("const JPH_SoftBodyManifold *")] JPH_SoftBodyManifold* manifold, [NativeTypeName("uint32_t")] uint index);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyManifold_GetLocalContactPoint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SoftBodyManifold_GetLocalContactPoint([NativeTypeName("const JPH_SoftBodyManifold *")] JPH_SoftBodyManifold* manifold, [NativeTypeName("uint32_t")] uint index, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyManifold_GetWorldContactPoint"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SoftBodyManifold_GetWorldContactPoint([NativeTypeName("const JPH_SoftBodyManifold *")] JPH_SoftBodyManifold* manifold, [NativeTypeName("const JPH_Body *")] JPH_Body* softBody, [NativeTypeName("uint32_t")] uint index, [NativeTypeName("JPH_RVec3 *")] JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyManifold_GetContactNormal"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SoftBodyManifold_GetContactNormal([NativeTypeName("const JPH_SoftBodyManifold *")] JPH_SoftBodyManifold* manifold, [NativeTypeName("uint32_t")] uint index, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyManifold_GetWorldContactNormal"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("_Bool")]
    public static extern bool JPH_SoftBodyManifold_GetWorldContactNormal([NativeTypeName("const JPH_SoftBodyManifold *")] JPH_SoftBodyManifold* manifold, [NativeTypeName("const JPH_Body *")] JPH_Body* softBody, [NativeTypeName("uint32_t")] uint index, JPH_Vec3* result);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyManifold_GetContactBodyID"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("JPH_BodyID")]
    public static extern uint JPH_SoftBodyManifold_GetContactBodyID([NativeTypeName("const JPH_SoftBodyManifold *")] JPH_SoftBodyManifold* manifold, [NativeTypeName("uint32_t")] uint index);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyManifold_GetSensorContactCount"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("uint32_t")]
    public static extern uint JPH_SoftBodyManifold_GetSensorContactCount([NativeTypeName("const JPH_SoftBodyManifold *")] JPH_SoftBodyManifold* manifold);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyManifold_GetSensorContactBodyID"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: NativeTypeName("JPH_BodyID")]
    public static extern uint JPH_SoftBodyManifold_GetSensorContactBodyID([NativeTypeName("const JPH_SoftBodyManifold *")] JPH_SoftBodyManifold* manifold, [NativeTypeName("uint32_t")] uint index);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyContactListener_SetProcs"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodyContactListener_SetProcs([NativeTypeName("const JPH_SoftBodyContactListener_Procs *")] JPH_SoftBodyContactListener_Procs* procs);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyContactListener_Create"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern JPH_SoftBodyContactListener* JPH_SoftBodyContactListener_Create(void* userData);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_SoftBodyContactListener_Destroy"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_SoftBodyContactListener_Destroy(JPH_SoftBodyContactListener* listener);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_PhysicsSystem_SetSoftBodyContactListener"]/*' />
    [DllImport("joltc", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void JPH_PhysicsSystem_SetSoftBodyContactListener(JPH_PhysicsSystem* system, JPH_SoftBodyContactListener* listener);

    /// <include file='Api.xml' path='doc/member[@name="Api.JOLT_C_H_"]/*' />
    [NativeTypeName("#define JOLT_C_H_ 1")]
    public const int JOLT_C_H_ = 1;

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DEFAULT_COLLISION_TOLERANCE"]/*' />
    [NativeTypeName("#define JPH_DEFAULT_COLLISION_TOLERANCE (1.0e-4f)")]
    public const float JPH_DEFAULT_COLLISION_TOLERANCE = (1.0e-4f);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DEFAULT_PENETRATION_TOLERANCE"]/*' />
    [NativeTypeName("#define JPH_DEFAULT_PENETRATION_TOLERANCE (1.0e-4f)")]
    public const float JPH_DEFAULT_PENETRATION_TOLERANCE = (1.0e-4f);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_DEFAULT_CONVEX_RADIUS"]/*' />
    [NativeTypeName("#define JPH_DEFAULT_CONVEX_RADIUS (0.05f)")]
    public const float JPH_DEFAULT_CONVEX_RADIUS = (0.05f);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_CAPSULE_PROJECTION_SLOP"]/*' />
    [NativeTypeName("#define JPH_CAPSULE_PROJECTION_SLOP (0.02f)")]
    public const float JPH_CAPSULE_PROJECTION_SLOP = (0.02f);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MAX_PHYSICS_JOBS"]/*' />
    [NativeTypeName("#define JPH_MAX_PHYSICS_JOBS (2048)")]
    public const int JPH_MAX_PHYSICS_JOBS = (2048);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_MAX_PHYSICS_BARRIERS"]/*' />
    [NativeTypeName("#define JPH_MAX_PHYSICS_BARRIERS (8)")]
    public const int JPH_MAX_PHYSICS_BARRIERS = (8);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_INVALID_COLLISION_GROUP_ID"]/*' />
    [NativeTypeName("#define JPH_INVALID_COLLISION_GROUP_ID (~0U)")]
    public const uint JPH_INVALID_COLLISION_GROUP_ID = (~0U);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_INVALID_COLLISION_SUBGROUP_ID"]/*' />
    [NativeTypeName("#define JPH_INVALID_COLLISION_SUBGROUP_ID (~0U)")]
    public const uint JPH_INVALID_COLLISION_SUBGROUP_ID = (~0U);

    /// <include file='Api.xml' path='doc/member[@name="Api.JPH_M_PI"]/*' />
    [NativeTypeName("#define JPH_M_PI (3.14159265358979323846f)")]
    public const float JPH_M_PI = (3.14159265358979323846f);
}
