using Ghost.AssetForge.Core.Bakers;
using Ghost.AssetForge.Core.Models;
using Ghost.AssetForge.Core.Services;
using Ghost.Core;
using Ghost.Editor.Core.Assets;
using Ghost.Editor.Core.Commands;
using Ghost.Editor.Core.Icons;
using Ghost.Editor.Core.Serialization;
using Ghost.Editor.Core.Services;
using Ghost.Editor.Core.Sync;
using Ghost.Engine.Components;
using Ghost.Entities;
using Ghost.Studio.Editors;
using Ghost.Studio.SDK.Editors;
using Avalonia.Controls;
using Misaki.HighPerformance.Jobs;
using System.Numerics;
using System.Text.Json;

namespace Ghost.Editor.Test;

[TestClass]
[DoNotParallelize]
public class StudioIntegrationTests
{
    [TestMethod]
    public void EditorContentProviderAndCatalog_ResolveProjectAndBuiltInAssets()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"GhostStudioTest_{Guid.NewGuid():N}");
        try
        {
            using var bakerRegistry = new BakerRegistry();
            var projectService = new ProjectService(bakerRegistry);
            projectService.CreateProject(tempRoot, "TestProj");

            var matDir = Path.Combine(projectService.AssetDirectories[0], "Materials");
            Directory.CreateDirectory(matDir);
            var gmatPath = Path.Combine(matDir, "Brick.gmat");
            File.WriteAllText(gmatPath, """{ "Version": 1, "Properties": { "roughness": 0.35 } }""");

            var meta = projectService.GetOrCreateMetadata(gmatPath);
            Assert.IsNotNull(meta);
            projectService.SaveMetadata(gmatPath + ".meta", meta);

            var bakeService = new BakeService(projectService.GetContext(), bakerRegistry);
            var bakeResult = bakeService.BakeProjectAsync(new BakeConfig { ForceRebake = true }).GetAwaiter().GetResult();
            Assert.AreEqual(0, bakeResult.Failed);
            Assert.IsGreaterThan(0, bakeResult.Succeeded);

            var builtInManifest = Path.Combine(AppContext.BaseDirectory, "BuiltInAssets", "manifest.json");
            using var provider = new EditorContentProvider(projectService, builtInManifest);
            Assert.IsTrue(provider.HasAsset(meta.Id));
            Assert.AreEqual(AssetType.Material, provider.GetAssetType(meta.Id));
            Assert.AreEqual(meta.Id, provider.VirtualPathToGuid("Materials/Brick"));
            Assert.AreEqual("Materials/Brick", provider.VirtualPathFromGuid(meta.Id));

            var openRes = provider.OpenReadAsync(meta.Id);
            Assert.IsTrue(openRes.IsSuccess, openRes.Message);
            Assert.IsTrue(openRes.Value.IsValid);
            using (var payload = openRes.Value)
            {
                var header = payload.Read<MaterialContentHeader>(0);
                Assert.AreEqual(MaterialContentHeader.MAGIC, header.magic);
                Assert.AreEqual(MaterialContentHeader.VERSION, header.version);
            }

            var cubeMatGuid = provider.VirtualPathToGuid("EngineResources/Meshes/cube#Materials/Material_0");
            var cubeMatOpen = provider.OpenReadAsync(cubeMatGuid);
            Assert.IsTrue(cubeMatOpen.IsSuccess, cubeMatOpen.Message);
            Assert.IsTrue(cubeMatOpen.Value.IsValid);
            using (var cubeMatPayload = cubeMatOpen.Value)
            {
                var cubeHeader = cubeMatPayload.Read<MaterialContentHeader>(0);
                Assert.AreEqual(MaterialContentHeader.MAGIC, cubeHeader.magic);
                Assert.AreEqual(MaterialContentHeader.VERSION, cubeHeader.version);
            }

            var catalog = new EditorAssetCatalog(projectService, provider);
            Assert.IsTrue(catalog.TryGetByGuid(meta.Id, out var catEntry));
            Assert.AreEqual(AssetType.Material, catEntry.AssetType);
            Assert.IsFalse(catEntry.IsBuiltIn);

            var shaders = new List<EditorAssetCatalog.Entry>();
            catalog.GetAssets(AssetType.Shader, shaders);
            Assert.IsNotEmpty(shaders);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [TestMethod]
    public void MaterialDocument_LoadsSavesRebakesAndResolvesSemantics()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"GhostMatEditorTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            using var bakerRegistry = new BakerRegistry();
            var projectService = new ProjectService(bakerRegistry);
            projectService.CreateProject(tempRoot, "MatEditorProj");

            var assetDir = projectService.AssetDirectories[0];
            var gmatPath = Path.Combine(assetDir, "Hero.gmat");
            File.WriteAllText(gmatPath, """
            {
              "Version": 1,
              "Properties": {
                "roughness": 0.25,
                "baseColor": [0.9, 0.2, 0.1]
              }
            }
            """);

            var meta = projectService.GetOrCreateMetadata(gmatPath);
            Assert.IsNotNull(meta);
            projectService.SaveMetadata(gmatPath + ".meta", meta);

            using var importService = new AssetImportService(projectService);
            using var bakedSignal = new ManualResetEventSlim(false);
            IReadOnlyList<Guid>? bakedGuids = null;
            importService.ProjectAssetsBaked += guids =>
            {
                bakedGuids = guids;
                bakedSignal.Set();
            };

            var doc = JsonSerializer.Deserialize(File.ReadAllText(gmatPath), MaterialAssetDocumentContext.Default.MaterialAssetDocument);
            Assert.IsNotNull(doc);
            File.WriteAllText(gmatPath, JsonSerializer.Serialize(doc, MaterialAssetDocumentContext.Default.MaterialAssetDocument));
            importService.EnqueueReimport(gmatPath, forceRebake: true);

            Assert.IsTrue(bakedSignal.Wait(TimeSpan.FromSeconds(10)));
            Assert.IsNotNull(bakedGuids);
            Assert.Contains(meta.Id, bakedGuids);

            var trackedBridge = new EditorSyncBridge();
            var trackedEntity = new EntityNode(10, "Tracked", Array.Empty<ComponentNode>());
            var trackedComp = new ComponentNode("MeshInstance", typeof(MeshInstance), trackedEntity, Array.Empty<PropertyNode>());
            var trackedMeshProp = new AssetPropertyNode("mesh", typeof(Handle<Ghost.Graphics.Core.Mesh>), trackedComp, null, static _ => { }, trackedBridge);
            var trackedPaletteProp = new MaterialPalettePropertyNode("materialPalette", typeof(Identifier<Ghost.Graphics.Services.MaterialPalette>), trackedComp, null, static _ => { }, trackedBridge);
            Assert.IsNotNull(trackedMeshProp);
            Assert.IsNotNull(trackedPaletteProp);
            trackedBridge.ReleaseAllTrackedResources();

            var semantics = MaterialPropertyPacker.GetShaderSemantics(Guid.Empty, projectService.AssetDirectories);
            Assert.IsNotNull(semantics);
            var expanded = MaterialPropertyPacker.CollectAllProperties(semantics);
            Assert.IsTrue(expanded.Any(p => p.name == "roughness"));
            Assert.IsTrue(expanded.Any(p => p.name == "baseColorMap"));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [TestMethod]
    public void EditorSceneSession_LoadsDefaultSceneAndUnpackPrefabSupportsUndo()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"GhostStudioSceneTest_{Guid.NewGuid():N}");
        try
        {
            using var bakerRegistry = new BakerRegistry();
            var projectService = new ProjectService(bakerRegistry);
            projectService.CreateProject(tempRoot, "SceneProj");

            var scenesDir = Path.Combine(projectService.AssetDirectories[0], "Scenes");
            var catalog = new EditorAssetCatalog(projectService);
            var bridge = new EditorSyncBridge();
            var session = new EditorSceneSession(projectService, catalog, bridge);

            var createdScenePath = session.CreateEmptySceneAsset(scenesDir, "Main");
            Assert.IsTrue(File.Exists(createdScenePath));
            Assert.IsTrue(File.Exists(createdScenePath + ".meta"));

            var sceneNode = new SceneNode(-1, "Main", 0, createdScenePath, false, 0);
            var theme = new HierarchyThemeColors(Vector4.One, Vector4.One, Vector4.One, Vector4.One, Vector4.One, Vector4.One);
            var sceneVisual = HierarchyVisualRegistry.Default.Resolve(sceneNode, in theme);
            Assert.AreEqual(EditorIcons.SCENE, sceneVisual.IconGlyph);

            using var scheduler = new JobScheduler(new JobSchedulerDesc { ThreadCount = 1, ThreadPriority = ThreadPriority.Normal, DependencyChainCapacity = 64 });
            using var world = World.Create(scheduler, 64);
            bridge.World = world;

            var doc = new SceneAssetDocument
            {
                Entities = new List<SceneEntityRecord>
                {
                    new() { Guid = Guid.NewGuid(), Name = "BootMarker" }
                }
            };
            SceneSerializer.WriteDocumentToFile(createdScenePath, doc);

            projectService.SetDefaultScene("Scenes/Main.gscene");
            Assert.IsTrue(session.TryLoadDefaultSceneOnStartup(world));
            Assert.AreEqual(1, bridge.EntityCount);
            Assert.AreEqual("BootMarker", bridge.Entities[0].Name);

            var instanceGuid = Guid.NewGuid();
            var prefabNode = bridge.Entities[0];
            prefabNode.PrefabLink = new PrefabLinkInfo(instanceGuid, Guid.NewGuid(), 0);

            var history = new CommandHistory();
            history.Execute(new UnpackPrefabCommand(instanceGuid, bridge));
            Assert.IsNull(prefabNode.PrefabLink);

            history.Undo();
            Assert.IsNotNull(prefabNode.PrefabLink);
            Assert.AreEqual(instanceGuid, prefabNode.PrefabLink.InstanceGuid);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [TestMethod]
    public void EditorSceneSession_ProjectSwitchReloadsDefaultScene()
    {
        var tempRootA = Path.Combine(Path.GetTempPath(), $"GhostStudioSwitchA_{Guid.NewGuid():N}");
        var tempRootB = Path.Combine(Path.GetTempPath(), $"GhostStudioSwitchB_{Guid.NewGuid():N}");
        try
        {
            using var bakerRegistry = new BakerRegistry();
            var projectService = new ProjectService(bakerRegistry);
            projectService.CreateProject(tempRootA, "ProjA");

            var catalog = new EditorAssetCatalog(projectService);
            var bridge = new EditorSyncBridge();
            var session = new EditorSceneSession(projectService, catalog, bridge);

            using var scheduler = new JobScheduler(new JobSchedulerDesc { ThreadCount = 1, ThreadPriority = ThreadPriority.Normal, DependencyChainCapacity = 64 });
            using var world = World.Create(scheduler, 64);

            projectService.CreateProject(tempRootB, "ProjB");
            var sceneBPath = Path.Combine(projectService.AssetDirectories[0], "Scenes", "StartB.gscene");
            Directory.CreateDirectory(Path.GetDirectoryName(sceneBPath)!);
            var docB = new SceneAssetDocument
            {
                Entities = new List<SceneEntityRecord>
                {
                    new() { Guid = Guid.NewGuid(), Name = "StartBEntity" }
                }
            };
            SceneSerializer.WriteDocumentToFile(sceneBPath, docB);
            projectService.SetDefaultScene("Scenes/StartB.gscene");

            session.HandleProjectSwitched(world);
            Assert.AreEqual(1, bridge.EntityCount);
            Assert.AreEqual("StartBEntity", bridge.Entities[0].Name);
            Assert.IsFalse(bridge.AnySceneDirty);
        }
        finally
        {
            if (Directory.Exists(tempRootA))
            {
                Directory.Delete(tempRootA, recursive: true);
            }

            if (Directory.Exists(tempRootB))
            {
                Directory.Delete(tempRootB, recursive: true);
            }
        }
    }

    private sealed class DummyEditorTarget
    {
    }

    [CustomEditor(typeof(DummyEditorTarget), priority: 1)]
    private sealed class LowPriorityDummyEditor : ComponentEditor
    {
        public override Control BuildBody(ComponentEditorContext context) => new Border();
    }

    [CustomEditor(typeof(DummyEditorTarget), priority: 10)]
    private sealed class HighPriorityDummyEditor : ComponentEditor
    {
        public override Control BuildBody(ComponentEditorContext context) => new Border();
    }

    [TestMethod]
    public void ComponentEditorRegistry_DiscoversBuiltInEditorsAndRespectsPriority()
    {
        var registry = ComponentEditorRegistry.Default;
        Assert.IsInstanceOfType<RenderVolumeDataContainerEditor>(registry.GetEditor(typeof(RenderVolumeDataContainer)));
        Assert.IsInstanceOfType<LocalToWorldEditor>(registry.GetEditor(typeof(LocalToWorld)));

        var localRegistry = new ComponentEditorRegistry();
        localRegistry.Register(new HighPriorityDummyEditor());
        localRegistry.Register(new LowPriorityDummyEditor());
        Assert.IsInstanceOfType<HighPriorityDummyEditor>(localRegistry.GetEditor(typeof(DummyEditorTarget)));
    }
}
