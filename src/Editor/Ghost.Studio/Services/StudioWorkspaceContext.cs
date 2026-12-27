using Avalonia.Controls;
using Avalonia.Input;
using Ghost.AssetForge.Core.Services;
using Ghost.Editor.Core.Audio;
using Ghost.Editor.Core.Rendering;
using Ghost.Editor.Core.Services;
using Ghost.Editor.Core.Sync;
using Ghost.Engine;
using Ghost.Studio.Host;
using Ghost.Studio.SDK;

namespace Ghost.Studio.Services;

/// <summary>
/// Shared editor workspace service locator and cross-panel action hub for <c>Ghost.Studio</c>.
/// </summary>
public sealed class StudioWorkspaceContext : IEditorWorkspace
{
    public const string ASSET_PATH_FORMAT = "Ghost.ProjectAssetPath";
    public const string HIERARCHY_ENTITY_FORMAT = "Ghost.HierarchyEntityId";

    public static readonly DataFormat<string> AssetPathDataFormat = DataFormat.CreateStringApplicationFormat(ASSET_PATH_FORMAT);
    public static readonly DataFormat<string> HierarchyEntityDataFormat = DataFormat.CreateStringApplicationFormat(HIERARCHY_ENTITY_FORMAT);

    public ProjectService ProjectService { get; }
    public EditorViewportInputState ViewportInputState { get; }
    public Window OwnerWindow { get; }
    public EditorEngineHost? Host { get; private set; }
    public EditorAssetCatalog? AssetCatalog => Host?.AssetCatalog;
    public EditorSceneSession? SceneSession => Host?.SceneSession;
    public AssetImportService? AssetImportService => Host?.AssetImportService;
    public ProjectFileWatcherService? FileWatcher => Host?.FileWatcher;
    public EditorAudioPreviewService? AudioPreviewService => Host?.AudioPreviewService;

    public event Action<EditorEngineHost>? HostReady;
    public event Action? SyncTick;
    public event Action? ProjectSwitched;

    public Func<ushort, bool, Task<bool>>? SaveSceneAsync { get; set; }
    public Func<SceneNode, Task>? UnloadSceneAsync { get; set; }
    public Func<string, SceneLoadingType, Task>? OpenSceneAsync { get; set; }
    public Action<string>? PingAssetInProject { get; set; }
    public Action<string>? OpenAssetInEditor { get; set; }
    public Action<string>? OpenAnimationEditor { get; set; }
    public Action<IReadOnlyList<string>>? OpenImportSettings { get; set; }
    public Action<IReadOnlyList<string>>? RequestReimportAssets { get; set; }
    public Func<IReadOnlyList<string>, Task<bool>>? DeleteAssetsAsync { get; set; }
    public Func<string, Task>? CreateSceneInDirectoryAsync { get; set; }
    public Action? RefreshAfterSceneWrite { get; set; }

    public StudioWorkspaceContext(ProjectService projectService, EditorViewportInputState viewportInputState, Window ownerWindow)
    {
        ProjectService = projectService;
        ViewportInputState = viewportInputState;
        OwnerWindow = ownerWindow;
    }

    public void SetHost(EditorEngineHost host)
    {
        Host = host;
        HostReady?.Invoke(host);
    }

    public void NotifySyncTick()
    {
        SyncTick?.Invoke();
    }

    public void NotifyProjectSwitched()
    {
        ProjectSwitched?.Invoke();
    }
}
