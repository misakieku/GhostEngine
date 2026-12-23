using Ghost.Jolt;
using Ghost.MicroTest.Core;
using Misaki.HighPerformance.Jobs;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghost.MicroTest;

internal unsafe class JoltBindingTest : ITest
{
    private struct JoltJob : IJob
    {
        public delegate* unmanaged[Cdecl]<void*, void> fn;
        public void* arg;

        public void Execute(ref readonly JobExecutionContext ctx)
        {
            fn(arg);
            Interlocked.Increment(ref s_completedJobCount);
        }
    }

    private static JobScheduler? s_scheduler;
    private static int s_queuedJobCount;
    private static int s_completedJobCount;
    private static int s_queuedBatchCount;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void QueueJob(void* context, delegate* unmanaged[Cdecl]<void*, void> job, void* arg)
    {
        Interlocked.Increment(ref s_queuedJobCount);
        var managedJob = new JoltJob { fn = job, arg = arg };
        s_scheduler!.Schedule(in managedJob, preferLocal: true, JobPriority.High);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void QueueJobs(void* context, delegate* unmanaged[Cdecl]<void*, void> job, void** args, uint count)
    {
        Interlocked.Increment(ref s_queuedBatchCount);
        for (var i = 0u; i < count; i++)
        {
            Interlocked.Increment(ref s_queuedJobCount);
            var managedJob = new JoltJob { fn = job, arg = args[i] };
            s_scheduler!.Schedule(in managedJob, preferLocal: true, JobPriority.High);
        }
    }

    public void Setup()
    {
        s_queuedJobCount = 0;
        s_completedJobCount = 0;
        s_queuedBatchCount = 0;
        s_scheduler = new JobScheduler(new JobSchedulerDesc
        {
            ThreadCount = Math.Max(1, Environment.ProcessorCount - 2),
            DependencyChainCapacity = 1024,
            ThreadPriority = ThreadPriority.Normal,
        });
    }

    public void Run()
    {
        Api.JPH_RegisterDefaultAllocator();
        Api.JPH_CreateFactory();
        Api.JPH_RegisterTypes();

        var bpInterface = Api.JPH_BroadPhaseLayerInterfaceTable_Create(2, 2);
        Api.JPH_BroadPhaseLayerInterfaceTable_MapObjectToBroadPhaseLayer(bpInterface, 0, 0);
        Api.JPH_BroadPhaseLayerInterfaceTable_MapObjectToBroadPhaseLayer(bpInterface, 1, 1);

        var objPairFilter = Api.JPH_ObjectLayerPairFilterTable_Create(2);
        Api.JPH_ObjectLayerPairFilterTable_EnableCollision(objPairFilter, 0, 1);
        Api.JPH_ObjectLayerPairFilterTable_EnableCollision(objPairFilter, 1, 1);

        var objVsBpFilter = Api.JPH_ObjectVsBroadPhaseLayerFilterTable_Create(bpInterface, 2, objPairFilter, 2);

        var systemSettings = new JPH_PhysicsSystemSettings
        {
            maxBodies = 1024,
            numBodyMutexes = 0,
            maxBodyPairs = 1024,
            maxContactConstraints = 1024,
            broadPhaseLayerInterface = bpInterface,
            objectLayerPairFilter = objPairFilter,
            objectVsBroadPhaseLayerFilter = objVsBpFilter,
        };

        var physicsSystem = Api.JPH_PhysicsSystem_Create(&systemSettings);
        var tempAllocator = Api.JPH_TempAllocatorImpl_Create(10 * 1024 * 1024);

        var jobConfig = new JPH_JobSystemConfig
        {
            context = null,
            queueJob = &QueueJob,
            queueJobs = &QueueJobs,
            maxConcurrency = (uint)s_scheduler!.WorkerCount,
            maxBarriers = 8,
        };

        var jobSystem = Api.JPH_JobSystemCallback_Create(&jobConfig);
        var bodyInterface = Api.JPH_PhysicsSystem_GetBodyInterface(physicsSystem);

        var floorHalfExtent = new JPH_Vec3 { x = 50.0f, y = 1.0f, z = 50.0f };
        var floorPos = new JPH_Vec3 { x = 0.0f, y = -1.0f, z = 0.0f };
        var identityRot = new JPH_Quat { x = 0.0f, y = 0.0f, z = 0.0f, w = 1.0f };
        var floorShape = Api.JPH_BoxShape_Create(&floorHalfExtent, 0.05f);
        var floorSettings = Api.JPH_BodyCreationSettings_Create3((JPH_Shape*)floorShape, &floorPos, &identityRot, JPH_MotionType.JPH_MotionType_Static, 0);
        var floorId = Api.JPH_BodyInterface_CreateAndAddBody(bodyInterface, floorSettings, JPH_Activation.JPH_Activation_DontActivate);
        Api.JPH_BodyCreationSettings_Destroy(floorSettings);
        Api.JPH_Shape_Destroy((JPH_Shape*)floorShape);

        var spherePos = new JPH_Vec3 { x = 0.0f, y = 5.0f, z = 0.0f };
        var sphereShape = Api.JPH_SphereShape_Create(0.5f);
        var sphereSettings = Api.JPH_BodyCreationSettings_Create3((JPH_Shape*)sphereShape, &spherePos, &identityRot, JPH_MotionType.JPH_MotionType_Dynamic, 1);
        var sphereId = Api.JPH_BodyInterface_CreateAndAddBody(bodyInterface, sphereSettings, JPH_Activation.JPH_Activation_Activate);
        Api.JPH_BodyCreationSettings_Destroy(sphereSettings);
        Api.JPH_Shape_Destroy((JPH_Shape*)sphereShape);

        Api.JPH_PhysicsSystem_OptimizeBroadPhase(physicsSystem);

        for (var i = 0; i < 120; i++)
        {
            var err = Api.JPH_PhysicsSystem_Update(physicsSystem, 1.0f / 60.0f, 1, tempAllocator, jobSystem);
            if (err != JPH_PhysicsUpdateError.JPH_PhysicsUpdateError_None)
            {
                throw new InvalidOperationException($"JPH_PhysicsSystem_Update failed: {err}");
            }
        }

        JPH_Vec3 finalPos;
        Api.JPH_BodyInterface_GetPosition(bodyInterface, sphereId, &finalPos);
        Console.WriteLine($"Jolt smoke test: final sphere Y = {finalPos.y:F4}, queuedJobs = {s_queuedJobCount}, completedJobs = {s_completedJobCount}, queuedBatches = {s_queuedBatchCount}");

        if (MathF.Abs(finalPos.y - 0.5f) > 0.05f)
        {
            throw new InvalidOperationException($"Expected sphere resting near Y=0.5, got {finalPos.y}");
        }

        if (s_queuedJobCount == 0)
        {
            throw new InvalidOperationException("Expected Jolt JobSystemCallback to schedule jobs onto JobScheduler.");
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (Volatile.Read(ref s_completedJobCount) < Volatile.Read(ref s_queuedJobCount) && sw.ElapsedMilliseconds < 2000)
        {
            Thread.Yield();
        }

        Console.WriteLine($"After drain: queuedJobs = {s_queuedJobCount}, completedJobs = {s_completedJobCount}");

        Api.JPH_BodyInterface_RemoveAndDestroyBody(bodyInterface, sphereId);
        Api.JPH_BodyInterface_RemoveAndDestroyBody(bodyInterface, floorId);
        Api.JPH_JobSystem_Destroy(jobSystem);
        Api.JPH_TempAllocator_Destroy(tempAllocator);
        Api.JPH_PhysicsSystem_Destroy(physicsSystem);
        Api.JPH_UnregisterTypes();
        Api.JPH_DestroyFactory();
    }

    public void Cleanup()
    {
        s_scheduler?.Dispose();
        s_scheduler = null;
    }
}
