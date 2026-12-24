using Avalonia.Controls;
using Ghost.Editor.Core.Sync;
using Ghost.Engine.Components;
using Ghost.Studio.Panels;
using Ghost.Studio.SDK.Editors;

namespace Ghost.Studio.Editors;

/// <summary>
/// Custom inspector editor for <see cref="LocalToWorld"/> providing a collapsed translation preview.
/// </summary>
[CustomEditor(typeof(LocalToWorld))]
public sealed class LocalToWorldEditor : ComponentEditor
{
    public override Control BuildBody(ComponentEditorContext context)
    {
        return context.DrawDefaultInspector();
    }

    public override string? FormatHeaderSummary(ComponentNode component)
    {
        return component.Properties.Count > 0 ? InspectorPanelControl.FormatReadOnlyValue(component.Properties[0].Value) : null;
    }
}
