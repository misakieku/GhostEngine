using Ghost.Engine.Components;
using Ghost.Engine.Physics;
using Ghost.Engine.Systems;
using Ghost.Entities;
using Misaki.HighPerformance.Jobs;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.UnitTest.Physics;

[TestClass]
[DoNotParallelize]
public class JoltPhysicsIntegrationTests
{
    private JobScheduler _scheduler = null!;
    private World _world = null!;
    private PhysicsService _physics = null!;

    [TestInitialize]
    public void Setup()
    {
        var desc = new JobSchedulerDesc
        {
            ThreadCount = Math.Max(2, Environment.ProcessorCount - 2),
            DependencyChainCapacity = 1024,
            ThreadPriority = ThreadPriority.Normal,
        };
        _scheduler = new JobScheduler(in desc);
        _world = World.Create(_scheduler, 128);
        _physics = new PhysicsService(_scheduler);
        _physics.RegisterWorld(_world, PhysicsConfig.Default);
        _world.AddService(_physics);
        AddPhysicsSystems(_world);
        _world.SystemManager.InitializeAll();
    }

    private static void AddPhysicsSystems(World world)
    {
        var group = new SystemGroup(parallelize: false);
        group.AddSystem<PhysicsCleanupSystem>();
        group.AddSystem<PhysicsBuildSystem>();
        group.AddSystem<PhysicsStepSystem>();
        world.SystemManager.AddSystem(group);
    }

    [TestCleanup]
    public void Cleanup()
    {
        _world.SystemManager.CleanupAll();
        _world.Dispose();
        _physics.Dispose();
        _scheduler.Dispose();
    }

    private void StepFrames(int count, float dt = 1.0f / 60.0f)
    {
        for (var i = 0; i < count; i++)
        {
            var time = new TimeData
            {
                FrameIndex = i,
                DeltaTime = dt,
                ElapsedTime = i * dt,
            };
            _world.SystemManager.UpdateAll(time);
            _world.PlaybackEntityCommandBuffers();
        }
    }

    private Entity CreateFloor(float y = -0.5f, float halfHeight = 0.5f, uint layer = PhysicsLayer.Static)
    {
        return _world.EntityManager.CreateEntity(
            LocalTransform.FromPosition(new float3(0.0f, y, 0.0f)),
            PhysicsCollider.Box(new float3(50.0f, halfHeight, 50.0f), layer: layer),
            default(StaticTransform));
    }

    [TestMethod]
    public void Lifecycle_CreatesAndCleansUpBodyHandles()
    {
        var em = _world.EntityManager;
        var floor = CreateFloor();
        var box = em.CreateEntity(
            LocalTransform.FromPosition(new float3(0.0f, 3.0f, 0.0f)),
            PhysicsCollider.Box(new float3(0.5f, 0.5f, 0.5f), layer: PhysicsLayer.Dynamic),
            PhysicsBody.Dynamic(mass: 1.0f));

        // First frame builds bodies and attaches cleanup refs via ECB playback.
        StepFrames(1);

        Assert.IsTrue(em.HasComponent<PhysicsBodyRef>(floor));
        Assert.IsTrue(em.HasComponent<PhysicsBodyRef>(box));
        Assert.IsTrue(em.GetComponent<PhysicsBodyRef>(box).IsValid);

        // Removing collider triggers PhysicsCleanupSystem to destroy the body and strip PhysicsBodyRef.
        em.RemoveComponent<PhysicsCollider>(box);
        StepFrames(1);

        Assert.IsFalse(em.HasComponent<PhysicsBodyRef>(box));

        // Destroying entity with cleanup component keeps it alive until cleanup removes the ref.
        em.DestroyEntity(floor);
        StepFrames(1);

        Assert.IsFalse(em.Exists(floor));
    }

    [TestMethod]
    public void DynamicBox_FallsAndSettlesOnStaticFloor()
    {
        var em = _world.EntityManager;
        CreateFloor(y: -0.5f, halfHeight: 0.5f); // Top surface at Y = 0.0.
        var box = em.CreateEntity(
            LocalTransform.FromPosition(new float3(0.0f, 5.0f, 0.0f)),
            PhysicsCollider.Box(new float3(0.5f, 0.5f, 0.5f), layer: PhysicsLayer.Dynamic),
            PhysicsBody.Dynamic(mass: 2.0f),
            new PhysicsVelocity());

        // Frame 1 registers bodies; subsequent frames simulate.
        StepFrames(120);

        var finalPos = em.GetComponent<LocalTransform>(box).position;
        Assert.IsLessThan(0.08f, MathF.Abs(finalPos.y - 0.5f), $"Expected box resting near Y=0.5, got {finalPos.y}");
    }

    [TestMethod]
    public void Events_ReportsSolidContactsAndTriggerEnters()
    {
        var em = _world.EntityManager;
        var floor = CreateFloor(y: -0.5f, halfHeight: 0.5f);
        var box = em.CreateEntity(
            LocalTransform.FromPosition(new float3(0.0f, 2.0f, 0.0f)),
            PhysicsCollider.Box(new float3(0.5f, 0.5f, 0.5f), layer: PhysicsLayer.Dynamic),
            PhysicsBody.Dynamic(mass: 1.0f));
        var trigger = em.CreateEntity(
            LocalTransform.FromPosition(new float3(0.0f, 0.5f, 0.0f)),
            PhysicsCollider.Box(new float3(2.0f, 0.5f, 2.0f), layer: PhysicsLayer.Trigger, isTrigger: true),
            default(StaticTransform));

        StepFrames(1); // Register all bodies.

        var sawContactAdded = false;
        var sawTriggerEnter = false;
        for (var i = 0; i < 90; i++)
        {
            StepFrames(1);

            foreach (ref readonly var c in _physics.GetContactEvents(_world))
            {
                if (c.type == ContactEventType.Added &&
                    ((c.entityA == box && c.entityB == floor) || (c.entityA == floor && c.entityB == box)))
                {
                    sawContactAdded = true;
                }
            }

            foreach (ref readonly var t in _physics.GetTriggerEvents(_world))
            {
                if (t.type == TriggerEventType.Enter && t.triggerEntity == trigger && t.otherEntity == box)
                {
                    sawTriggerEnter = true;
                }
            }

            if (sawContactAdded && sawTriggerEnter)
            {
                break;
            }
        }

        Assert.IsTrue(sawContactAdded, "Expected ContactEventType.Added between box and floor.");
        Assert.IsTrue(sawTriggerEnter, "Expected TriggerEventType.Enter between trigger and box.");
    }

    [TestMethod]
    public void Queries_RayCastAndOverlapRespectMaskAndIgnoreEntity()
    {
        var em = _world.EntityManager;
        var near = em.CreateEntity(
            LocalTransform.FromPosition(new float3(0.0f, 0.0f, 3.0f)),
            PhysicsCollider.Box(new float3(0.5f, 0.5f, 0.5f), layer: PhysicsLayer.Dynamic),
            default(StaticTransform));
        var far = em.CreateEntity(
            LocalTransform.FromPosition(new float3(0.0f, 0.0f, 7.0f)),
            PhysicsCollider.Box(new float3(0.5f, 0.5f, 0.5f), layer: PhysicsLayer.Default),
            default(StaticTransform));

        StepFrames(1);

        var hitNear = _physics.RayCast(_world, float3.zero, new float3(0.0f, 0.0f, 1.0f), 20.0f, out var hit);
        Assert.IsTrue(hitNear);
        Assert.AreEqual(near, hit.entity);
        Assert.IsLessThan(0.05f, MathF.Abs(hit.position.z - 2.5f), $"Expected hit near Z=2.5, got {hit.position.z}");

        // Ignore near entity -> should hit far entity.
        var hitFarIgnore = _physics.RayCast(_world, float3.zero, new float3(0.0f, 0.0f, 1.0f), 20.0f, out var hit2, ignoreEntity: near);
        Assert.IsTrue(hitFarIgnore);
        Assert.AreEqual(far, hit2.entity);

        // Layer mask excludes Dynamic (near) -> should hit Default (far).
        var hitFarMask = _physics.RayCast(_world, float3.zero, new float3(0.0f, 0.0f, 1.0f), 20.0f, out var hit3, layerMask: PhysicsLayer.MaskOf(PhysicsLayer.Default));
        Assert.IsTrue(hitFarMask);
        Assert.AreEqual(far, hit3.entity);

        // RayCastAll hits both.
        Span<RayHit> allHits = stackalloc RayHit[8];
        var hitCount = _physics.RayCastAll(_world, float3.zero, new float3(0.0f, 0.0f, 1.0f), 20.0f, allHits);
        Assert.AreEqual(2, hitCount);

        // OverlapSphere around near.
        Span<Entity> overlaps = stackalloc Entity[8];
        var overlapCount = _physics.OverlapSphere(_world, new float3(0.0f, 0.0f, 3.0f), 1.0f, overlaps);
        Assert.AreEqual(1, overlapCount);
        Assert.AreEqual(near, overlaps[0]);
    }

    [TestMethod]
    public void CharacterController_MovesOnFloorDetectsGroundAndStopsAtWall()
    {
        var em = _world.EntityManager;
        CreateFloor(y: -0.5f, halfHeight: 0.5f);
        em.CreateEntity(
            LocalTransform.FromPosition(new float3(3.0f, 1.5f, 0.0f)),
            PhysicsCollider.Box(new float3(0.5f, 1.5f, 5.0f), layer: PhysicsLayer.Static),
            default(StaticTransform));

        var player = em.CreateEntity(
            LocalTransform.FromPosition(new float3(0.0f, 0.05f, 0.0f)),
            CharacterController.Default);

        StepFrames(1);
        Assert.IsTrue(em.HasComponent<PhysicsCharacterRef>(player));

        // Walk right toward the wall at X = 2.5 (box center 3.0 - halfExtent 0.5).
        em.GetComponent<CharacterController>(player).desiredVelocity = new float3(4.0f, -2.0f, 0.0f);
        StepFrames(90);

        var pos = em.GetComponent<LocalTransform>(player).position;
        var state = em.GetComponent<CharacterControllerState>(player);
        Assert.IsTrue(state.IsSupported, $"Expected character supported on floor, state={state.groundState}");
        Assert.IsTrue(pos.x > 1.0f && pos.x < 2.5f, $"Expected character blocked before wall at X=2.5, got X={pos.x}");
    }

    [TestMethod]
    public void SingleWorkerAndRepeatedTeardown_DoNotDeadlockOrCrash()
    {
        var singleDesc = new JobSchedulerDesc
        {
            ThreadCount = 1,
            DependencyChainCapacity = 64,
            ThreadPriority = ThreadPriority.Normal,
        };

        using var singleScheduler = new JobScheduler(in singleDesc);
        using var pw = new PhysicsService(singleScheduler);
        for (var iter = 0; iter < 5; iter++)
        {
            using var w = World.Create(singleScheduler, 32);
            var cfg = PhysicsConfig.Default;
            cfg.maxBodies = 256;
            cfg.maxBodyPairs = 256;
            cfg.maxContactConstraints = 256;
            cfg.tempAllocatorSizeBytes = 2 * 1024 * 1024;

            pw.RegisterWorld(w, in cfg);
            w.AddService(pw);
            AddPhysicsSystems(w);
            w.SystemManager.InitializeAll();

            w.EntityManager.CreateEntity(
                LocalTransform.FromPosition(new float3(0.0f, -0.5f, 0.0f)),
                PhysicsCollider.Box(new float3(10.0f, 0.5f, 10.0f), layer: PhysicsLayer.Static),
                default(StaticTransform));
            w.EntityManager.CreateEntity(
                LocalTransform.FromPosition(new float3(0.0f, 3.0f, 0.0f)),
                PhysicsCollider.Sphere(0.5f, layer: PhysicsLayer.Dynamic),
                PhysicsBody.Dynamic(mass: 1.0f));

            for (var f = 0; f < 10; f++)
            {
                w.SystemManager.UpdateAll(new TimeData { FrameIndex = f, DeltaTime = 1.0f / 60.0f, ElapsedTime = f / 60.0f });
                w.PlaybackEntityCommandBuffers();
            }

            w.SystemManager.CleanupAll();
        }
    }
}
