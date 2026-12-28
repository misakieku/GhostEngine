using Ghost.Core;
using Ghost.Engine.Systems;
using Ghost.Entities;
using Misaki.HighPerformance.Jobs;
using Misaki.HighPerformance.LowLevel.Buffer;

namespace Ghost.UnitTest.ECS;

[TestClass]
[DoNotParallelize]
public class SystemDAGTests
{
    private struct TestData : IComponentData
    {
        public int Value;
    }

    private static volatile int s_stage;
    private static volatile bool s_parallelRanA;
    private static volatile bool s_parallelRanB;
    private static volatile int s_chunkSum;

    private JobScheduler _scheduler = null!;
    private World _world = null!;

    [TestInitialize]
    public void Setup()
    {
        s_stage = 0;
        s_parallelRanA = false;
        s_parallelRanB = false;
        s_chunkSum = 0;

        var desc = new JobSchedulerDesc
        {
            ThreadCount = 4,
            DependencyChainCapacity = 128,
            ThreadPriority = ThreadPriority.Normal,
        };
        _scheduler = new JobScheduler(in desc);
        _world = World.Create(_scheduler, 128);
    }

    [TestCleanup]
    public void Cleanup()
    {
        _world.Dispose();
        _scheduler.Dispose();
    }

    private class Step1System : SystemBase
    {
        protected override void OnUpdate(scoped in SystemUpdateAPI systemAPI)
        {
            s_stage = 1;
        }
    }

    [UpdateAfter<Step1System>]
    private class Step2System : SystemBase
    {
        protected override void OnUpdate(scoped in SystemUpdateAPI systemAPI)
        {
            if (s_stage == 1)
            {
                s_stage = 2;
            }
        }
    }

    [UpdateAfter<Step2System>]
    private class Step3MainThreadSystem : SystemBase
    {
        protected override void OnUpdate(scoped in SystemUpdateAPI systemAPI)
        {
            if (s_stage == 2)
            {
                s_stage = 3;
            }
        }
    }

    private class TestSequentialGroup : SystemGroup
    {
        public TestSequentialGroup()
        {
            AddSystem<Step3MainThreadSystem>();
            AddSystem<Step1System>();
            AddSystem<Step2System>();
            SortSystems();
        }
    }

    [TestMethod]
    public void TestSystemGroup_TopologicalDAGExecution()
    {
        var group = new TestSequentialGroup();
        var api = new SystemAPI
        {
            World = _world,
        };

        var updateApi = new SystemUpdateAPI
        {
            World = _world,
        };

        group.Initialize(in api);
        group.Update(in updateApi);
        group.Cleanup(in api);

        Assert.AreEqual(3, s_stage);
    }

    private class ParallelSystemA : SystemBase
    {
        protected override void OnUpdate(scoped in SystemUpdateAPI systemAPI)
        {
            Thread.Sleep(10);
            s_parallelRanA = true;
        }
    }

    private class ParallelSystemB : SystemBase
    {
        protected override void OnUpdate(scoped in SystemUpdateAPI systemAPI)
        {
            Thread.Sleep(10);
            s_parallelRanB = true;
        }
    }

    private class TestParallelGroup : SystemGroup
    {
        public TestParallelGroup()
        {
            AddSystem<ParallelSystemA>();
            AddSystem<ParallelSystemB>();
            SortSystems();
        }
    }

    [TestMethod]
    public void TestSystemGroup_ParallelExecution()
    {
        var group = new TestParallelGroup();
        var api = new SystemAPI
        {
            World = _world,
        };

        var updateApi = new SystemUpdateAPI
        {
            World = _world,
        };

        group.Initialize(in api);
        group.Update(in updateApi);
        group.Cleanup(in api);

        Assert.IsTrue(s_parallelRanA);
        Assert.IsTrue(s_parallelRanB);
    }

    private struct AddChunkJob : IJobChunk
    {
        public readonly void Execute(ChunkView chunk, ref readonly JobExecutionContext ctx)
        {
            var data = chunk.GetComponentData<TestData>();
            for (var i = 0; i < chunk.EntityCount; i++)
            {
                Interlocked.Add(ref s_chunkSum, data[i].Value);
            }
        }
    }

    private class ParentChunkSystem : SystemBase
    {
        private Identifier<EntityQuery> _query;

        protected override void OnInitialize(scoped in SystemAPI systemAPI)
        {
            _query = QueryBuilder.New().WithAll<TestData>().Build(systemAPI.World);
        }

        protected override void OnUpdate(scoped in SystemUpdateAPI systemAPI)
        {
            ref var query = ref systemAPI.World.ComponentManager.GetEntityQueryReference(_query);
            var job = new AddChunkJob();
            // Schedule attached to SelfJobHandle without calling Wait()
            query.ScheduleChunkParallel(job, 1, parentJob: systemAPI.SelfJobHandle, forceSchedule: true);
        }
    }

    [UpdateAfter<ParentChunkSystem>]
    private class VerifyChunkSystem : SystemBase
    {
        public int ObservedSum;

        protected override void OnUpdate(scoped in SystemUpdateAPI systemAPI)
        {
            ObservedSum = s_chunkSum;
        }
    }

    private class SystemGroupWrapper : SystemGroup
    {
        public VerifyChunkSystem Verifier = new VerifyChunkSystem();

        public SystemGroupWrapper()
        {
            AddSystem<ParentChunkSystem>();
            AddSystem(Verifier);
            SortSystems();
        }
    }

    [TestMethod]
    public void TestSystemGroup_AttachedChildJobs()
    {
        using var scope = AllocationManager.CreateStackScope();
        using var set = new ComponentSet(scope.AllocationHandle, ComponentTypeID<TestData>.Value);

        var entities = new Entity[10];
        _world.EntityManager.CreateEntities(entities, set);
        for (var i = 0; i < entities.Length; i++)
        {
            _world.EntityManager.SetComponent(entities[i], new TestData { Value = 5 });
        }

        var group = new SystemGroupWrapper();
        var api = new SystemAPI
        {
            World = _world,
        };

        var updateApi = new SystemUpdateAPI
        {
            World = _world,
        };

        group.Initialize(in api);
        group.Update(in updateApi);
        group.Cleanup(in api);

        // 10 entities * 5 = 50. Verifier must observe 50 because it ran after ParentChunkSystem completed its attached chunks!
        Assert.AreEqual(50, s_chunkSum);
        Assert.AreEqual(50, group.Verifier.ObservedSum);
    }

    [TestMethod]
    public void TestRenderSystemGroup_SortsWithoutCycles()
    {
        var group = new RenderSystemGroup();
        new Ghost.Engine.RenderPipeline.GhostRenderPipelineSettings().AddSystemsToGroup(group);
        group.SortSystems();
        Assert.IsNotNull(group);
    }

    private struct OtherData : IComponentData
    {
    }

    private sealed class ConcurrentReaderA : SystemBase
    {
        public Barrier? SyncBarrier;
        public bool MetPartner;

        protected override void OnInitialize(scoped in SystemAPI systemAPI)
        {
            QueryBuilder.New().WithAll<TestData>().Build(systemAPI.World);
        }

        protected override void OnUpdate(scoped in SystemUpdateAPI systemAPI)
        {
            MetPartner = SyncBarrier!.SignalAndWait(TimeSpan.FromSeconds(2));
        }
    }

    private sealed class ConcurrentReaderB : SystemBase
    {
        public Barrier? SyncBarrier;
        public bool MetPartner;

        protected override void OnInitialize(scoped in SystemAPI systemAPI)
        {
            QueryBuilder.New().WithAll<TestData>().Build(systemAPI.World);
        }

        protected override void OnUpdate(scoped in SystemUpdateAPI systemAPI)
        {
            MetPartner = SyncBarrier!.SignalAndWait(TimeSpan.FromSeconds(2));
        }
    }

    [TestMethod]
    public void TestSystemGroup_ReadReadRunsConcurrently()
    {
        using var barrier = new Barrier(2);
        var readerA = new ConcurrentReaderA { SyncBarrier = barrier };
        var readerB = new ConcurrentReaderB { SyncBarrier = barrier };

        var group = new SystemGroup();
        group.AddSystem(readerA);
        group.AddSystem(readerB);

        var api = new SystemAPI { World = _world };
        var updateApi = new SystemUpdateAPI { World = _world };

        group.Initialize(in api);
        group.Update(in updateApi);
        group.Cleanup(in api);

        Assert.IsTrue(readerA.MetPartner);
        Assert.IsTrue(readerB.MetPartner);
        Assert.IsEmpty(group.GetCompiledDependencyIndices(typeof(ConcurrentReaderA)));
        Assert.IsEmpty(group.GetCompiledDependencyIndices(typeof(ConcurrentReaderB)));
    }

    private sealed class HazardWriter1 : SystemBase
    {
        public List<string> Log = null!;

        protected override void OnInitialize(scoped in SystemAPI systemAPI)
        {
            QueryBuilder.New().WithAllRW<TestData>().Build(systemAPI.World);
        }

        protected override void OnUpdate(scoped in SystemUpdateAPI systemAPI)
        {
            Log.Add("W1");
        }
    }

    private sealed class HazardReader : SystemBase
    {
        public List<string> Log = null!;

        protected override void OnInitialize(scoped in SystemAPI systemAPI)
        {
            QueryBuilder.New().WithAll<TestData>().Build(systemAPI.World);
        }

        protected override void OnUpdate(scoped in SystemUpdateAPI systemAPI)
        {
            Log.Add("R");
        }
    }

    private sealed class HazardWriter2 : SystemBase
    {
        public List<string> Log = null!;

        protected override void OnInitialize(scoped in SystemAPI systemAPI)
        {
            QueryBuilder.New().WithAllRW<TestData>().Build(systemAPI.World);
        }

        protected override void OnUpdate(scoped in SystemUpdateAPI systemAPI)
        {
            Log.Add("W2");
        }
    }

    [TestMethod]
    public void TestSystemGroup_AutoSerializesHazardsAndTransitivelyReduces()
    {
        var log = new List<string>();
        var group = new SystemGroup();
        group.AddSystem(new HazardWriter1 { Log = log });
        group.AddSystem(new HazardReader { Log = log });
        group.AddSystem(new HazardWriter2 { Log = log });

        var api = new SystemAPI { World = _world };
        var updateApi = new SystemUpdateAPI { World = _world };

        group.Initialize(in api);
        group.Update(in updateApi);
        group.Cleanup(in api);

        CollectionAssert.AreEqual(new[] { "W1", "R", "W2" }, log);
        CollectionAssert.AreEqual(Array.Empty<int>(), group.GetCompiledDependencyIndices(typeof(HazardWriter1)));
        CollectionAssert.AreEqual(new[] { 0 }, group.GetCompiledDependencyIndices(typeof(HazardReader)));
        // W2 must only depend on R (index 1); the redundant edge W1 -> W2 (index 0) must be reduced away.
        CollectionAssert.AreEqual(new[] { 1 }, group.GetCompiledDependencyIndices(typeof(HazardWriter2)));
    }

    private sealed class LookupReaderA : SystemBase
    {
        public ComponentLookup<TestData> Lookup;
        public Entity Target;
        public int Observed;

        protected override void OnInitialize(scoped in SystemAPI systemAPI)
        {
            Lookup = systemAPI.GetComponentLookup<TestData>();
        }

        protected override void OnUpdate(scoped in SystemUpdateAPI systemAPI)
        {
            Observed = Lookup.TryGet(Target, out var data) ? data.Value : -1;
        }
    }

    private sealed class LookupReaderB : SystemBase
    {
        public ComponentLookup<TestData> Lookup;

        protected override void OnInitialize(scoped in SystemAPI systemAPI)
        {
            Lookup = systemAPI.GetComponentLookup<TestData>();
        }
    }

    private sealed class LookupWriter : SystemBase
    {
        public ComponentLookupRW<TestData> Lookup;
        public Entity Target;

        protected override void OnInitialize(scoped in SystemAPI systemAPI)
        {
            Lookup = systemAPI.GetComponentLookupRW<TestData>();
        }

        protected override void OnUpdate(scoped in SystemUpdateAPI systemAPI)
        {
            Lookup.GetRef(Target).Value = 42;
        }
    }

    [TestMethod]
    public void TestSystemGroup_ComponentLookupConflictsWithWriterAndParallelizesWithReader()
    {
        var entity = _world.EntityManager.CreateEntity(new TestData { Value = 1 });
        var writer = new LookupWriter { Target = entity };
        var readerA = new LookupReaderA { Target = entity };
        var readerB = new LookupReaderB();

        var group = new SystemGroup();
        group.AddSystem(writer);
        group.AddSystem(readerA);
        group.AddSystem(readerB);

        var api = new SystemAPI { World = _world };
        var updateApi = new SystemUpdateAPI { World = _world };

        group.Initialize(in api);
        group.Update(in updateApi);
        group.Cleanup(in api);

        Assert.AreEqual(42, readerA.Observed);
        CollectionAssert.AreEqual(new[] { 0 }, group.GetCompiledDependencyIndices(typeof(LookupReaderA)));
        CollectionAssert.AreEqual(new[] { 0 }, group.GetCompiledDependencyIndices(typeof(LookupReaderB)));
    }

    private sealed class OptionalWriter : SystemBase
    {
        protected override void OnInitialize(scoped in SystemAPI systemAPI)
        {
            QueryBuilder.New().WithAll<OtherData>().WithOptionalRW<TestData>().Build(systemAPI.World);
        }
    }

    private sealed class OptionalReader : SystemBase
    {
        protected override void OnInitialize(scoped in SystemAPI systemAPI)
        {
            QueryBuilder.New().WithAll<OtherData>().WithOptional<TestData>().Build(systemAPI.World);
        }
    }

    [TestMethod]
    public void TestSystemGroup_OptionalAccessTriggersHazard()
    {
        var group = new SystemGroup();
        group.AddSystem(new OptionalWriter());
        group.AddSystem(new OptionalReader());

        var api = new SystemAPI { World = _world };
        group.Initialize(in api);
        group.Cleanup(in api);

        CollectionAssert.AreEqual(new[] { 0 }, group.GetCompiledDependencyIndices(typeof(OptionalReader)));
    }

    private sealed class UnrelatedSystemA : SystemBase
    {
        protected override void OnInitialize(scoped in SystemAPI systemAPI)
        {
            QueryBuilder.New().WithAllRW<TestData>().Build(systemAPI.World);
        }
    }

    [SyncPoint]
    private sealed class BarrierSystem : SystemBase
    {
    }

    private sealed class UnrelatedSystemB : SystemBase
    {
        protected override void OnInitialize(scoped in SystemAPI systemAPI)
        {
            QueryBuilder.New().WithAllRW<OtherData>().Build(systemAPI.World);
        }
    }

    [TestMethod]
    public void TestSystemGroup_SyncPointActsAsFullBarrier()
    {
        var group = new SystemGroup();
        group.AddSystem(new UnrelatedSystemA());
        group.AddSystem(new BarrierSystem());
        group.AddSystem(new UnrelatedSystemB());

        var api = new SystemAPI { World = _world };
        group.Initialize(in api);
        group.Cleanup(in api);

        CollectionAssert.AreEqual(Array.Empty<int>(), group.GetCompiledDependencyIndices(typeof(UnrelatedSystemA)));
        CollectionAssert.AreEqual(new[] { 0 }, group.GetCompiledDependencyIndices(typeof(BarrierSystem)));
        CollectionAssert.AreEqual(new[] { 1 }, group.GetCompiledDependencyIndices(typeof(UnrelatedSystemB)));
    }

    [MainThreadOnly]
    private sealed class MainThreadSystem : SystemBase
    {
        public int ExecutedThreadId;
        public int Flag;

        protected override void OnInitialize(scoped in SystemAPI systemAPI)
        {
            QueryBuilder.New().WithAllRW<TestData>().Build(systemAPI.World);
        }

        protected override void OnUpdate(scoped in SystemUpdateAPI systemAPI)
        {
            ExecutedThreadId = Environment.CurrentManagedThreadId;
            Flag = 99;
        }
    }

    private sealed class AfterMainThreadReader : SystemBase
    {
        public MainThreadSystem Source = null!;
        public int ObservedFlag;

        protected override void OnInitialize(scoped in SystemAPI systemAPI)
        {
            QueryBuilder.New().WithAll<TestData>().Build(systemAPI.World);
        }

        protected override void OnUpdate(scoped in SystemUpdateAPI systemAPI)
        {
            ObservedFlag = Source.Flag;
        }
    }

    [TestMethod]
    public void TestSystemGroup_MainThreadOnlyRunsOnCallingThread()
    {
        var mainSys = new MainThreadSystem();
        var reader = new AfterMainThreadReader { Source = mainSys };

        var group = new SystemGroup();
        group.AddSystem(mainSys);
        group.AddSystem(reader);

        var api = new SystemAPI { World = _world };
        var updateApi = new SystemUpdateAPI { World = _world };

        group.Initialize(in api);
        group.Update(in updateApi);
        group.Cleanup(in api);

        Assert.AreEqual(Environment.CurrentManagedThreadId, mainSys.ExecutedThreadId);
        Assert.AreEqual(99, reader.ObservedFlag);
    }

    private sealed class NestedWriterGroup : SystemGroup
    {
        public NestedWriterGroup()
        {
            AddSystem(new OptionalWriter());
        }
    }

    [TestMethod]
    public void TestSystemGroup_NestedGroupPropagatesAccess()
    {
        var nested = new NestedWriterGroup();
        var outerReader = new OptionalReader();

        var root = new SystemGroup();
        root.AddSystem(nested);
        root.AddSystem(outerReader);

        var api = new SystemAPI { World = _world };
        root.Initialize(in api);
        root.Cleanup(in api);

        CollectionAssert.AreEqual(new[] { 0 }, root.GetCompiledDependencyIndices(typeof(OptionalReader)));
    }

    [TestMethod]
    public void TestPreSimulationSystemGroup_CollapsedWithPhysicsDAG()
    {
        using var physics = new Ghost.Engine.Physics.PhysicsService(_scheduler);
        _world.AddService(physics);

        var preSim = new PreSimulationSystemGroup();
        preSim.AddSystem<PhysicsCleanupSystem>();
        preSim.AddSystem<PhysicsBuildSystem>();
        preSim.AddSystem<PhysicsStepSystem>();

        var api = new SystemAPI { World = _world };
        preSim.Initialize(in api);

        CollectionAssert.AreEqual(Array.Empty<int>(), preSim.GetCompiledDependencyIndices(typeof(SceneStreamingSystem)));
        CollectionAssert.AreEqual(new[] { 0 }, preSim.GetCompiledDependencyIndices(typeof(RenderVolumeCleanupSystem)));
        CollectionAssert.AreEqual(new[] { 0 }, preSim.GetCompiledDependencyIndices(typeof(PhysicsCleanupSystem)));
        CollectionAssert.AreEqual(new[] { 2 }, preSim.GetCompiledDependencyIndices(typeof(PhysicsBuildSystem)));
        CollectionAssert.AreEqual(new[] { 1, 3 }, preSim.GetCompiledDependencyIndices(typeof(PhysicsStepSystem)));

        preSim.Cleanup(in api);
    }

    [TestMethod]
    public void TestPostSimulationSystemGroup_CollapsedAnimationAndTransformDAG()
    {
        var postSim = new PostSimulationSystemGroup();
        postSim.AddSystem<AnimationCleanupSystem>();
        postSim.AddSystem<AnimationBuildSystem>();
        postSim.AddSystem<AnimationEvaluateSystem>();
        postSim.AddSystem<AnimationPostSystem>();
        postSim.AddSystem(new TransformSystem());

        var api = new SystemAPI { World = _world };
        postSim.Initialize(in api);

        CollectionAssert.AreEqual(Array.Empty<int>(), postSim.GetCompiledDependencyIndices(typeof(AnimationCleanupSystem)));
        CollectionAssert.AreEqual(new[] { 0 }, postSim.GetCompiledDependencyIndices(typeof(AnimationBuildSystem)));
        CollectionAssert.AreEqual(new[] { 1 }, postSim.GetCompiledDependencyIndices(typeof(AnimationEvaluateSystem)));
        CollectionAssert.AreEqual(new[] { 2 }, postSim.GetCompiledDependencyIndices(typeof(AnimationPostSystem)));
        CollectionAssert.AreEqual(new[] { 3 }, postSim.GetCompiledDependencyIndices(typeof(TransformSystem)));

        postSim.Cleanup(in api);
    }

#if GHOST_ECS_SYSTEM_DAG_TEST // This test took a long time to run in CI, so it's disabled by default. You can enable it for stress testing.
    [TestMethod]
    public void TestSystemGroup_StressLoop()
    {
        for (var loop = 0; loop < 1000; loop++)
        {
            var group = new TestParallelGroup();
            var api = new SystemAPI
            {
                World = _world,
            };

            var updateApi = new SystemUpdateAPI
            {
                World = _world,
            };

            group.Initialize(in api);
            group.Update(in updateApi);
            group.Cleanup(in api);
        }
    }
#endif
}
