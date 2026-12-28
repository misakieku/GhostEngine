using Ghost.Core;
using Ghost.Engine.Components;
using Ghost.Engine.Systems;
using Ghost.Engine.Utilities;
using Ghost.Entities;
using Misaki.HighPerformance.Jobs;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.UnitTest.ECS;

[TestClass]
[DoNotParallelize]
public class StaticTransformTests
{
    private JobScheduler _scheduler = null!;
    private World _world = null!;

    [TestInitialize]
    public void Setup()
    {
        var desc = new JobSchedulerDesc
        {
            ThreadCount = 1,
            DependencyChainCapacity = 64,
            ThreadPriority = ThreadPriority.Normal,
        };
        _scheduler = new JobScheduler(in desc);
        _world = World.Create(_scheduler, 64);
    }

    [TestCleanup]
    public void Cleanup()
    {
        _world.Dispose();
        _scheduler.Dispose();
    }

    [TestMethod]
    public void TransformSystem_SkipsStaticInRuntime_AndUpdatesWithIncludeStatic()
    {
        var em = _world.EntityManager;
        var staticEntity = em.CreateEntity(
            new LocalTransform { position = new float3(5, 0, 0), rotation = quaternion.identity, scale = float3.one },
            new LocalToWorld { matrix = float4x4.identity },
            default(StaticTransform));
        var dynamicEntity = em.CreateEntity(
            new LocalTransform { position = new float3(0, 3, 0), rotation = quaternion.identity, scale = float3.one },
            new LocalToWorld { matrix = float4x4.identity });

        var sysApi = new SystemAPI { World = _world };
        var updateApi = new SystemUpdateAPI { World = _world };

        var runtimeGroup = new SystemGroup();
        runtimeGroup.AddSystem(new TransformSystem(includeStatic: false));
        runtimeGroup.Initialize(in sysApi);
        try
        {
            runtimeGroup.Update(in updateApi);
        }
        finally
        {
            runtimeGroup.Cleanup(in sysApi);
        }

        Assert.AreEqual(float3.zero, em.GetComponent<LocalToWorld>(staticEntity).matrix.c3.xyz);
        Assert.AreEqual(new float3(0, 3, 0), em.GetComponent<LocalToWorld>(dynamicEntity).matrix.c3.xyz);

        var editorGroup = new SystemGroup();
        editorGroup.AddSystem(new TransformSystem(includeStatic: true));
        editorGroup.Initialize(in sysApi);
        try
        {
            editorGroup.Update(in updateApi);
        }
        finally
        {
            editorGroup.Cleanup(in sysApi);
        }

        Assert.AreEqual(new float3(5, 0, 0), em.GetComponent<LocalToWorld>(staticEntity).matrix.c3.xyz);
    }

    [TestMethod]
    public void TransformSystem_DynamicChildUnderStaticParent_UsesParentWorldMatrix()
    {
        var em = _world.EntityManager;
        var staticParent = em.CreateEntity(
            new LocalTransform { position = new float3(10, 0, 0), rotation = quaternion.identity, scale = float3.one },
            new LocalToWorld { matrix = float4x4.TRS(new float3(10, 0, 0), quaternion.identity, float3.one) },
            Hierarchy.Root,
            default(StaticTransform));
        var dynamicChild = em.CreateEntity(
            new LocalTransform { position = new float3(0, 2, 0), rotation = quaternion.identity, scale = float3.one },
            new LocalToWorld { matrix = float4x4.identity },
            Hierarchy.Root);

        Assert.AreEqual(Error.None, HierarchyUtility.SetParent(_world, dynamicChild, staticParent));
        Assert.IsTrue(em.HasComponent<StaticTransform>(staticParent));
        Assert.IsFalse(em.HasComponent<StaticTransform>(dynamicChild));

        var sysApi = new SystemAPI { World = _world };
        var updateApi = new SystemUpdateAPI { World = _world };
        var group = new SystemGroup();
        group.AddSystem(new TransformSystem(includeStatic: false));
        group.Initialize(in sysApi);
        try
        {
            group.Update(in updateApi);
        }
        finally
        {
            group.Cleanup(in sysApi);
        }

        Assert.AreEqual(new float3(10, 2, 0), em.GetComponent<LocalToWorld>(dynamicChild).matrix.c3.xyz);
    }

    [TestMethod]
    public void HierarchyUtility_SetParent_StripsStaticFromSubtreeUnderDynamicParent()
    {
        var em = _world.EntityManager;
        var dynamicParent = em.CreateEntity(Hierarchy.Root);
        var staticChild = em.CreateEntity(Hierarchy.Root, default(StaticTransform));
        var staticGrandchild = em.CreateEntity(Hierarchy.Root, default(StaticTransform));

        Assert.AreEqual(Error.None, HierarchyUtility.SetParent(_world, staticGrandchild, staticChild));
        Assert.IsTrue(em.HasComponent<StaticTransform>(staticChild));
        Assert.IsTrue(em.HasComponent<StaticTransform>(staticGrandchild));

        Assert.AreEqual(Error.None, HierarchyUtility.SetParent(_world, staticChild, dynamicParent));
        Assert.IsFalse(em.HasComponent<StaticTransform>(staticChild));
        Assert.IsFalse(em.HasComponent<StaticTransform>(staticGrandchild));
    }
}
