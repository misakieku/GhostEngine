using System;

namespace Ghost.Studio.Documents;

/// <summary>
/// Contract for file-backed multi-tab asset editors hosted inside the Studio <c>DocumentDock</c>.
/// </summary>
public interface IAssetDocumentTab
{
    string AssetPath { get; }
    string DisplayTitle { get; }
    bool IsDirty { get; }
    event Action? DirtyStateChanged;
    bool Save();
    void Revert();
}
