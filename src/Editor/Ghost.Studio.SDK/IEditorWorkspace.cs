using Avalonia.Controls;
using Ghost.AssetForge.Core.Services;
using Ghost.Editor.Core.Services;

namespace Ghost.Studio.SDK;

/// <summary>
/// Workspace service contract exposed to custom editor plugins and drawers without referencing <c>Ghost.Studio</c>.
/// </summary>
public interface IEditorWorkspace
{
    ProjectService ProjectService { get; }
    EditorAssetCatalog? AssetCatalog { get; }
    EditorSceneSession? SceneSession { get; }
    AssetImportService? AssetImportService { get; }
    ProjectFileWatcherService? FileWatcher { get; }
    Window OwnerWindow { get; }

    Action<string>? PingAssetInProject { get; }
    Action<string>? OpenAssetInEditor { get; }
    Action<IReadOnlyList<string>>? OpenImportSettings { get; }
    Action<IReadOnlyList<string>>? RequestReimportAssets { get; }
}
