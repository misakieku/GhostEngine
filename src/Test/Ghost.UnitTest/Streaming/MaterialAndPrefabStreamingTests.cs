using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Engine.Components;
using Ghost.Engine.Streaming;
using Ghost.Engine.Utilities;
using Ghost.Entities;
using Ghost.Graphics;
using Ghost.Graphics.Core;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;
using Ghost.UnitTest.MockingEnvironment;
using Misaki.HighPerformance.Jobs;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.InteropServices;
using System.Text;

namespace Ghost.UnitTest.Streaming;

[TestClass]
public unsafe class MaterialAndPrefabStreamingTests
{
    [TestMethod]
    public void Test_MaterialAssetEntry_LoadsAndPatchesBindlessSrv()
    {
        using var engine = new MockingGraphicsEngine();
        using var renderDevice = new MockingRenderDevice();
        using var resourceDatabase = new MockingResourceDatabase();
        using var pipelineLibrary = new MockingPipelineLibrary();
        using var resourceAllocator = new MockingResourceAllocator(resourceDatabase);
        using var shaderLibrary = new ShaderLibrary(null, pipelineLibrary, null);
        using var resourceManager = new ResourceManager(renderDevice, resourceAllocator, resourceDatabase);
        using var jobScheduler = new JobScheduler(new JobSchedulerDesc { ThreadCount = 2, ThreadPriority = ThreadPriority.Normal, DependencyChainCapacity = 1024 });

        using var contentProvider = new MockingContentProvider();
        var streamingProcessor = new ResourceStreamingProcessor();
        using var assetManager = new AssetManager(resourceDatabase, resourceManager, contentProvider, streamingProcessor, jobScheduler, engine, shaderLibrary, 2);

        var shaderDesc = new GraphicsShaderDescriptor
        {
            Name = "TestShader",
            PropertyBufferSize = 96,
            Passes = Array.Empty<PassDescriptor>()
        };
        var shaderHandle = assetManager.ResourceManager.CreateShader(shaderDesc);
        var shaderGuid = Guid.NewGuid();

        var texGuid = Guid.NewGuid();
        contentProvider.AddMockTexture(texGuid);
        assetManager.TryResolveAsset(texGuid, out var texAsset);

        var matHeader = new MaterialContentHeader
        {
            magic = MaterialContentHeader.MAGIC,
            version = MaterialContentHeader.VERSION,
            shaderId = shaderGuid,
            propertyBufferSize = 96,
            textureFixupCount = 1,
            samplerFixupCount = 1,
            propertyBufferOffset = sizeof(MaterialContentHeader),
            textureFixupOffset = sizeof(MaterialContentHeader) + 96,
            samplerFixupOffset = sizeof(MaterialContentHeader) + 96 + sizeof(MaterialTextureFixup)
        };

        var fixup = new MaterialTextureFixup { byteOffset = 16, textureGuid = texGuid };
        var samplerFixup = new MaterialSamplerFixup { byteOffset = 20, samplerType = StaticSamplerType.TrilinearRepeat };
        var totalSize = sizeof(MaterialContentHeader) + 96 + sizeof(MaterialTextureFixup) + sizeof(MaterialSamplerFixup);
        var matBytes = new byte[totalSize];

        fixed (byte* p = matBytes)
        {
            *(MaterialContentHeader*)p = matHeader;
            *(float3*)(p + sizeof(MaterialContentHeader)) = new float3(1.0f, 0.5f, 0.25f);
            *(MaterialTextureFixup*)(p + sizeof(MaterialContentHeader) + 96) = fixup;
            *(MaterialSamplerFixup*)(p + sizeof(MaterialContentHeader) + 96 + sizeof(MaterialTextureFixup)) = samplerFixup;
        }

        var matGuid = Guid.NewGuid();
        var entry = new MaterialAssetEntry(assetManager, resourceDatabase, assetManager.ResourceManager, matGuid, Array.Empty<Guid>(), "TestMaterial");
        entry.AddRef();

        var dummyShaderEntry = new DummyShaderAssetEntry(assetManager, resourceDatabase, resourceManager, shaderGuid, shaderHandle, "DummyShader");
        assetManager.RegisterEntryForTesting(shaderGuid, dummyShaderEntry);

        fixed (byte* p = matBytes)
        {
            var payload = AssetPayload.FromMappedMemory(p, matBytes.Length);
            var result = entry.OnLoadContent(ref payload);
            Assert.IsTrue(result.IsSuccess, result.Message);
        }

        entry.State = AssetState.Ready;
        if (assetManager.TryGetEntry(texGuid, out var texEntry))
        {
            texEntry.State = AssetState.Ready;
        }

        Assert.IsTrue(entry.MaterialHandle.IsValid);
        var matRef = assetManager.ResourceManager.GetMaterialReference(entry.MaterialHandle);
        Assert.IsTrue(matRef.IsSuccess);

        var rawProps = matRef.Value.GetRawPropertyCache();
        Assert.AreEqual(96, rawProps.Length);
        fixed (byte* pRaw = rawProps)
        {
            var baseColor = *(float3*)pRaw;
            Assert.AreEqual(1.0f, baseColor.x);
            Assert.AreEqual(0.5f, baseColor.y);
            Assert.AreEqual(0.25f, baseColor.z);
            Assert.AreEqual(resourceManager.StaticSampler.GetSampler(StaticSamplerType.TrilinearRepeat), *(uint*)(pRaw + 20));
        }

        entry.Release();
        texAsset?.Release();
        assetManager.RemoveEntry(shaderGuid);
        assetManager.RemoveEntry(texGuid);
    }

    [TestMethod]
    public void Test_PrefabAssetEntry_And_PrefabUtility_Instantiate()
    {
        using var engine = new MockingGraphicsEngine();
        using var renderDevice = new MockingRenderDevice();
        using var resourceDatabase = new MockingResourceDatabase();
        using var pipelineLibrary = new MockingPipelineLibrary();
        using var resourceAllocator = new MockingResourceAllocator(resourceDatabase);
        using var shaderLibrary = new ShaderLibrary(null, pipelineLibrary, null);
        using var resourceManager = new ResourceManager(renderDevice, resourceAllocator, resourceDatabase);
        using var jobScheduler = new JobScheduler(new JobSchedulerDesc { ThreadCount = 2, ThreadPriority = ThreadPriority.Normal, DependencyChainCapacity = 1024 });

        using var contentProvider = new MockingContentProvider();
        var streamingProcessor = new ResourceStreamingProcessor();
        using var assetManager = new AssetManager(resourceDatabase, resourceManager, contentProvider, streamingProcessor, jobScheduler, engine, shaderLibrary, 2);

        var meshDummy = default(Mesh);
        meshDummy.MeshDataBuffer = resourceDatabase.CreateEmpty(name: "Mesh_Data").AsBuffer();
        meshDummy.MeshBuffer = resourceDatabase.CreateEmpty(name: "Mesh_Buf").AsBuffer();
        var meshHandle = assetManager.ResourceManager.RegisterMesh(ref meshDummy);
        var meshGuid = Guid.NewGuid();

        var dummyMeshEntry = new DummyMeshAssetEntry(assetManager, resourceDatabase, assetManager.ResourceManager, meshGuid, meshHandle, "TestMesh");
        dummyMeshEntry.AddRef();
        assetManager.RegisterEntryForTesting(meshGuid, dummyMeshEntry);

        var shaderDesc = new GraphicsShaderDescriptor
        {
            Name = "TestShader",
            PropertyBufferSize = 96,
            Passes = Array.Empty<PassDescriptor>()
        };
        var shaderHandle = assetManager.ResourceManager.CreateShader(shaderDesc);
        var matHandle = assetManager.ResourceManager.CreateMaterial(shaderHandle, "TestMat");
        var matGuid = Guid.NewGuid();

        var dummyMatEntry = new DummyMaterialAssetEntry(assetManager, resourceDatabase, assetManager.ResourceManager, matGuid, matHandle, "TestMat");
        dummyMatEntry.AddRef();
        assetManager.RegisterEntryForTesting(matGuid, dummyMatEntry);

        var ms = new MemoryStream();
        var header = new PrefabContentHeader
        {
            magic = PrefabContentHeader.MAGIC,
            version = PrefabContentHeader.VERSION,
            entityCount = 2,
            componentTypeCount = 3,
            meshMaterialFixupCount = 1
        };

        var headerPlaceholder = new byte[sizeof(PrefabContentHeader)];
        ms.Write(headerPlaceholder);

        header.componentTypesOffset = ms.Position;
        var typeNames = new string[]
        {
            typeof(LocalTransform).FullName!,
            typeof(LocalToWorld).FullName!,
            typeof(MeshInstance).FullName!
        };
        for (var t = 0; t < typeNames.Length; t++)
        {
            var utf8 = Encoding.UTF8.GetBytes(typeNames[t]);
            var len = (ushort)utf8.Length;
            ms.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref len, 1)));
            ms.Write(utf8);
        }

        header.entitiesOffset = ms.Position;

        var writer = new PrefabFieldWriter();
        var e0Header = new PrefabEntityHeader { parentIndex = -1, firstChildIndex = 1, nextSiblingIndex = -1, componentCount = 2 };
        ms.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref e0Header, 1)));
        WriteLocalTransformComponent(ms, writer, 0, new LocalTransform { position = float3.zero, rotation = quaternion.identity, scale = new float3(1.0f) });
        WriteLocalToWorldComponent(ms, writer, 1, float4x4.identity);

        var e1Header = new PrefabEntityHeader { parentIndex = 0, firstChildIndex = -1, nextSiblingIndex = -1, componentCount = 3 };
        ms.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref e1Header, 1)));
        WriteLocalTransformComponent(ms, writer, 0, new LocalTransform { position = new float3(0.0f, 2.0f, 0.0f), rotation = quaternion.identity, scale = new float3(1.0f) });
        WriteLocalToWorldComponent(ms, writer, 1, MathUtility.TRS(new float3(0.0f, 2.0f, 0.0f), quaternion.identity, new float3(1.0f)));
        WriteMeshInstanceComponent(ms, writer, 2, 1u, (uint)Ghost.Engine.ShadowCastingMode.On);

        header.meshMaterialFixupsOffset = ms.Position;
        var fixups = new PrefabMeshMaterialFixup[]
        {
            new() { entityIndex = 1, meshDependencyIndex = 0, materialCount = 1, materialDependencyStartIndex = 1 }
        };
        ms.Write(MemoryMarshal.AsBytes((Span<PrefabMeshMaterialFixup>)fixups));

        ms.Position = 0;
        ms.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref header, 1)));

        var prefabBytes = ms.ToArray();
        var prefabGuid = Guid.NewGuid();
        var prefabEntry = new PrefabAssetEntry(assetManager, resourceDatabase, assetManager.ResourceManager, prefabGuid, new[] { meshGuid, matGuid }, "TestPrefab");
        prefabEntry.AddRef();

        fixed (byte* p = prefabBytes)
        {
            var payload = AssetPayload.FromMappedMemory(p, prefabBytes.Length);
            var loadRes = prefabEntry.OnLoadContent(ref payload);
            Assert.IsTrue(loadRes.IsSuccess, loadRes.Message);
        }

        prefabEntry.State = AssetState.Ready;

        Assert.IsNotNull(prefabEntry.PrefabData);
        Assert.HasCount(2, prefabEntry.PrefabData.Entities);

        using var world = World.Create(jobScheduler, 100);

        var spawnRes = PrefabUtility.Instantiate(world, prefabEntry, new float3(5.0f, 10.0f, 15.0f), quaternion.identity, new float3(2.0f));
        Assert.IsTrue(spawnRes.IsSuccess, spawnRes.Message);

        var rootEntity = spawnRes.Value;
        Assert.IsTrue(rootEntity.IsValid);
        Assert.IsTrue(world.EntityManager.HasComponent<Hierarchy>(rootEntity));
        Assert.IsTrue(world.EntityManager.HasComponent<LocalTransform>(rootEntity));

        ref readonly var rootLt = ref world.EntityManager.GetComponent<LocalTransform>(rootEntity);
        Assert.AreEqual(5.0f, rootLt.position.x);
        Assert.AreEqual(10.0f, rootLt.position.y);
        Assert.AreEqual(15.0f, rootLt.position.z);
        Assert.AreEqual(2.0f, rootLt.scale.x);

        ref readonly var rootH = ref world.EntityManager.GetComponent<Hierarchy>(rootEntity);
        Assert.AreEqual(Entity.Invalid, rootH.parent);
        Assert.IsTrue(rootH.firstChild.IsValid);

        var childEntity = rootH.firstChild;
        Assert.IsTrue(world.EntityManager.HasComponent<Hierarchy>(childEntity));
        ref readonly var childH = ref world.EntityManager.GetComponent<Hierarchy>(childEntity);
        Assert.AreEqual(rootEntity, childH.parent);
        Assert.AreEqual(Entity.Invalid, childH.firstChild);

        Assert.IsTrue(world.EntityManager.HasComponent<MeshInstance>(childEntity));
        ref readonly var childMeshInst = ref world.EntityManager.GetComponent<MeshInstance>(childEntity);
        Assert.AreEqual(meshHandle, childMeshInst.mesh);
        Assert.IsTrue(childMeshInst.materialPalette.IsValid);

        prefabEntry.Release();
        assetManager.RemoveEntry(meshGuid);
        assetManager.RemoveEntry(matGuid);
    }

    [TestMethod]
    public void Test_PrefabUtility_SharedMaterialDependencies_And_PreservesMeshInstanceFields()
    {
        using var engine = new MockingGraphicsEngine();
        using var renderDevice = new MockingRenderDevice();
        using var resourceDatabase = new MockingResourceDatabase();
        using var pipelineLibrary = new MockingPipelineLibrary();
        using var resourceAllocator = new MockingResourceAllocator(resourceDatabase);
        using var shaderLibrary = new ShaderLibrary(null, pipelineLibrary, null);
        using var resourceManager = new ResourceManager(renderDevice, resourceAllocator, resourceDatabase);
        using var jobScheduler = new JobScheduler(new JobSchedulerDesc { ThreadCount = 2, ThreadPriority = ThreadPriority.Normal, DependencyChainCapacity = 1024 });

        using var contentProvider = new MockingContentProvider();
        var streamingProcessor = new ResourceStreamingProcessor();
        using var assetManager = new AssetManager(resourceDatabase, resourceManager, contentProvider, streamingProcessor, jobScheduler, engine, shaderLibrary, 2);

        var meshGuid1 = Guid.NewGuid();
        var meshGuid2 = Guid.NewGuid();
        var matGuid = Guid.NewGuid();

        var meshDummy1 = default(Mesh);
        meshDummy1.MeshDataBuffer = resourceDatabase.CreateEmpty(name: "Mesh1_Data").AsBuffer();
        meshDummy1.MeshBuffer = resourceDatabase.CreateEmpty(name: "Mesh1_Buf").AsBuffer();
        var meshHandle1 = assetManager.ResourceManager.RegisterMesh(ref meshDummy1);

        var meshDummy2 = default(Mesh);
        meshDummy2.MeshDataBuffer = resourceDatabase.CreateEmpty(name: "Mesh2_Data").AsBuffer();
        meshDummy2.MeshBuffer = resourceDatabase.CreateEmpty(name: "Mesh2_Buf").AsBuffer();
        var meshHandle2 = assetManager.ResourceManager.RegisterMesh(ref meshDummy2);

        var shaderDesc = new GraphicsShaderDescriptor
        {
            Name = "SharedTestShader",
            PropertyBufferSize = 96,
            Passes = Array.Empty<PassDescriptor>()
        };
        var shaderHandle = assetManager.ResourceManager.CreateShader(shaderDesc);
        var matHandle = assetManager.ResourceManager.CreateMaterial(shaderHandle, "SharedMat");

        var meshEntry1 = new DummyMeshAssetEntry(assetManager, resourceDatabase, resourceManager, meshGuid1, meshHandle1, "Mesh1");
        var meshEntry2 = new DummyMeshAssetEntry(assetManager, resourceDatabase, resourceManager, meshGuid2, meshHandle2, "Mesh2");
        var matEntry = new DummyMaterialAssetEntry(assetManager, resourceDatabase, resourceManager, matGuid, matHandle, "SharedMat");
        meshEntry1.AddRef();
        meshEntry2.AddRef();
        matEntry.AddRef();
        assetManager.RegisterEntryForTesting(meshGuid1, meshEntry1);
        assetManager.RegisterEntryForTesting(meshGuid2, meshEntry2);
        assetManager.RegisterEntryForTesting(matGuid, matEntry);

        var ms = new MemoryStream();
        var materialDependencyIndices = new int[] { 2, 2 };
        var header = new PrefabContentHeader
        {
            magic = PrefabContentHeader.MAGIC,
            version = PrefabContentHeader.VERSION,
            entityCount = 3,
            materialDependencyIndexCount = materialDependencyIndices.Length,
            componentTypeCount = 3,
            meshMaterialFixupCount = 2
        };

        ms.Write(new byte[sizeof(PrefabContentHeader)]);

        header.componentTypesOffset = ms.Position;
        var typeNames = new string[]
        {
            typeof(LocalTransform).FullName!,
            typeof(LocalToWorld).FullName!,
            typeof(MeshInstance).FullName!
        };
        for (var t = 0; t < typeNames.Length; t++)
        {
            var utf8 = Encoding.UTF8.GetBytes(typeNames[t]);
            var len = (ushort)utf8.Length;
            ms.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref len, 1)));
            ms.Write(utf8);
        }

        header.entitiesOffset = ms.Position;
        var writer = new PrefabFieldWriter();
        var rootHeader = new PrefabEntityHeader { parentIndex = -1, firstChildIndex = 1, nextSiblingIndex = -1, componentCount = 2 };
        ms.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref rootHeader, 1)));
        WriteLocalTransformComponent(ms, writer, 0, new LocalTransform { position = float3.zero, rotation = quaternion.identity, scale = new float3(1.0f) });
        WriteLocalToWorldComponent(ms, writer, 1, float4x4.identity);

        for (var e = 0; e < 2; e++)
        {
            var eHeader = new PrefabEntityHeader { parentIndex = 0, firstChildIndex = -1, nextSiblingIndex = e == 0 ? 2 : -1, componentCount = 3 };
            ms.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref eHeader, 1)));
            var lt = new LocalTransform { position = new float3(e * 2.0f, 0.0f, 0.0f), rotation = quaternion.identity, scale = new float3(1.0f) };
            WriteLocalTransformComponent(ms, writer, 0, in lt);
            WriteLocalToWorldComponent(ms, writer, 1, MathUtility.TRS(lt.position, quaternion.identity, new float3(1.0f)));
            WriteMeshInstanceComponent(ms, writer, 2, 0xCAFEBABEu, (uint)Ghost.Engine.ShadowCastingMode.On);
        }

        header.meshMaterialFixupsOffset = ms.Position;
        var fixups = new PrefabMeshMaterialFixup[]
        {
            new() { entityIndex = 1, meshDependencyIndex = 0, materialCount = 1, materialDependencyStartIndex = 0 },
            new() { entityIndex = 2, meshDependencyIndex = 1, materialCount = 1, materialDependencyStartIndex = 1 }
        };
        ms.Write(MemoryMarshal.AsBytes((Span<PrefabMeshMaterialFixup>)fixups));

        header.materialDependencyIndicesOffset = ms.Position;
        ms.Write(MemoryMarshal.AsBytes((Span<int>)materialDependencyIndices));

        ms.Position = 0;
        ms.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref header, 1)));

        var prefabBytes = ms.ToArray();
        var prefabGuid = Guid.NewGuid();
        var prefabEntry = new PrefabAssetEntry(assetManager, resourceDatabase, assetManager.ResourceManager, prefabGuid, new[] { meshGuid1, meshGuid2, matGuid }, "SharedMatPrefab");
        prefabEntry.AddRef();

        fixed (byte* p = prefabBytes)
        {
            var payload = AssetPayload.FromMappedMemory(p, prefabBytes.Length);
            var loadRes = prefabEntry.OnLoadContent(ref payload);
            Assert.IsTrue(loadRes.IsSuccess, loadRes.Message);
        }
        prefabEntry.State = AssetState.Ready;

        using var world = World.Create(jobScheduler, 100);
        var spawnRes = PrefabUtility.Instantiate(world, prefabEntry);
        Assert.IsTrue(spawnRes.IsSuccess, spawnRes.Message);

        var rootEntity = spawnRes.Value;
        var e0 = world.EntityManager.GetComponent<Hierarchy>(rootEntity).firstChild;
        var e1 = world.EntityManager.GetComponent<Hierarchy>(e0).nextSibling;
        Assert.IsTrue(e0.IsValid);
        Assert.IsTrue(e1.IsValid);

        ref readonly var mi0 = ref world.EntityManager.GetComponent<MeshInstance>(e0);
        ref readonly var mi1 = ref world.EntityManager.GetComponent<MeshInstance>(e1);

        Assert.AreEqual(meshHandle1, mi0.mesh);
        Assert.AreEqual(meshHandle2, mi1.mesh);
        Assert.IsTrue(mi0.materialPalette.IsValid);
        Assert.AreNotEqual(new Identifier<MaterialPalette>(0), mi0.materialPalette);
        Assert.AreEqual(mi0.materialPalette, mi1.materialPalette);
        Assert.AreEqual(0xCAFEBABEu, (uint)mi0.renderingLayerMask);
        Assert.AreEqual(Ghost.Engine.ShadowCastingMode.On, mi0.shadowCastingMode);
        Assert.AreEqual(0xCAFEBABEu, (uint)mi1.renderingLayerMask);
        Assert.AreEqual(Ghost.Engine.ShadowCastingMode.On, mi1.shadowCastingMode);

        prefabEntry.Release();
        meshEntry1.Release();
        meshEntry2.Release();
        matEntry.Release();
        assetManager.RemoveEntry(meshGuid1);
        assetManager.RemoveEntry(meshGuid2);
        assetManager.RemoveEntry(matGuid);
    }

    [TestMethod]
    public void Test_PrefabUtility_Instantiate_WithParentEntity()
    {
        using var engine = new MockingGraphicsEngine();
        using var renderDevice = new MockingRenderDevice();
        using var resourceDatabase = new MockingResourceDatabase();
        using var pipelineLibrary = new MockingPipelineLibrary();
        using var resourceAllocator = new MockingResourceAllocator(resourceDatabase);
        using var shaderLibrary = new ShaderLibrary(null, pipelineLibrary, null);
        using var resourceManager = new ResourceManager(renderDevice, resourceAllocator, resourceDatabase);
        using var jobScheduler = new JobScheduler(new JobSchedulerDesc { ThreadCount = 2, ThreadPriority = ThreadPriority.Normal, DependencyChainCapacity = 1024 });

        using var contentProvider = new MockingContentProvider();
        var streamingProcessor = new ResourceStreamingProcessor();
        using var assetManager = new AssetManager(resourceDatabase, resourceManager, contentProvider, streamingProcessor, jobScheduler, engine, shaderLibrary, 2);

        var ms = new MemoryStream();
        var header = new PrefabContentHeader
        {
            magic = PrefabContentHeader.MAGIC,
            version = PrefabContentHeader.VERSION,
            entityCount = 1,
            componentTypeCount = 2,
            meshMaterialFixupCount = 0
        };

        ms.Write(new byte[sizeof(PrefabContentHeader)]);

        header.componentTypesOffset = ms.Position;
        var typeNames = new string[] { typeof(LocalTransform).FullName!, typeof(LocalToWorld).FullName! };
        for (var t = 0; t < typeNames.Length; t++)
        {
            var utf8 = Encoding.UTF8.GetBytes(typeNames[t]);
            var len = (ushort)utf8.Length;
            ms.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref len, 1)));
            ms.Write(utf8);
        }

        header.entitiesOffset = ms.Position;
        var writer = new PrefabFieldWriter();
        var eHeader = new PrefabEntityHeader { parentIndex = -1, firstChildIndex = -1, nextSiblingIndex = -1, componentCount = 2 };
        ms.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref eHeader, 1)));
        WriteLocalTransformComponent(ms, writer, 0, new LocalTransform { position = new float3(1.0f, 2.0f, 3.0f), rotation = quaternion.identity, scale = new float3(1.0f) });
        WriteLocalToWorldComponent(ms, writer, 1, float4x4.identity);

        header.meshMaterialFixupsOffset = ms.Position;
        ms.Position = 0;
        ms.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref header, 1)));

        var prefabBytes = ms.ToArray();
        var prefabGuid = Guid.NewGuid();
        var prefabEntry = new PrefabAssetEntry(assetManager, resourceDatabase, assetManager.ResourceManager, prefabGuid, Array.Empty<Guid>(), "ChildPrefab");
        prefabEntry.AddRef();

        fixed (byte* p = prefabBytes)
        {
            var payload = AssetPayload.FromMappedMemory(p, prefabBytes.Length);
            var loadRes = prefabEntry.OnLoadContent(ref payload);
            Assert.IsTrue(loadRes.IsSuccess, loadRes.Message);
        }
        prefabEntry.State = AssetState.Ready;

        using var world = World.Create(jobScheduler, 100);

        var existingParent = world.EntityManager.CreateEntity();
        world.EntityManager.AddComponent(existingParent, new LocalTransform { position = new float3(10.0f, 0.0f, 0.0f), rotation = quaternion.identity, scale = new float3(1.0f) });
        world.EntityManager.AddComponent(existingParent, new LocalToWorld { matrix = MathUtility.TRS(new float3(10.0f, 0.0f, 0.0f), quaternion.identity, new float3(1.0f)) });

        var spawnRes = PrefabUtility.Instantiate(world, prefabEntry, existingParent);
        Assert.IsTrue(spawnRes.IsSuccess, spawnRes.Message);

        var childRoot = spawnRes.Value;
        Assert.IsTrue(world.EntityManager.HasComponent<Hierarchy>(childRoot));
        ref readonly var childH = ref world.EntityManager.GetComponent<Hierarchy>(childRoot);
        Assert.AreEqual(existingParent, childH.parent);

        Assert.IsTrue(world.EntityManager.HasComponent<Hierarchy>(existingParent));
        ref readonly var parentH = ref world.EntityManager.GetComponent<Hierarchy>(existingParent);
        Assert.AreEqual(childRoot, parentH.firstChild);

        prefabEntry.Release();
    }

    [TestMethod]
    public void Test_PrefabUtility_Instantiate_StandaloneSingleEntity()
    {
        using var engine = new MockingGraphicsEngine();
        using var renderDevice = new MockingRenderDevice();
        using var resourceDatabase = new MockingResourceDatabase();
        using var pipelineLibrary = new MockingPipelineLibrary();
        using var resourceAllocator = new MockingResourceAllocator(resourceDatabase);
        using var shaderLibrary = new ShaderLibrary(null, pipelineLibrary, null);
        using var resourceManager = new ResourceManager(renderDevice, resourceAllocator, resourceDatabase);
        using var jobScheduler = new JobScheduler(new JobSchedulerDesc { ThreadCount = 2, ThreadPriority = ThreadPriority.Normal, DependencyChainCapacity = 1024 });

        using var contentProvider = new MockingContentProvider();
        var streamingProcessor = new ResourceStreamingProcessor();
        using var assetManager = new AssetManager(resourceDatabase, resourceManager, contentProvider, streamingProcessor, jobScheduler, engine, shaderLibrary, 2);

        var ms = new MemoryStream();
        var header = new PrefabContentHeader
        {
            magic = PrefabContentHeader.MAGIC,
            version = PrefabContentHeader.VERSION,
            entityCount = 1,
            componentTypeCount = 2,
            meshMaterialFixupCount = 0
        };

        ms.Write(new byte[sizeof(PrefabContentHeader)]);

        header.componentTypesOffset = ms.Position;
        var typeNames = new string[] { typeof(LocalTransform).FullName!, typeof(LocalToWorld).FullName! };
        for (var t = 0; t < typeNames.Length; t++)
        {
            var utf8 = Encoding.UTF8.GetBytes(typeNames[t]);
            var len = (ushort)utf8.Length;
            ms.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref len, 1)));
            ms.Write(utf8);
        }

        header.entitiesOffset = ms.Position;
        var writer = new PrefabFieldWriter();
        var eHeader = new PrefabEntityHeader { parentIndex = -1, firstChildIndex = -1, nextSiblingIndex = -1, componentCount = 2 };
        ms.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref eHeader, 1)));
        WriteLocalTransformComponent(ms, writer, 0, new LocalTransform { position = new float3(1.0f, 2.0f, 3.0f), rotation = quaternion.identity, scale = new float3(1.0f) });
        WriteLocalToWorldComponent(ms, writer, 1, float4x4.identity);

        header.meshMaterialFixupsOffset = ms.Position;
        ms.Position = 0;
        ms.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref header, 1)));

        var prefabBytes = ms.ToArray();
        var prefabGuid = Guid.NewGuid();
        var prefabEntry = new PrefabAssetEntry(assetManager, resourceDatabase, assetManager.ResourceManager, prefabGuid, Array.Empty<Guid>(), "SinglePrefab");
        prefabEntry.AddRef();

        fixed (byte* p = prefabBytes)
        {
            var payload = AssetPayload.FromMappedMemory(p, prefabBytes.Length);
            var loadRes = prefabEntry.OnLoadContent(ref payload);
            Assert.IsTrue(loadRes.IsSuccess, loadRes.Message);
        }
        prefabEntry.State = AssetState.Ready;

        using var world = World.Create(jobScheduler, 100);

        var spawnRes = PrefabUtility.Instantiate(world, prefabEntry);
        Assert.IsTrue(spawnRes.IsSuccess, spawnRes.Message);

        var entity = spawnRes.Value;
        Assert.IsTrue(entity.IsValid);
        Assert.IsFalse(world.EntityManager.HasComponent<Hierarchy>(entity));
        Assert.IsTrue(world.EntityManager.HasComponent<LocalTransform>(entity));
        Assert.IsTrue(world.EntityManager.HasComponent<LocalToWorld>(entity));

        // Test fire-and-forget instantiate by count (caller does not care about receiving entity handles)
        var countOnlyRes = PrefabUtility.Instantiate(world, prefabEntry, 10, new float3(5, 5, 5), quaternion.identity, new float3(1));
        Assert.IsTrue(countOnlyRes.IsSuccess, countOnlyRes.Message);
        Span<Entity> batchEntities = stackalloc Entity[20];
        var batchRes = PrefabUtility.Instantiate(world, prefabEntry, batchEntities, new float3(1, 2, 3), quaternion.identity, new float3(1));
        Assert.IsTrue(batchRes.IsSuccess, batchRes.Message);
        for (var i = 0; i < batchEntities.Length; i++)
        {
            var e = batchEntities[i];
            Assert.IsTrue(e.IsValid);
            Assert.IsTrue(world.EntityManager.HasComponent<LocalTransform>(e));
            Assert.IsTrue(world.EntityManager.HasComponent<LocalToWorld>(e));
            ref readonly var trans = ref world.EntityManager.GetComponent<LocalTransform>(e);
            Assert.AreEqual(1.0f, trans.position.x);
        }

        prefabEntry.Release();
    }

    [TestMethod]
    public void Test_SubAsset_DirectResolutionAndLoading()
    {
        using var engine = new MockingGraphicsEngine();
        using var renderDevice = new MockingRenderDevice();
        using var resourceDatabase = new MockingResourceDatabase();
        using var pipelineLibrary = new MockingPipelineLibrary();
        using var resourceAllocator = new MockingResourceAllocator(resourceDatabase);
        using var shaderLibrary = new ShaderLibrary(null, pipelineLibrary, null);
        using var resourceManager = new ResourceManager(renderDevice, resourceAllocator, resourceDatabase);
        using var jobScheduler = new JobScheduler(new JobSchedulerDesc { ThreadCount = 2, ThreadPriority = ThreadPriority.Normal, DependencyChainCapacity = 1024 });

        using var contentProvider = new MockingContentProvider();
        var streamingProcessor = new ResourceStreamingProcessor();
        using var assetManager = new AssetManager(resourceDatabase, resourceManager, contentProvider, streamingProcessor, jobScheduler, engine, shaderLibrary, 2);

        var meshGuid = Guid.NewGuid();
        contentProvider.AddMockMesh(meshGuid);
        contentProvider.RegisterPath("Meshes/dragon#dragon_original", meshGuid);

        var entry = assetManager.ResolveAsset("Meshes/dragon#dragon_original");
        Assert.IsNotNull(entry);
        Assert.AreEqual(AssetType.Mesh, entry.AssetType);
        Assert.AreEqual(meshGuid, entry.AssetId);

        entry.Release();
    }

    [TestMethod]
    public void Test_MaterialAssetEntry_ReimportUpdatesInPlaceAndMarksDirty()
    {
        using var engine = new MockingGraphicsEngine();
        using var renderDevice = new MockingRenderDevice();
        using var resourceDatabase = new MockingResourceDatabase();
        using var pipelineLibrary = new MockingPipelineLibrary();
        using var resourceAllocator = new MockingResourceAllocator(resourceDatabase);
        using var shaderLibrary = new ShaderLibrary(null, pipelineLibrary, null);
        using var resourceManager = new ResourceManager(renderDevice, resourceAllocator, resourceDatabase);
        using var jobScheduler = new JobScheduler(new JobSchedulerDesc { ThreadCount = 2, ThreadPriority = ThreadPriority.Normal, DependencyChainCapacity = 1024 });

        using var contentProvider = new MockingContentProvider();
        var streamingProcessor = new ResourceStreamingProcessor();
        using var assetManager = new AssetManager(resourceDatabase, resourceManager, contentProvider, streamingProcessor, jobScheduler, engine, shaderLibrary, 2);

        var shaderDesc1 = new GraphicsShaderDescriptor { Name = "Shader1", PropertyBufferSize = 96, Passes = Array.Empty<PassDescriptor>() };
        var shaderDesc2 = new GraphicsShaderDescriptor { Name = "Shader2", PropertyBufferSize = 64, Passes = Array.Empty<PassDescriptor>() };
        var shaderHandle1 = resourceManager.CreateShader(shaderDesc1);
        var shaderHandle2 = resourceManager.CreateShader(shaderDesc2);
        var shaderGuid1 = Guid.NewGuid();
        var shaderGuid2 = Guid.NewGuid();

        assetManager.RegisterEntryForTesting(shaderGuid1, new DummyShaderAssetEntry(assetManager, resourceDatabase, resourceManager, shaderGuid1, shaderHandle1, "Shader1"));
        assetManager.RegisterEntryForTesting(shaderGuid2, new DummyShaderAssetEntry(assetManager, resourceDatabase, resourceManager, shaderGuid2, shaderHandle2, "Shader2"));

        var matGuid = Guid.NewGuid();
        var entry = new MaterialAssetEntry(assetManager, resourceDatabase, resourceManager, matGuid, Array.Empty<Guid>(), "ReimportMat");
        entry.AddRef();

        byte[] BuildMatPayload(Guid shaderGuid, float3 color, int propSize)
        {
            var bytes = new byte[sizeof(MaterialContentHeader) + propSize];
            fixed (byte* p = bytes)
            {
                *(MaterialContentHeader*)p = new MaterialContentHeader
                {
                    magic = MaterialContentHeader.MAGIC,
                    version = MaterialContentHeader.VERSION,
                    shaderId = shaderGuid,
                    propertyBufferSize = (uint)propSize,
                    textureFixupCount = 0,
                    propertyBufferOffset = sizeof(MaterialContentHeader),
                    textureFixupOffset = sizeof(MaterialContentHeader) + (uint)propSize
                };
                *(float3*)(p + sizeof(MaterialContentHeader)) = color;
            }
            return bytes;
        }

        var v1Bytes = BuildMatPayload(shaderGuid1, new float3(1.0f, 0.25f, 0.5f), 96);
        fixed (byte* p = v1Bytes)
        {
            var payload = AssetPayload.FromMappedMemory(p, v1Bytes.Length);
            Assert.IsTrue(entry.OnLoadContent(ref payload).IsSuccess);
        }
        entry.IncrementContentVersion();
        entry.State = AssetState.Ready;

        var originalHandle = entry.MaterialHandle;
        var initialVersion = entry.ContentVersion;
        Assert.IsTrue(originalHandle.IsValid);
        var matRef = resourceManager.GetMaterialReference(originalHandle);
        Assert.IsTrue(matRef.IsSuccess);
        Assert.IsTrue(matRef.Value.IsDirty);
        matRef.Value.ClearDirty();
        Assert.IsFalse(resourceManager.GetMaterialReference(originalHandle).Value.IsDirty);

        var v2Bytes = BuildMatPayload(shaderGuid1, new float3(0.2f, 0.8f, 0.4f), 96);
        var v2Staging = new MaterialAssetEntry(assetManager, resourceDatabase, resourceManager, matGuid, Array.Empty<Guid>(), "ReimportMat");
        v2Staging.IsStaging = true;
        fixed (byte* p = v2Bytes)
        {
            var payload = AssetPayload.FromMappedMemory(p, v2Bytes.Length);
            Assert.IsTrue(v2Staging.OnLoadContent(ref payload).IsSuccess);
        }
        Assert.IsTrue(entry.ReplaceFrom(v2Staging, default, null).IsSuccess);
        v2Staging.ReleaseResourcesForDiscard();
        entry.IncrementContentVersion();

        Assert.AreEqual(originalHandle, entry.MaterialHandle);
        Assert.IsGreaterThan(initialVersion, entry.ContentVersion);
        var updatedRef = resourceManager.GetMaterialReference(originalHandle);
        Assert.IsTrue(updatedRef.IsSuccess);
        Assert.IsTrue(updatedRef.Value.IsDirty);
        fixed (byte* pRaw = updatedRef.Value.GetRawPropertyCache())
        {
            var color = *(float3*)pRaw;
            Assert.AreEqual(0.2f, color.x);
            Assert.AreEqual(0.8f, color.y);
            Assert.AreEqual(0.4f, color.z);
        }

        var v3Bytes = BuildMatPayload(shaderGuid2, new float3(0.9f, 0.1f, 0.7f), 64);
        var v3Staging = new MaterialAssetEntry(assetManager, resourceDatabase, resourceManager, matGuid, Array.Empty<Guid>(), "ReimportMat");
        v3Staging.IsStaging = true;
        fixed (byte* p = v3Bytes)
        {
            var payload = AssetPayload.FromMappedMemory(p, v3Bytes.Length);
            Assert.IsTrue(v3Staging.OnLoadContent(ref payload).IsSuccess);
        }
        Assert.IsTrue(entry.ReplaceFrom(v3Staging, default, null).IsSuccess);
        v3Staging.ReleaseResourcesForDiscard();
        entry.IncrementContentVersion();

        Assert.AreNotEqual(originalHandle, entry.MaterialHandle);
        Assert.IsFalse(resourceManager.HasMaterial(originalHandle));
        Assert.IsTrue(resourceManager.HasMaterial(entry.MaterialHandle));
        Assert.IsTrue(resourceManager.GetMaterialReference(entry.MaterialHandle).Value.IsDirty);

        entry.Release();
        assetManager.RemoveEntry(shaderGuid1);
        assetManager.RemoveEntry(shaderGuid2);
    }

    [TestMethod]
    public void Test_AssetManager_ReimportAsset_UpdatesMaterialAndDependencies()
    {
        using var engine = new MockingGraphicsEngine();
        using var renderDevice = new MockingRenderDevice();
        using var resourceDatabase = new MockingResourceDatabase();
        using var pipelineLibrary = new MockingPipelineLibrary();
        using var resourceAllocator = new MockingResourceAllocator(resourceDatabase);
        using var shaderLibrary = new ShaderLibrary(null, pipelineLibrary, null);
        using var resourceManager = new ResourceManager(renderDevice, resourceAllocator, resourceDatabase);
        using var jobScheduler = new JobScheduler(new JobSchedulerDesc { ThreadCount = 2, ThreadPriority = ThreadPriority.Normal, DependencyChainCapacity = 1024 });

        using var contentProvider = new MockingContentProvider();
        var streamingProcessor = new ResourceStreamingProcessor();
        using var assetManager = new AssetManager(resourceDatabase, resourceManager, contentProvider, streamingProcessor, jobScheduler, engine, shaderLibrary, 2);

        var shaderDesc = new GraphicsShaderDescriptor { Name = "ReimportShader", PropertyBufferSize = 96, Passes = Array.Empty<PassDescriptor>() };
        var shaderHandle = resourceManager.CreateShader(shaderDesc);
        var shaderGuid = Guid.NewGuid();
        var dummyShaderEntry = new DummyShaderAssetEntry(assetManager, resourceDatabase, resourceManager, shaderGuid, shaderHandle, "ReimportShader");
        dummyShaderEntry.AddRef();
        assetManager.RegisterEntryForTesting(shaderGuid, dummyShaderEntry);

        var texGuid = Guid.NewGuid();
        contentProvider.AddMockTexture(texGuid);

        byte[] BuildMatBytes(float3 color, Guid textureGuid)
        {
            var fixupCount = textureGuid != Guid.Empty ? 1 : 0;
            var bytes = new byte[sizeof(MaterialContentHeader) + 96 + fixupCount * sizeof(MaterialTextureFixup)];
            fixed (byte* p = bytes)
            {
                *(MaterialContentHeader*)p = new MaterialContentHeader
                {
                    magic = MaterialContentHeader.MAGIC,
                    version = MaterialContentHeader.VERSION,
                    shaderId = shaderGuid,
                    propertyBufferSize = 96,
                    textureFixupCount = (uint)fixupCount,
                    propertyBufferOffset = sizeof(MaterialContentHeader),
                    textureFixupOffset = sizeof(MaterialContentHeader) + 96
                };
                *(float3*)(p + sizeof(MaterialContentHeader)) = color;
                if (fixupCount == 1)
                {
                    *(MaterialTextureFixup*)(p + sizeof(MaterialContentHeader) + 96) = new MaterialTextureFixup { byteOffset = 16, textureGuid = textureGuid };
                }
            }
            return bytes;
        }

        var matGuid = Guid.NewGuid();
        contentProvider.AddMockAsset(matGuid, new MockingContentProvider.MockAssetData
        {
            type = AssetType.Material,
            data = BuildMatBytes(new float3(0.1f, 0.2f, 0.3f), Guid.Empty),
            dependencies = Array.Empty<Guid>()
        });

        Assert.IsTrue(assetManager.TryResolveAsset(matGuid, out var resolved));
        jobScheduler.Wait(resolved.LoadJobHandle);
        Assert.AreEqual(AssetState.Ready, resolved.State);

        var matEntry = (MaterialAssetEntry)resolved;
        var initialHandle = matEntry.MaterialHandle;
        var initialVersion = matEntry.ContentVersion;
        resourceManager.GetMaterialReference(initialHandle).Value.ClearDirty();

        var committedEvents = new List<AssetCommittedEvent>();
        assetManager.AssetCommitted += ev => committedEvents.Add(ev);

        contentProvider.AddMockAsset(matGuid, new MockingContentProvider.MockAssetData
        {
            type = AssetType.Material,
            data = BuildMatBytes(new float3(0.8f, 0.6f, 0.4f), texGuid),
            dependencies = new[] { texGuid }
        });

        Assert.IsTrue(assetManager.TryResolveAsset(texGuid, out var texResolved));
        jobScheduler.Wait(texResolved.LoadJobHandle);
        texResolved.State = AssetState.Ready;

        assetManager.ReimportAsset(matGuid);
        Assert.IsTrue(assetManager.TryGetStagingEntry(matGuid, out var stagingEntry) && stagingEntry != null);
        // Live entry stays Ready while staging entry is in flight.
        Assert.AreEqual(AssetState.Ready, resolved.State);

        jobScheduler.Wait(stagingEntry.LoadJobHandle);
        Assert.AreEqual(AssetState.Ready, resolved.State);
        Assert.IsFalse(assetManager.TryGetStagingEntry(matGuid, out _));
        Assert.AreEqual(initialVersion + 1, matEntry.ContentVersion);
        Assert.HasCount(1, committedEvents);
        Assert.AreEqual(matGuid, committedEvents[0].AssetId);
        Assert.IsFalse(committedEvents[0].IdentityReplaced);

        Assert.AreEqual(initialHandle, matEntry.MaterialHandle);
        Assert.IsTrue(resourceManager.GetMaterialReference(initialHandle).Value.IsDirty);

        var rawProps = resourceManager.GetMaterialReference(initialHandle).Value.GetRawPropertyCache();
        fixed (byte* pRaw = rawProps)
        {
            var c = *(float3*)pRaw;
            Assert.AreEqual(0.8f, c.x);
            Assert.AreEqual(0.6f, c.y);
            Assert.AreEqual(0.4f, c.z);

            var expectedSrv = resourceDatabase.GetBindlessIndex(default(Handle<GPUTexture>).AsResource());
            if (assetManager.TryGetEntry(texGuid, out var loadedTex))
            {
                var texHandle = default(Handle<GPUTexture>);
                loadedTex.ReadAssetData(ref texHandle);
                expectedSrv = resourceDatabase.GetBindlessIndex(texHandle.AsResource());
            }
            Assert.AreEqual(expectedSrv, *(uint*)(pRaw + 16));
        }

        // Corrupt reimport must discard staging and leave live material intact and Ready.
        contentProvider.AddMockAsset(matGuid, new MockingContentProvider.MockAssetData
        {
            type = AssetType.Material,
            data = new byte[] { 1, 2, 3 },
            dependencies = Array.Empty<Guid>()
        });

        assetManager.ReimportAsset(matGuid);
        Assert.IsTrue(assetManager.TryGetStagingEntry(matGuid, out var badStaging) && badStaging != null);
        jobScheduler.Wait(badStaging.LoadJobHandle);

        Assert.AreEqual(AssetState.Ready, resolved.State);
        Assert.IsFalse(assetManager.TryGetStagingEntry(matGuid, out _));
        Assert.AreEqual(initialHandle, matEntry.MaterialHandle);
        Assert.AreEqual(initialVersion + 1, matEntry.ContentVersion);
        Assert.HasCount(1, committedEvents);

        texResolved.Release();
        resolved.Release();
        assetManager.RemoveEntry(shaderGuid);
    }

    [TestMethod]
    public void Test_AssetManager_Reimport_UnloadingLiveEntryDiscardsStagingSafely()
    {
        using var engine = new MockingGraphicsEngine();
        using var renderDevice = new MockingRenderDevice();
        using var resourceDatabase = new MockingResourceDatabase();
        using var pipelineLibrary = new MockingPipelineLibrary();
        using var resourceAllocator = new MockingResourceAllocator(resourceDatabase);
        using var shaderLibrary = new ShaderLibrary(null, pipelineLibrary, null);
        using var resourceManager = new ResourceManager(renderDevice, resourceAllocator, resourceDatabase);
        using var jobScheduler = new JobScheduler(new JobSchedulerDesc { ThreadCount = 2, ThreadPriority = ThreadPriority.Normal, DependencyChainCapacity = 1024 });

        using var contentProvider = new MockingContentProvider();
        var streamingProcessor = new ResourceStreamingProcessor();
        using var assetManager = new AssetManager(resourceDatabase, resourceManager, contentProvider, streamingProcessor, jobScheduler, engine, shaderLibrary, 2);

        var shaderDesc = new GraphicsShaderDescriptor { Name = "DiscardShader", PropertyBufferSize = 64, Passes = Array.Empty<PassDescriptor>() };
        var shaderHandle = resourceManager.CreateShader(shaderDesc);
        var shaderGuid = Guid.NewGuid();
        var dummyShaderEntry = new DummyShaderAssetEntry(assetManager, resourceDatabase, resourceManager, shaderGuid, shaderHandle, "DiscardShader");
        dummyShaderEntry.AddRef();
        assetManager.RegisterEntryForTesting(shaderGuid, dummyShaderEntry);

        byte[] BuildValidMat()
        {
            var bytes = new byte[sizeof(MaterialContentHeader) + 64];
            fixed (byte* p = bytes)
            {
                *(MaterialContentHeader*)p = new MaterialContentHeader
                {
                    magic = MaterialContentHeader.MAGIC,
                    version = MaterialContentHeader.VERSION,
                    shaderId = shaderGuid,
                    propertyBufferSize = 64,
                    propertyBufferOffset = sizeof(MaterialContentHeader),
                };
            }
            return bytes;
        }

        var matGuid = Guid.NewGuid();
        contentProvider.AddMockAsset(matGuid, new MockingContentProvider.MockAssetData
        {
            type = AssetType.Material,
            data = BuildValidMat(),
            dependencies = Array.Empty<Guid>()
        });

        Assert.IsTrue(assetManager.TryResolveAsset(matGuid, out var resolved));
        jobScheduler.Wait(resolved.LoadJobHandle);
        Assert.AreEqual(AssetState.Ready, resolved.State);

        var committedAfterUnload = false;
        assetManager.AssetCommitted += ev =>
        {
            if (ev.AssetId == matGuid)
            {
                committedAfterUnload = true;
            }
        };

        assetManager.ReimportAsset(matGuid);
        Assert.IsTrue(assetManager.TryGetStagingEntry(matGuid, out var staging) && staging != null);

        // Unload the live entry before staging commits.
        resolved.Release();
        Assert.IsFalse(assetManager.TryGetEntry(matGuid, out _));

        jobScheduler.Wait(staging.LoadJobHandle);

        Assert.IsFalse(committedAfterUnload);
        Assert.IsFalse(assetManager.TryGetStagingEntry(matGuid, out _));
        Assert.IsFalse(assetManager.TryGetEntry(matGuid, out _));

        assetManager.RemoveEntry(shaderGuid);
    }

    [TestMethod]
    public void Test_AssetManager_CrossTypeReimport_SwapsEntryTransfersRefsAndReimportsDependents()
    {
        using var engine = new MockingGraphicsEngine();
        using var renderDevice = new MockingRenderDevice();
        using var resourceDatabase = new MockingResourceDatabase();
        using var pipelineLibrary = new MockingPipelineLibrary();
        using var resourceAllocator = new MockingResourceAllocator(resourceDatabase);
        using var shaderLibrary = new ShaderLibrary(null, pipelineLibrary, null);
        using var resourceManager = new ResourceManager(renderDevice, resourceAllocator, resourceDatabase);
        using var jobScheduler = new JobScheduler(new JobSchedulerDesc { ThreadCount = 2, ThreadPriority = ThreadPriority.Normal, DependencyChainCapacity = 1024 });

        using var contentProvider = new MockingContentProvider();
        var streamingProcessor = new ResourceStreamingProcessor();
        using var assetManager = new AssetManager(resourceDatabase, resourceManager, contentProvider, streamingProcessor, jobScheduler, engine, shaderLibrary, 2);

        var shaderDesc = new GraphicsShaderDescriptor { Name = "CrossTypeShader", PropertyBufferSize = 64, Passes = Array.Empty<PassDescriptor>() };
        var shaderHandle = resourceManager.CreateShader(shaderDesc);
        var shaderGuid = Guid.NewGuid();
        var dummyShaderEntry = new DummyShaderAssetEntry(assetManager, resourceDatabase, resourceManager, shaderGuid, shaderHandle, "CrossTypeShader");
        dummyShaderEntry.AddRef();
        assetManager.RegisterEntryForTesting(shaderGuid, dummyShaderEntry);

        var targetGuid = Guid.NewGuid();
        var initialEntry = new TextureAssetEntry(assetManager, resourceDatabase, resourceManager, targetGuid, Array.Empty<Guid>(), "TargetTex", default);
        initialEntry.AddRef(); // external caller ref
        initialEntry.State = AssetState.Ready;
        assetManager.RegisterEntryForTesting(targetGuid, initialEntry);
        var initialVersion = initialEntry.ContentVersion;

        byte[] BuildMat()
        {
            var bytes = new byte[sizeof(MaterialContentHeader) + 64];
            fixed (byte* p = bytes)
            {
                *(MaterialContentHeader*)p = new MaterialContentHeader
                {
                    magic = MaterialContentHeader.MAGIC,
                    version = MaterialContentHeader.VERSION,
                    shaderId = shaderGuid,
                    propertyBufferSize = 64,
                    propertyBufferOffset = sizeof(MaterialContentHeader),
                };
            }
            return bytes;
        }

        var matGuid = Guid.NewGuid();
        contentProvider.AddMockAsset(matGuid, new MockingContentProvider.MockAssetData
        {
            type = AssetType.Material,
            data = BuildMat(),
            dependencies = new[] { targetGuid }
        });

        Assert.IsTrue(assetManager.TryResolveAsset(matGuid, out var matResolved));
        jobScheduler.Wait(matResolved.LoadJobHandle);
        Assert.AreEqual(AssetState.Ready, matResolved.State);
        Assert.AreEqual(2, initialEntry.RefCount); // external + material
        var matInitialVersion = matResolved.ContentVersion;

        // Build a minimal valid Scene payload so cross-type staging completes immediately without a GPU command buffer.
        var sceneBytes = new byte[sizeof(SceneContentHeader)];
        fixed (byte* p = sceneBytes)
        {
            *(SceneContentHeader*)p = new SceneContentHeader
            {
                magic = SceneContentHeader.MAGIC,
                version = SceneContentHeader.VERSION,
                stringsOffset = sizeof(SceneContentHeader),
                entitiesOffset = sizeof(SceneContentHeader),
                prefabInstancesOffset = sizeof(SceneContentHeader),
                componentsOffset = sizeof(SceneContentHeader),
                fieldsOffset = sizeof(SceneContentHeader),
                volumeOverridesOffset = sizeof(SceneContentHeader),
                materialDependencyIndicesOffset = sizeof(SceneContentHeader),
                nameOverridesOffset = sizeof(SceneContentHeader),
                addedComponentsOffset = sizeof(SceneContentHeader),
                removedComponentsOffset = sizeof(SceneContentHeader),
                propertyOverridesOffset = sizeof(SceneContentHeader),
                prefabVolumeOverridesOffset = sizeof(SceneContentHeader),
                dataBlobOffset = sizeof(SceneContentHeader),
            };
        }

        contentProvider.AddMockAsset(targetGuid, new MockingContentProvider.MockAssetData
        {
            type = AssetType.Scene,
            data = sceneBytes,
            dependencies = Array.Empty<Guid>()
        });

        var committedEvents = new List<AssetCommittedEvent>();
        assetManager.AssetCommitted += ev => committedEvents.Add(ev);

        assetManager.ReimportAsset(targetGuid);
        Assert.IsTrue(assetManager.TryGetStagingEntry(targetGuid, out var staging) && staging != null);
        Assert.AreEqual(AssetType.Scene, staging.AssetType);
        Assert.AreEqual(AssetState.Ready, initialEntry.State);

        jobScheduler.Wait(staging.LoadJobHandle);

        Assert.IsTrue(initialEntry.IsSuperseded);
        Assert.IsTrue(assetManager.TryGetLoadedAsset(targetGuid, out var replacement));
        Assert.AreSame(staging, replacement);
        Assert.AreEqual(AssetType.Scene, replacement.AssetType);
        Assert.AreEqual(AssetState.Ready, replacement.State);
        Assert.AreEqual(initialVersion + 1, replacement.ContentVersion);

        Assert.IsTrue(committedEvents.Any(e => e.AssetId == targetGuid && e.IdentityReplaced && e.AssetType == AssetType.Scene));

        // Option 1: dependent material may still be staging on a worker thread or already committed.
        if (assetManager.TryGetStagingEntry(matGuid, out var matStaging) && matStaging != null)
        {
            jobScheduler.Wait(matStaging.LoadJobHandle);
        }

        Assert.AreEqual(matInitialVersion + 1, matResolved.ContentVersion);
        Assert.IsTrue(committedEvents.Any(e => e.AssetId == matGuid && !e.IdentityReplaced));
        Assert.AreEqual(2, replacement.RefCount); // external + material after material dep swap

        // Releasing the superseded entry must not affect the replacement's refCount.
        initialEntry.Release();
        Assert.AreEqual(2, replacement.RefCount);

        matResolved.Release();
        Assert.AreEqual(1, replacement.RefCount);
        replacement.Release();
        Assert.IsFalse(assetManager.TryGetLoadedAsset(targetGuid, out _));

        assetManager.RemoveEntry(shaderGuid);
    }

    [TestMethod]
    public void Test_AssetManager_CrossTypeReimport_FailureKeepsLiveEntryAndDoesNotReimportDependents()
    {
        using var engine = new MockingGraphicsEngine();
        using var renderDevice = new MockingRenderDevice();
        using var resourceDatabase = new MockingResourceDatabase();
        using var pipelineLibrary = new MockingPipelineLibrary();
        using var resourceAllocator = new MockingResourceAllocator(resourceDatabase);
        using var shaderLibrary = new ShaderLibrary(null, pipelineLibrary, null);
        using var resourceManager = new ResourceManager(renderDevice, resourceAllocator, resourceDatabase);
        using var jobScheduler = new JobScheduler(new JobSchedulerDesc { ThreadCount = 2, ThreadPriority = ThreadPriority.Normal, DependencyChainCapacity = 1024 });

        using var contentProvider = new MockingContentProvider();
        var streamingProcessor = new ResourceStreamingProcessor();
        using var assetManager = new AssetManager(resourceDatabase, resourceManager, contentProvider, streamingProcessor, jobScheduler, engine, shaderLibrary, 2);

        var shaderDesc = new GraphicsShaderDescriptor { Name = "CrossTypeFailShader", PropertyBufferSize = 64, Passes = Array.Empty<PassDescriptor>() };
        var shaderHandle = resourceManager.CreateShader(shaderDesc);
        var shaderGuid = Guid.NewGuid();
        var dummyShaderEntry = new DummyShaderAssetEntry(assetManager, resourceDatabase, resourceManager, shaderGuid, shaderHandle, "CrossTypeFailShader");
        dummyShaderEntry.AddRef();
        assetManager.RegisterEntryForTesting(shaderGuid, dummyShaderEntry);

        var targetGuid = Guid.NewGuid();
        var initialEntry = new TextureAssetEntry(assetManager, resourceDatabase, resourceManager, targetGuid, Array.Empty<Guid>(), "TargetTexFail", default);
        initialEntry.AddRef();
        initialEntry.State = AssetState.Ready;
        assetManager.RegisterEntryForTesting(targetGuid, initialEntry);
        var initialVersion = initialEntry.ContentVersion;

        var matBytes = new byte[sizeof(MaterialContentHeader) + 64];
        fixed (byte* p = matBytes)
        {
            *(MaterialContentHeader*)p = new MaterialContentHeader
            {
                magic = MaterialContentHeader.MAGIC,
                version = MaterialContentHeader.VERSION,
                shaderId = shaderGuid,
                propertyBufferSize = 64,
                propertyBufferOffset = sizeof(MaterialContentHeader),
            };
        }

        var matGuid = Guid.NewGuid();
        contentProvider.AddMockAsset(matGuid, new MockingContentProvider.MockAssetData
        {
            type = AssetType.Material,
            data = matBytes,
            dependencies = new[] { targetGuid }
        });

        Assert.IsTrue(assetManager.TryResolveAsset(matGuid, out var matResolved));
        jobScheduler.Wait(matResolved.LoadJobHandle);
        var dummyCtx = default(RenderContext);
        streamingProcessor.ProcessPendingCommits(in dummyCtx);
        Assert.AreEqual(AssetState.Ready, matResolved.State);

        contentProvider.AddMockAsset(targetGuid, new MockingContentProvider.MockAssetData
        {
            type = AssetType.VirtualTexture,
            data = new byte[] { 1, 2, 3 },
            dependencies = Array.Empty<Guid>()
        });

        var committed = false;
        assetManager.AssetCommitted += ev =>
        {
            if (ev.AssetId == targetGuid)
            {
                committed = true;
            }
        };

        assetManager.ReimportAsset(targetGuid);
        Assert.IsTrue(assetManager.TryGetStagingEntry(targetGuid, out var staging) && staging != null);
        Assert.AreEqual(AssetType.VirtualTexture, staging.AssetType);

        jobScheduler.Wait(staging.LoadJobHandle);

        Assert.IsFalse(committed);
        Assert.IsFalse(initialEntry.IsSuperseded);
        Assert.AreEqual(AssetState.Ready, initialEntry.State);
        Assert.AreEqual(initialVersion, initialEntry.ContentVersion);
        Assert.IsTrue(assetManager.TryGetLoadedAsset(targetGuid, out var current) && ReferenceEquals(current, initialEntry));
        Assert.IsFalse(assetManager.TryGetStagingEntry(matGuid, out _));

        matResolved.Release();
        initialEntry.Release();
        assetManager.RemoveEntry(shaderGuid);
    }

    private sealed class DummyShaderAssetEntry : AssetEntry
    {
        private readonly Handle<Shader> _handle;
        public DummyShaderAssetEntry(AssetManager manager, IResourceDatabase resourceDatabase, ResourceManager resourceManager, Guid assetId, Handle<Shader> handle, string assetName)
            : base(manager, resourceDatabase, resourceManager, assetId, AssetType.Shader, Array.Empty<Guid>(), assetName)
        {
            _handle = handle;
            State = AssetState.Ready;
        }
        public override void ReadAssetData(Span<byte> dst) => MemoryMarshal.Write(dst, in _handle);
        public override void ReadAssetData<T>(ref T dst) => dst = System.Runtime.CompilerServices.Unsafe.BitCast<Handle<Shader>, T>(_handle);
    }

    private sealed class DummyMeshAssetEntry : AssetEntry
    {
        private readonly Handle<Mesh> _handle;
        public DummyMeshAssetEntry(AssetManager manager, IResourceDatabase resourceDatabase, ResourceManager resourceManager, Guid assetId, Handle<Mesh> handle, string assetName)
            : base(manager, resourceDatabase, resourceManager, assetId, AssetType.Mesh, Array.Empty<Guid>(), assetName)
        {
            _handle = handle;
            State = AssetState.Ready;
        }
        public override void ReadAssetData(Span<byte> dst) => MemoryMarshal.Write(dst, in _handle);
        public override void ReadAssetData<T>(ref T dst) => dst = System.Runtime.CompilerServices.Unsafe.BitCast<Handle<Mesh>, T>(_handle);
    }

    private sealed class DummyMaterialAssetEntry : AssetEntry
    {
        private readonly Handle<Material> _handle;
        public DummyMaterialAssetEntry(AssetManager manager, IResourceDatabase resourceDatabase, ResourceManager resourceManager, Guid assetId, Handle<Material> handle, string assetName)
            : base(manager, resourceDatabase, resourceManager, assetId, AssetType.Material, Array.Empty<Guid>(), assetName)
        {
            _handle = handle;
            State = AssetState.Ready;
        }
        public override void ReadAssetData(Span<byte> dst) => MemoryMarshal.Write(dst, in _handle);
        public override void ReadAssetData<T>(ref T dst) => dst = System.Runtime.CompilerServices.Unsafe.BitCast<Handle<Material>, T>(_handle);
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

    private static void WriteMeshInstanceComponent(Stream ms, PrefabFieldWriter writer, int typeIndex, uint renderingLayerMask, uint shadowCastingMode)
    {
        writer.Reset();
        writer.Write((ushort)PrefabMeshInstanceField.RenderingLayerMask, in renderingLayerMask);
        writer.Write((ushort)PrefabMeshInstanceField.ShadowCastingMode, in shadowCastingMode);
        WriteEncodedComponent(ms, typeIndex, writer.ToArray());
    }

    private static void WriteEncodedComponent(Stream ms, int typeIndex, byte[] data)
    {
        var compHeader = new PrefabComponentHeader { componentTypeIndex = typeIndex, dataSize = data.Length };
        ms.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref compHeader, 1)));
        ms.Write(data);
    }
}
