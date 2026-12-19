using Ghost.AssetForge.Core.Models;
using Ghost.Core;
using Ghost.Editor.Core.Serialization;
using Ghost.Editor.Core.Sync;
using Ghost.Engine;
using Ghost.Engine.Components;
using Ghost.Engine.Streaming;
using Ghost.Engine.Utilities;
using Ghost.Engine.Volumes;
using Ghost.Entities;
using Ghost.Graphics.Core;
using Misaki.HighPerformance.Jobs;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Ghost.Editor.Test;

[TestClass]
[DoNotParallelize]
public unsafe class SceneSerializerTests
{
    public struct TestTargetRefComponent : IComponentData
    {
        public Entity target;
    }

    private static byte[] BuildTestPrefabPayload(float3 rootPos, float3 childPos)
    {
        var ms = new MemoryStream();
        var header = new PrefabContentHeader
        {
            magic = PrefabContentHeader.MAGIC,
            version = PrefabContentHeader.VERSION,
            entityCount = 2,
            componentTypeCount = 2,
            meshMaterialFixupCount = 0
        };

        ms.Write(new byte[sizeof(PrefabContentHeader)]);

        header.componentTypesOffset = ms.Position;
        var typeNames = new[] { typeof(LocalTransform).FullName!, typeof(LocalToWorld).FullName! };
        for (var i = 0; i < typeNames.Length; i++)
        {
            var utf8 = Encoding.UTF8.GetBytes(typeNames[i]);
            var len = (ushort)utf8.Length;
            ms.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref len, 1)));
            ms.Write(utf8);
        }

        header.entitiesOffset = ms.Position;

        var e0Header = new PrefabEntityHeader { parentIndex = -1, firstChildIndex = 1, nextSiblingIndex = -1, componentCount = 2 };
        ms.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref e0Header, 1)));
        var writer = new PrefabFieldWriter();
        WriteLocalTransformComponent(ms, writer, 0, LocalTransform.FromPosition(rootPos));
        WriteLocalToWorldComponent(ms, writer, 1, MathUtility.TRS(rootPos, quaternion.identity, float3.one));

        var e1Header = new PrefabEntityHeader { parentIndex = 0, firstChildIndex = -1, nextSiblingIndex = -1, componentCount = 2 };
        ms.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref e1Header, 1)));
        WriteLocalTransformComponent(ms, writer, 0, LocalTransform.FromPosition(childPos));
        WriteLocalToWorldComponent(ms, writer, 1, MathUtility.TRS(childPos, quaternion.identity, float3.one));

        header.meshMaterialFixupsOffset = ms.Position;
        ms.Position = 0;
        ms.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref header, 1)));
        return ms.ToArray();
    }

    private static void WriteLocalTransformComponent(Stream ms, PrefabFieldWriter writer, int typeIndex, in LocalTransform value)
    {
        writer.Reset();
        writer.Write((ushort)PrefabLocalTransformField.Position, in value.position);
        writer.Write((ushort)PrefabLocalTransformField.Rotation, in value.rotation);
        writer.Write((ushort)PrefabLocalTransformField.Scale, in value.scale);
        WriteEncodedComponent(ms, typeIndex, writer.ToArray());
    }

    private static void WriteLocalToWorldComponent(Stream ms, PrefabFieldWriter writer, int typeIndex, in float4x4 matrix)
    {
        writer.Reset();
        writer.Write((ushort)PrefabLocalToWorldField.Matrix, in matrix);
        WriteEncodedComponent(ms, typeIndex, writer.ToArray());
    }

    private static void WriteEncodedComponent(Stream ms, int typeIndex, byte[] data)
    {
        var compHeader = new PrefabComponentHeader { componentTypeIndex = typeIndex, dataSize = data.Length };
        ms.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref compHeader, 1)));
        ms.Write(data);
    }

    private static PrefabAssetEntry CreateLoadedPrefabEntry(Guid assetId, string name, byte[] bytes)
    {
        var entry = new PrefabAssetEntry(null!, null!, null!, assetId, Array.Empty<Guid>(), name);
        fixed (byte* p = bytes)
        {
            var payload = AssetPayload.FromMappedMemory(p, bytes.Length);
            var res = entry.OnLoadContent(ref payload);
            Assert.IsTrue(res.IsSuccess, res.Message);
        }

        entry.State = AssetState.Ready;
        return entry;
    }

    [TestMethod]
    public void SceneSerializer_RoundTripsStandaloneEntitiesVolumesHierarchyAndEntityRefs()
    {
        ComponentRegistry.GetOrRegisterComponentID<TestTargetRefComponent>();
        var tempDir = Path.Combine(Path.GetTempPath(), $"GhostSceneRoundTrip_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var scenePath = Path.Combine(tempDir, $"Main{SceneAssetDocument.EXTENSION}");
            using var scheduler = new JobScheduler(new JobSchedulerDesc { ThreadCount = 1, ThreadPriority = ThreadPriority.Normal, DependencyChainCapacity = 64 });
            using var world = World.Create(scheduler, 64);
            var em = world.EntityManager;
            var bridge = new EditorSyncBridge();

            // Persistent entity without SceneID (simulating EditorCamera / persistent manager)
            var persistentEntity = em.CreateEntity(LocalTransform.FromPosition(new float3(99.0f, 88.0f, 77.0f)));

            var parentEcs = em.CreateEntity(LocalTransform.FromPosition(new float3(1.0f, 2.0f, 3.0f)), new LocalToWorld { matrix = MathUtility.TRS(new float3(1.0f, 2.0f, 3.0f), quaternion.identity, float3.one) }, new GPUInstanceRef { gpuInstanceIndex = 42 }, Hierarchy.Root);
            em.AddSharedComponent(parentEcs, new SceneID { value = 0 });

            var childAEcs = em.CreateEntity(LocalTransform.FromPosition(new float3(10.0f, 0.0f, 0.0f)), new MeshInstance { renderingLayerMask = new RenderingLayerMask(0x000F0001u) }, Hierarchy.Root);
            em.AddSharedComponent(childAEcs, new SceneID { value = 0 });

            var childBEcs = em.CreateEntity(LocalTransform.FromPosition(new float3(20.0f, 0.0f, 0.0f)), new TestTargetRefComponent(), Hierarchy.Root);
            em.AddSharedComponent(childBEcs, new SceneID { value = 0 });

            // NOTE: SetParent prepends to firstChild, so attach ChildB first then ChildA to produce sibling order [ChildA, ChildB]
            HierarchyUtility.SetParent(world, childBEcs, parentEcs);
            HierarchyUtility.SetParent(world, childAEcs, parentEcs);

            var volContainer = RenderVolumeDataContainer.Create();
            var volumeEcs = em.CreateEntity(RenderVolume.DefaultGlobal, volContainer);
            em.AddSharedComponent(volumeEcs, new SceneID { value = 0 });

            var parentNode = new EntityNode(1, "ParentRoot", Array.Empty<ComponentNode>()) { EcsEntity = parentEcs };
            var parentLt = ComponentNodeFactory.CreateComponentNode(typeof(LocalTransform), parentNode, em.GetComponent<LocalTransform>(parentEcs), bridge);
            var parentLtw = ComponentNodeFactory.CreateComponentNode(typeof(LocalToWorld), parentNode, em.GetComponent<LocalToWorld>(parentEcs), bridge);
            var parentGpu = ComponentNodeFactory.CreateComponentNode(typeof(GPUInstanceRef), parentNode, em.GetComponent<GPUInstanceRef>(parentEcs), bridge);
            parentNode.Components = new[] { parentLt, parentLtw, parentGpu };

            var meshGuid = Guid.NewGuid();
            var mat1Guid = Guid.NewGuid();
            var mat2Guid = Guid.NewGuid();
            var childANode = new EntityNode(2, "ChildA", Array.Empty<ComponentNode>(), parentNode.Id) { EcsEntity = childAEcs };
            var childALt = ComponentNodeFactory.CreateComponentNode(typeof(LocalTransform), childANode, em.GetComponent<LocalTransform>(childAEcs), bridge);
            var childAMesh = ComponentNodeFactory.CreateComponentNode(typeof(MeshInstance), childANode, em.GetComponent<MeshInstance>(childAEcs), bridge);
            childAMesh.FindProperty(nameof(MeshInstance.mesh))!.ApplyValue(meshGuid);
            childAMesh.FindProperty(nameof(MeshInstance.materialPalette))!.ApplyValue(new[] { mat1Guid, mat2Guid });
            childANode.Components = new[] { childALt, childAMesh };

            var childBNode = new EntityNode(3, "ChildB", Array.Empty<ComponentNode>(), parentNode.Id) { EcsEntity = childBEcs };
            var childBLt = ComponentNodeFactory.CreateComponentNode(typeof(LocalTransform), childBNode, em.GetComponent<LocalTransform>(childBEcs), bridge);
            var childBRef = ComponentNodeFactory.CreateComponentNode(typeof(TestTargetRefComponent), childBNode, em.GetComponent<TestTargetRefComponent>(childBEcs), bridge);
            childANode.EditorGuid = Guid.NewGuid();
            childBNode.EditorGuid = Guid.NewGuid();
            var volNode = new EntityNode(4, "Global Volume", Array.Empty<ComponentNode>()) { EcsEntity = volumeEcs };
            var volComp = ComponentNodeFactory.CreateComponentNode(typeof(RenderVolume), volNode, em.GetComponent<RenderVolume>(volumeEcs), bridge);
            var volDataComp = ComponentNodeFactory.CreateVolumeComponentNode(volNode, in em.GetComponent<RenderVolumeDataContainer>(volumeEcs), bridge);
            var volumeOverridesProp = (VolumeOverridesPropertyNode)volDataComp.Properties[0];
            var skyboxGuid = Guid.NewGuid();
            volumeOverridesProp.SetOverride(typeof(ExposureSettings));
            volumeOverridesProp.SetFieldState(typeof(ExposureSettings), nameof(ExposureSettings.fixedExposure), true, 12.25f);
            volumeOverridesProp.SetOverride(typeof(HDRISettings));
            volumeOverridesProp.SetFieldState(typeof(HDRISettings), nameof(HDRISettings.texture), true, skyboxGuid);
            volNode.Components = new[] { volComp, volDataComp };

            var entities = new[] { parentNode, childANode, childBNode, volNode };
            bridge.SetEntities(entities);
            childBRef.FindProperty(nameof(TestTargetRefComponent.target))!.ApplyValue(childANode.EditorGuid);
            childBNode.Components = new[] { childBLt, childBRef };

            var savedDoc = SceneSerializer.SaveToFile(scenePath, entities, bridge);
            Assert.HasCount(4, savedDoc.Entities);
            Assert.IsFalse(savedDoc.Entities[0].Components.Any(c => c.Type == typeof(GPUInstanceRef).FullName));
            Assert.IsTrue(savedDoc.Entities[0].Components.Any(c => c.Type == typeof(LocalToWorld).FullName));

            // Reload cleanly in Single mode
            var loadRes = SceneSerializer.LoadFromFile(world, bridge, scenePath, SceneLoadingType.Single);
            Assert.IsTrue(loadRes.IsSuccess, loadRes.Message);

            // Persistent entity without SceneID survived Single scene load
            Assert.IsTrue(em.Exists(persistentEntity));
            Assert.AreEqual(new float3(99.0f, 88.0f, 77.0f), em.GetComponent<LocalTransform>(persistentEntity).position);

            // Previous SceneID entities were destroyed (parentEcs stays in cleanup archetype only for RemoveGPUInstanceSystem)
            Assert.IsFalse(em.HasComponent<LocalTransform>(parentEcs));
            Assert.IsTrue(em.HasComponent<GPUInstanceRef>(parentEcs));
            em.RemoveComponent<GPUInstanceRef>(parentEcs);
            Assert.IsFalse(em.Exists(parentEcs));
            Assert.IsFalse(em.Exists(childAEcs));
            Assert.IsFalse(em.Exists(volumeEcs));

            var reloaded = bridge.Entities;
            Assert.HasCount(4, reloaded);

            var rParent = reloaded.Single(e => e.Name == "ParentRoot");
            var rChildA = reloaded.Single(e => e.Name == "ChildA");
            var rChildB = reloaded.Single(e => e.Name == "ChildB");
            var rVol = reloaded.Single(e => e.Name == "Global Volume");

            Assert.AreEqual(parentNode.EditorGuid, rParent.EditorGuid);
            Assert.AreEqual(childANode.EditorGuid, rChildA.EditorGuid);
            Assert.AreEqual(rParent.Id, rChildA.ParentId);
            Assert.AreEqual(rParent.Id, rChildB.ParentId);

            // Verify Hierarchy sibling order preserved [ChildA, ChildB]
            var firstChild = em.GetComponent<Hierarchy>(rParent.EcsEntity).firstChild;
            Assert.AreEqual(rChildA.EcsEntity, firstChild);
            var secondChild = em.GetComponent<Hierarchy>(firstChild).nextSibling;
            Assert.AreEqual(rChildB.EcsEntity, secondChild);

            // Verify MeshInstance GUIDs + RenderingLayerMask preserved
            var rMeshComp = rChildA.Components.Single(c => c.ComponentType == typeof(MeshInstance));
            Assert.AreEqual(meshGuid, ((AssetPropertyNode)rMeshComp.FindProperty(nameof(MeshInstance.mesh))!).AssetGuid);
            CollectionAssert.AreEqual(new[] { mat1Guid, mat2Guid }, ((MaterialPalettePropertyNode)rMeshComp.FindProperty(nameof(MeshInstance.materialPalette))!).MaterialGuids.ToArray());
            Assert.AreEqual(new RenderingLayerMask(0x000F0001u), em.GetComponent<MeshInstance>(rChildA.EcsEntity).renderingLayerMask);

            // Verify EntityRef bound to reloaded ChildA ECS handle
            var rRefComp = rChildB.Components.Single(c => c.ComponentType == typeof(TestTargetRefComponent));
            var rTargetProp = (EntityRefPropertyNode)rRefComp.FindProperty(nameof(TestTargetRefComponent.target))!;
            Assert.AreEqual(rChildA.EditorGuid, rTargetProp.TargetEditorGuid);
            Assert.AreEqual(rChildA.EcsEntity, em.GetComponent<TestTargetRefComponent>(rChildB.EcsEntity).target);

            // Verify RenderVolumeDataContainer overrides & texture GUID restored
            Assert.IsTrue(em.GetComponent<RenderVolumeDataContainer>(rVol.EcsEntity).TryGet<ExposureSettings>(out var rExp));
            Assert.AreEqual(12.25f, rExp.fixedExposure);
            var rVolOverrides = (VolumeOverridesPropertyNode)rVol.Components.Single(c => c.ComponentType == typeof(RenderVolumeDataContainer)).Properties[0];
            var envAssetNode = (AssetPropertyNode)rVolOverrides.Overrides.Single(o => o.SettingsType == typeof(HDRISettings)).FindField(nameof(HDRISettings.texture))!.ValueNode;
            Assert.AreEqual(skyboxGuid, envAssetNode.AssetGuid);

            em.GetComponent<RenderVolumeDataContainer>(rVol.EcsEntity).Dispose();
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [TestMethod]
    public void SceneSerializer_LinksPrefabsAndPreservesSparseOverridesAcrossPrefabEdits()
    {
        using var scheduler = new JobScheduler(new JobSchedulerDesc { ThreadCount = 1, ThreadPriority = ThreadPriority.Normal, DependencyChainCapacity = 64 });
        using var world = World.Create(scheduler, 64);
        var em = world.EntityManager;
        var bridge = new EditorSyncBridge();

        var prefabGuid = Guid.NewGuid();
        var v1Bytes = BuildTestPrefabPayload(new float3(0.0f, 0.0f, 0.0f), new float3(0.0f, 1.0f, 0.0f));
        var prefabV1 = CreateLoadedPrefabEntry(prefabGuid, "Meshes/Vehicle", v1Bytes);

        var spawnedOk = EditorPrefabUtility.TrySpawnLinkedPrefab(world, prefabV1, bridge, float3.zero, quaternion.identity, float3.one, out var spawned, new PrefabSpawnOptions { ApplyTransform = false, RootName = "HeroVehicle" });
        Assert.IsTrue(spawnedOk);
        Assert.HasCount(2, spawned);

        // Override only root position (leaving child local position un-overridden) and add a DirectionalLight to root
        var rootEcs = spawned[0].Entity;
        var childEcs = spawned[1].Entity;
        em.SetComponent(rootEcs, LocalTransform.FromPosition(new float3(5.0f, 0.0f, 0.0f)));
        em.SetComponent(rootEcs, new LocalToWorld { matrix = MathUtility.TRS(new float3(5.0f, 0.0f, 0.0f), quaternion.identity, float3.one) });

        var rootNode = new EntityNode(bridge.AllocateEntityId(), "HeroVehicle", Array.Empty<ComponentNode>())
        {
            EditorGuid = spawned[0].EditorGuid,
            EcsEntity = rootEcs,
            PrefabLink = spawned[0].Link
        };
        var rootLt = ComponentNodeFactory.CreateComponentNode(typeof(LocalTransform), rootNode, em.GetComponent<LocalTransform>(rootEcs), bridge);
        var rootLtw = ComponentNodeFactory.CreateComponentNode(typeof(LocalToWorld), rootNode, em.GetComponent<LocalToWorld>(rootEcs), bridge);
        var addedLight = ComponentNodeFactory.CreateComponentNode(typeof(DirectionalLight), rootNode, DirectionalLight.Default, bridge);
        addedLight.FindProperty(nameof(DirectionalLight.intensity))!.ApplyValue(2500.0f);
        ComponentReflectionAccessor.TryAddOrSet(em, rootEcs, addedLight);
        rootNode.Components = new[] { rootLt, rootLtw, addedLight };

        var childNode = new EntityNode(bridge.AllocateEntityId(), spawned[1].Name, Array.Empty<ComponentNode>(), rootNode.Id)
        {
            EditorGuid = spawned[1].EditorGuid,
            EcsEntity = childEcs,
            PrefabLink = spawned[1].Link
        };
        var childLt = ComponentNodeFactory.CreateComponentNode(typeof(LocalTransform), childNode, em.GetComponent<LocalTransform>(childEcs), bridge);
        var childLtw = ComponentNodeFactory.CreateComponentNode(typeof(LocalToWorld), childNode, em.GetComponent<LocalToWorld>(childEcs), bridge);
        childNode.Components = new[] { childLt, childLtw };

        var doc = SceneSerializer.SaveToDocument(new[] { rootNode, childNode }, bridge, new Dictionary<Guid, IAssetEntry> { [prefabGuid] = prefabV1 });

        Assert.IsEmpty(doc.Entities);
        Assert.HasCount(1, doc.PrefabInstances);
        var prefabRec = doc.PrefabInstances[0];
        Assert.AreEqual(prefabGuid, prefabRec.PrefabGuid);
        Assert.IsNotNull(prefabRec.NameOverrides);
        Assert.AreEqual("HeroVehicle", prefabRec.NameOverrides[0]);
        Assert.IsNotNull(prefabRec.PropertyOverrides);
        Assert.IsTrue(prefabRec.PropertyOverrides.Any(o => o.TargetGuid == rootNode.EditorGuid && o.Field == nameof(LocalTransform.position)));
        Assert.IsFalse(prefabRec.PropertyOverrides.Any(o => o.TargetGuid == childNode.EditorGuid && o.Component == typeof(LocalTransform).FullName));
        Assert.IsNotNull(prefabRec.AddedComponents);
        Assert.IsTrue(prefabRec.AddedComponents.Any(a => a.TargetGuid == rootNode.EditorGuid && a.Component == typeof(DirectionalLight).FullName));

        // Update source prefab on disk (child offset moved from y=1 -> y=99) and reload scene
        var v2Bytes = BuildTestPrefabPayload(new float3(0.0f, 0.0f, 0.0f), new float3(0.0f, 99.0f, 0.0f));
        var prefabV2 = CreateLoadedPrefabEntry(prefabGuid, "Meshes/Vehicle", v2Bytes);

        var loadRes = SceneSerializer.LoadFromDocument(world, bridge, doc, SceneLoadingType.Single, guid => guid == prefabGuid ? prefabV2 : null);
        Assert.IsTrue(loadRes.IsSuccess, loadRes.Message);

        var reloaded = bridge.Entities;
        Assert.HasCount(2, reloaded);
        var rRoot = reloaded.Single(e => e.PrefabLink?.TemplateEntityIndex == 0);
        var rChild = reloaded.Single(e => e.PrefabLink?.TemplateEntityIndex == 1);

        Assert.AreEqual("HeroVehicle", rRoot.Name);
        Assert.AreEqual(new float3(5.0f, 0.0f, 0.0f), em.GetComponent<LocalTransform>(rRoot.EcsEntity).position);
        Assert.AreEqual(new float3(0.0f, 99.0f, 0.0f), em.GetComponent<LocalTransform>(rChild.EcsEntity).position);
        Assert.IsTrue(em.HasComponent<DirectionalLight>(rRoot.EcsEntity));
        Assert.AreEqual(2500.0f, em.GetComponent<DirectionalLight>(rRoot.EcsEntity).intensity);
    }

    [TestMethod]
    public void SceneSerializer_AdditiveLoadPreservesExistingSceneEntities()
    {
        using var scheduler = new JobScheduler(new JobSchedulerDesc { ThreadCount = 1, ThreadPriority = ThreadPriority.Normal, DependencyChainCapacity = 64 });
        using var world = World.Create(scheduler, 64);
        var bridge = new EditorSyncBridge();

        var docA = new SceneAssetDocument
        {
            Entities = new List<SceneEntityRecord>
            {
                new() { Guid = Guid.NewGuid(), Name = "SceneA_Entity" }
            }
        };
        var docB = new SceneAssetDocument
        {
            Entities = new List<SceneEntityRecord>
            {
                new() { Guid = Guid.NewGuid(), Name = "SceneB_Entity" }
            }
        };

        Assert.IsTrue(SceneSerializer.LoadFromDocument(world, bridge, docA, SceneLoadingType.Single).IsSuccess);
        Assert.AreEqual(1, bridge.EntityCount);

        Assert.IsTrue(SceneSerializer.LoadFromDocument(world, bridge, docB, SceneLoadingType.Additive).IsSuccess);
        Assert.AreEqual(2, bridge.EntityCount);
        Assert.IsTrue(bridge.Entities.Any(e => e.Name == "SceneA_Entity"));
        Assert.IsTrue(bridge.Entities.Any(e => e.Name == "SceneB_Entity"));
    }

    [TestMethod]
    public void SceneSerializer_SingleLoad_PreservesGpuInstanceRefAsCleanupComponent()
    {
        using var scheduler = new JobScheduler(new JobSchedulerDesc { ThreadCount = 1, ThreadPriority = ThreadPriority.Normal, DependencyChainCapacity = 64 });
        using var world = World.Create(scheduler, 64);
        var em = world.EntityManager;
        var bridge = new EditorSyncBridge();

        var oldEntity = em.CreateEntity(LocalTransform.Identity, new MeshInstance(), new GPUInstanceRef { gpuInstanceIndex = 0 });
        em.AddSharedComponent(oldEntity, new SceneID { value = 0 });

        Assert.IsTrue(SceneSerializer.LoadFromDocument(world, bridge, new SceneAssetDocument(), SceneLoadingType.Single).IsSuccess);

        Assert.IsTrue(em.Exists(oldEntity));
        Assert.IsFalse(em.HasComponent<MeshInstance>(oldEntity));
        Assert.IsFalse(em.HasComponent<SceneID>(oldEntity));
        Assert.IsTrue(em.HasComponent<GPUInstanceRef>(oldEntity));

        em.RemoveComponent<GPUInstanceRef>(oldEntity);
        Assert.IsFalse(em.Exists(oldEntity));
    }

    [TestMethod]
    public void SceneSerializer_UnloadCurrentScene_ReleasesSceneRetainedPrefabAssets()
    {
        using var scheduler = new JobScheduler(new JobSchedulerDesc { ThreadCount = 1, ThreadPriority = ThreadPriority.Normal, DependencyChainCapacity = 64 });
        using var world = World.Create(scheduler, 64);
        var bridge = new EditorSyncBridge();

        var prefabGuid = Guid.NewGuid();
        var bytes = BuildTestPrefabPayload(new float3(0.0f), new float3(0.0f, 1.0f, 0.0f));
        var entry = CreateLoadedPrefabEntry(prefabGuid, "Meshes/Crate", bytes);

        entry.AddRef();
        bridge.RetainSceneAsset(entry);
        Assert.AreEqual(2, entry.RefCount);

        // Simulating the caller releasing its temporary lookup ref while the scene keeps owning it.
        Assert.AreEqual(1, entry.Release());
        Assert.IsNotNull(entry.PrefabData);

        SceneSerializer.UnloadCurrentScene(world, bridge);
        Assert.AreEqual(0, entry.RefCount);
        Assert.IsNull(entry.PrefabData);
    }

    [TestMethod]
    public void SceneSerializer_SaveWithSceneFilter_AndUnloadScene_IsolateAdditiveScenes()
    {
        using var scheduler = new JobScheduler(new JobSchedulerDesc { ThreadCount = 1, ThreadPriority = ThreadPriority.Normal, DependencyChainCapacity = 64 });
        using var world = World.Create(scheduler, 64);
        var bridge = new EditorSyncBridge();

        var docA = new SceneAssetDocument
        {
            Entities = new List<SceneEntityRecord>
            {
                new() { Guid = Guid.NewGuid(), Name = "SceneA_Entity" }
            }
        };
        var docB = new SceneAssetDocument
        {
            Entities = new List<SceneEntityRecord>
            {
                new() { Guid = Guid.NewGuid(), Name = "SceneB_Entity" }
            }
        };

        Assert.IsTrue(SceneSerializer.LoadFromDocument(world, bridge, docA, SceneLoadingType.Single).IsSuccess);
        var sceneAId = bridge.ActiveSceneId;
        Assert.IsTrue(SceneSerializer.LoadFromDocument(world, bridge, docB, SceneLoadingType.Additive).IsSuccess);
        var sceneBId = bridge.ActiveSceneId;
        Assert.AreNotEqual(sceneAId, sceneBId);

        var savedA = SceneSerializer.SaveToDocument(bridge.Entities, bridge, sceneIdFilter: sceneAId);
        Assert.HasCount(1, savedA.Entities);
        Assert.AreEqual("SceneA_Entity", savedA.Entities[0].Name);

        var savedB = SceneSerializer.SaveToDocument(bridge.Entities, bridge, sceneIdFilter: sceneBId);
        Assert.HasCount(1, savedB.Entities);
        Assert.AreEqual("SceneB_Entity", savedB.Entities[0].Name);

        SceneSerializer.UnloadScene(world, bridge, sceneBId);
        var scenes = bridge.GetSceneNodes();
        Assert.HasCount(1, scenes);
        Assert.AreEqual(sceneAId, scenes[0].SceneId);
        Assert.AreEqual(1, bridge.EntityCount);
        Assert.AreEqual("SceneA_Entity", bridge.Entities[0].Name);

        // Unloading the sole remaining scene resets cleanly into a blank Untitled scene.
        SceneSerializer.UnloadScene(world, bridge, sceneAId);
        scenes = bridge.GetSceneNodes();
        Assert.HasCount(1, scenes);
        Assert.AreEqual((ushort)0, scenes[0].SceneId);
        Assert.AreEqual("Untitled", scenes[0].Name);
        Assert.IsEmpty(bridge.Entities);
    }

    [TestMethod]
    public void SceneSerializer_PrefabVolumeOverrides_RoundTripSparsely()
    {
        using var scheduler = new JobScheduler(new JobSchedulerDesc { ThreadCount = 1, ThreadPriority = ThreadPriority.Normal, DependencyChainCapacity = 64 });
        using var world = World.Create(scheduler, 64);
        var em = world.EntityManager;
        var bridge = new EditorSyncBridge();

        var prefabGuid = Guid.NewGuid();
        var bytes = BuildTestPrefabPayload(new float3(0.0f), new float3(0.0f, 1.0f, 0.0f));
        var prefabEntry = CreateLoadedPrefabEntry(prefabGuid, "Meshes/VolPrefab", bytes);

        Assert.IsTrue(EditorPrefabUtility.TrySpawnLinkedPrefab(world, prefabEntry, bridge, float3.zero, quaternion.identity, float3.one, out var spawned, new PrefabSpawnOptions { ApplyTransform = false, RootName = "VolRoot" }));
        var rootEcs = spawned[0].Entity;

        var rootNode = new EntityNode(bridge.AllocateEntityId(), "VolRoot", Array.Empty<ComponentNode>())
        {
            EditorGuid = spawned[0].EditorGuid,
            EcsEntity = rootEcs,
            PrefabLink = spawned[0].Link
        };
        var lt = ComponentNodeFactory.CreateComponentNode(typeof(LocalTransform), rootNode, em.GetComponent<LocalTransform>(rootEcs), bridge);
        var ltw = ComponentNodeFactory.CreateComponentNode(typeof(LocalToWorld), rootNode, em.GetComponent<LocalToWorld>(rootEcs), bridge);
        var rvdc = ComponentNodeFactory.CreateVolumeComponentNode(rootNode, default, bridge);
        var volProp = (VolumeOverridesPropertyNode)rvdc.Properties[0];
        volProp.SetOverride(typeof(ExposureSettings));
        volProp.SetFieldState(typeof(ExposureSettings), nameof(ExposureSettings.fixedExposure), true, 9.5f);
        ComponentReflectionAccessor.TryAddOrSet(em, rootEcs, rvdc);
        rootNode.Components = new[] { lt, ltw, rvdc };

        var doc = SceneSerializer.SaveToDocument(new[] { rootNode }, bridge, new Dictionary<Guid, IAssetEntry> { [prefabGuid] = prefabEntry });
        Assert.HasCount(1, doc.PrefabInstances);
        Assert.IsNotNull(doc.PrefabInstances[0].AddedComponents);
        Assert.IsTrue(doc.PrefabInstances[0].AddedComponents!.Any(a => a.Component == typeof(RenderVolumeDataContainer).FullName && a.VolumeOverrides != null && a.VolumeOverrides.Count == 1));

        // Also verify sparse VolumeOverrides field application directly on a prefab instance record.
        doc.PrefabInstances[0].VolumeOverrides = new List<ScenePrefabVolumeOverrideRecord>
        {
            new()
            {
                TargetGuid = rootNode.EditorGuid,
                VolumeType = typeof(BloomSettings).FullName!,
                Fields = new Dictionary<string, JsonElement>
                {
                    [nameof(BloomSettings.threshold)] = JsonSerializer.SerializeToElement(0.42f, SceneJsonOptions.Default)
                }
            },
            new()
            {
                TargetGuid = rootNode.EditorGuid,
                VolumeType = typeof(ExposureSettings).FullName!,
                Fields = new Dictionary<string, JsonElement>
                {
                    [nameof(ExposureSettings.fixedExposure)] = JsonSerializer.SerializeToElement<object?>(null, SceneJsonOptions.Default)
                }
            }
        };

        var loadRes = SceneSerializer.LoadFromDocument(world, bridge, doc, SceneLoadingType.Single, guid => guid == prefabGuid ? prefabEntry : null);
        Assert.IsTrue(loadRes.IsSuccess, loadRes.Message);

        var rRoot = bridge.Entities.Single(e => e.PrefabLink?.TemplateEntityIndex == 0);
        Assert.IsTrue(em.HasComponent<RenderVolumeDataContainer>(rRoot.EcsEntity));
        ref readonly var container = ref em.GetComponent<RenderVolumeDataContainer>(rRoot.EcsEntity);
        Assert.IsTrue(container.TryGet<BloomSettings>(out var bloom));
        Assert.AreEqual(0.42f, bloom.threshold);
        Assert.IsTrue(container.TryGet<ExposureSettings>(out var exp));
        Assert.IsNull(exp.fixedExposure);

        SceneSerializer.UnloadCurrentScene(world, bridge);
    }
}
