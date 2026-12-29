using Avalonia.Controls;
using Ghost.AssetForge.Core.Services;
using Ghost.Editor.Core.Serialization;
using Ghost.Editor.Core.Services;
using Ghost.Editor.Core.Sync;
using Ghost.Entities;
using Ghost.Studio.SDK.Drawer;
using Ghost.Studio.SDK.Editors;
using Ghost.Studio.Services;
using Misaki.HighPerformance.Jobs;

namespace Ghost.Editor.Test;

[TestClass]
public class ProjectAssemblyLoadingTests
{
    private readonly struct LocalDrawerValue
    {
    }

    [CustomPropertyDrawer(typeof(LocalDrawerValue))]
    private sealed class LocalTestPropertyDrawer : PropertyDrawer
    {
        public override Control Draw(Func<object?> getter, Action<object?> applyLive, Action<object?, object?> commitChange, List<Action> liveRefreshers)
        {
            return new TextBlock { Text = "Custom" };
        }
    }

    private string _tempDir = string.Empty;

    [TestInitialize]
    public void Setup()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "GhostAssemblyLoadTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [TestCleanup]
    public void Teardown()
    {
        if (Directory.Exists(_tempDir))
        {
            try
            {
                Directory.Delete(_tempDir, recursive: true);
            }
            catch
            {
                // Ignore shadow-loaded DLLs held by this test process until exit.
            }
        }
    }

    [TestMethod]
    public void PropertyDrawerRegistry_DiscoversDrawerInAssembly()
    {
        var registry = PropertyDrawerRegistry.Default;
        registry.RegisterAssembly(typeof(LocalTestPropertyDrawer).Assembly);

        var drawer = registry.GetDrawer(typeof(LocalDrawerValue));
        Assert.IsNotNull(drawer);
        Assert.IsInstanceOfType<LocalTestPropertyDrawer>(drawer);
    }

    [TestMethod]
    public void PlayerHostProjectGenerator_GeneratesIdempotentlyAndHonorsLaunchProfileOverride()
    {
        using var bakerRegistry = new BakerRegistry();
        var service = new ProjectService(bakerRegistry);
        var projectDir = Path.Combine(_tempDir, "PlayerGenGame");
        var engineRoot = FindEngineRoot();
        service.CreateProject(projectDir, "PlayerGenGame", engineRoot);

        var playerCsproj = PlayerHostProjectGenerator.Generate(service, engineRoot);
        var programCs = Path.Combine(Path.GetDirectoryName(playerCsproj)!, "Program.cs");

        Assert.IsTrue(File.Exists(playerCsproj));
        Assert.IsTrue(File.Exists(programCs));

        var csprojText = File.ReadAllText(playerCsproj);
        StringAssert.Contains(csprojText, "<GhostProjectRole>Player</GhostProjectRole>");
        StringAssert.Contains(csprojText, "PlayerGenGame.Runtime.csproj");
        StringAssert.Contains(csprojText, Path.Combine(projectDir, "obj", "AssetCache"));
        StringAssert.Contains(csprojText, "<IsGameProject>true</IsGameProject>");
        Assert.IsFalse(csprojText.Contains("GhostEngineRoot", StringComparison.Ordinal), "Player.csproj should not hardcode GhostEngineRoot.");

        var programText = File.ReadAllText(programCs);
        StringAssert.Contains(programText, "DefaultLaunchProfile");

        var firstWriteUtc = File.GetLastWriteTimeUtc(playerCsproj);
        System.Threading.Thread.Sleep(25);
        var secondCsproj = PlayerHostProjectGenerator.Generate(service, engineRoot);
        Assert.AreEqual(playerCsproj, secondCsproj);
        Assert.AreEqual(firstWriteUtc, File.GetLastWriteTimeUtc(playerCsproj));

        var overrideProject = service.CurrentProject! with { LaunchProfileType = "PlayerGenGame.MyLaunchProfile" };
        File.WriteAllText(overrideProject.ProjectFilePath, System.Text.Json.JsonSerializer.Serialize(overrideProject, Ghost.AssetForge.Core.Models.ProjectContext.JsonOptions));
        service.OpenProject(overrideProject.ProjectFilePath);
        PlayerHostProjectGenerator.Generate(service, engineRoot);
        var overrideProgramText = File.ReadAllText(programCs);
        StringAssert.Contains(overrideProgramText, "EngineRunner.Run<global::PlayerGenGame.MyLaunchProfile>()");
    }

    [TestMethod]
    public void ProjectAssemblyLoader_BuildsShadowLoadsAndRoundTripsCustomComponent()
    {
        var engineRoot = FindEngineRoot();
        Assert.IsFalse(string.IsNullOrEmpty(engineRoot), "Could not locate GhostEngine root.");

        using var bakerRegistry = new BakerRegistry();
        var service = new ProjectService(bakerRegistry);
        var projectDir = Path.Combine(_tempDir, "PluginSampleGame");
        service.CreateProject(projectDir, "PluginSampleGame", engineRoot);

        var runtimeSource = """
using Ghost.Entities;

namespace PluginSampleGame;

public struct TestHealthComponent : IComponentData
{
    public float current;
    public float max;
}

public struct TestBadgeValue
{
    public int tier;
}
""";
        var editorSource = """
using Avalonia.Controls;
using Ghost.Studio.SDK.Drawer;
using Ghost.Studio.SDK.Editors;
using PluginSampleGame;

namespace PluginSampleGame.Editor;

[CustomEditor(typeof(TestHealthComponent))]
public sealed class TestHealthComponentEditor : ComponentEditor
{
    public override Control BuildBody(ComponentEditorContext context)
    {
        return new TextBlock { Text = "HealthEditor" };
    }
}

[CustomPropertyDrawer(typeof(TestBadgeValue))]
public sealed class TestBadgePropertyDrawer : PropertyDrawer
{
    public override Control Draw(Func<object?> getter, Action<object?> applyLive, Action<object?, object?> commitChange, List<Action> liveRefreshers)
    {
        return new TextBlock { Text = "BadgeDrawer" };
    }
}
""";

        File.WriteAllText(Path.Combine(projectDir, "Runtime", "Components.cs"), runtimeSource);
        File.WriteAllText(Path.Combine(projectDir, "Editor", "HealthEditor.cs"), editorSource);

        // Verify building resolves GhostEngineRoot via Directory.Build.props + .ghostengine.local.props without passing engineRoot.
        var loader = new ProjectAssemblyLoader();
        var loaded = loader.LoadProjectAssemblies(service.CurrentProject, build: true, engineRoot: string.Empty);
        Assert.IsTrue(loaded, loader.LastBuildError ?? "LoadProjectAssemblies failed.");
        Assert.IsTrue(loader.HasLoadedProjectAssemblies);
        Assert.HasCount(2, loader.LoadedAssemblies);

        var runtimeAsm = loader.LoadedAssemblies.First(a => a.GetName().Name == "PluginSampleGame.Runtime");
        var editorAsm = loader.LoadedAssemblies.First(a => a.GetName().Name == "PluginSampleGame.Editor");
        var healthType = runtimeAsm.GetType("PluginSampleGame.TestHealthComponent", throwOnError: true)!;
        var badgeType = runtimeAsm.GetType("PluginSampleGame.TestBadgeValue", throwOnError: true)!;

        // Verify shadow-copy leaves bin/ unlocked and writable.
        var builtEditorDll = Path.Combine(projectDir, "Editor", "bin", "x64", "Debug_Editor", "net11.0", "PluginSampleGame.Editor.dll");
        if (!File.Exists(builtEditorDll))
        {
            builtEditorDll = Path.Combine(projectDir, "Editor", "bin", "Debug_Editor", "net11.0", "PluginSampleGame.Editor.dll");
        }

        Assert.IsTrue(File.Exists(builtEditorDll), $"Expected built editor dll under {projectDir}/Editor/bin.");
        using (var writeCheck = File.Open(builtEditorDll, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.IsTrue(writeCheck.CanWrite);
        }

        // Verify module initializer registered the user component immediately.
        var compId = ComponentRegistry.GetComponentID(healthType);
        Assert.IsFalse(compId.IsInvalid, "User component was not registered in ComponentRegistry on load.");

        // Verify editor registries discovered component, custom editor, and custom property drawer.
        var discoveredTypes = ComponentNodeFactory.DiscoverComponentTypes();
        Assert.IsTrue(discoveredTypes.Contains(healthType), "ComponentNodeFactory did not discover user component.");

        var customEditor = ComponentEditorRegistry.Default.GetEditor(healthType);
        Assert.IsNotNull(customEditor);
        Assert.AreEqual(editorAsm, customEditor.GetType().Assembly);

        var customDrawer = PropertyDrawerRegistry.Default.GetDrawer(badgeType);
        Assert.IsNotNull(customDrawer);
        Assert.AreEqual(editorAsm, customDrawer.GetType().Assembly);

        // Verify SceneSerializer round-trip of the user component and field values.
        using var scheduler = new JobScheduler(new JobSchedulerDesc { ThreadCount = 1, ThreadPriority = ThreadPriority.Normal, DependencyChainCapacity = 64 });
        using var world = World.Create(scheduler, 64);
        var bridge = new EditorSyncBridge { World = world };

        var entity = world.EntityManager.CreateEntity();
        var entityNode = new EntityNode(bridge.AllocateEntityId(), "Hero", new List<ComponentNode>())
        {
            EditorGuid = Guid.NewGuid(),
            SceneId = 0,
            EcsEntity = entity,
        };
        bridge.RegisterEntityMapping(entity, entityNode.Id);
        bridge.RegisterEntityGuid(entity, entityNode.EditorGuid);

        var compNode = ComponentNodeFactory.CreateComponentNode(healthType, entityNode, null, bridge);
        compNode.FindProperty("current")!.ApplyValue(42.5f);
        compNode.FindProperty("max")!.ApplyValue(100.0f);
        ((List<ComponentNode>)entityNode.Components).Add(compNode);

        var doc = SceneSerializer.SaveToDocument(new[] { entityNode }, bridge);
        Assert.HasCount(1, doc.Entities);

        var loadBridge = new EditorSyncBridge { World = world };
        var loadRes = SceneSerializer.LoadFromDocument(world, loadBridge, doc);
        Assert.IsTrue(loadRes.IsSuccess, loadRes.Message);
        Assert.HasCount(1, loadBridge.Entities);

        var restoredComp = loadBridge.Entities[0].Components.FirstOrDefault(c => c.ComponentType == healthType);
        Assert.IsNotNull(restoredComp);
        Assert.AreEqual(42.5f, (float)restoredComp.FindProperty("current")!.Value!);
        Assert.AreEqual(100.0f, (float)restoredComp.FindProperty("max")!.Value!);
    }

    private static string FindEngineRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "GhostEngine.slnx"))
                && File.Exists(Path.Combine(dir.FullName, "src", "GhostEngine.targets")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        return string.Empty;
    }
}
