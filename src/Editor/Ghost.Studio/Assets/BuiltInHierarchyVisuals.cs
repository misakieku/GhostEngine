using Ghost.Editor.Core.Sync;
using Ghost.Engine.Components;
using Ghost.Studio.Backend;
using System.Runtime.CompilerServices;

namespace Ghost.Studio.Assets;

/// <summary>
/// Built-in structural rules and engine component icon registrations for <see cref="HierarchyVisualRegistry"/>.
/// </summary>
internal static class BuiltInHierarchyVisuals
{
    internal sealed class SceneNodeVisualRule : IHierarchyVisualRule
    {
        public int Priority => 1000;

        public bool TryResolve(HierarchyNode node, in HierarchyThemeColors theme, out HierarchyVisualDescriptor descriptor)
        {
            if (node is SceneNode)
            {
                descriptor = new HierarchyVisualDescriptor(EditorIcons.SCENE, theme.SemanticWarning, theme.TextPrimary);
                return true;
            }

            descriptor = default;
            return false;
        }
    }

    internal sealed class PrefabInstanceVisualRule : IHierarchyVisualRule
    {
        public int Priority => 500;

        public bool TryResolve(HierarchyNode node, in HierarchyThemeColors theme, out HierarchyVisualDescriptor descriptor)
        {
            if (node is EntityNode entity && entity.PrefabLink != null)
            {
                descriptor = new HierarchyVisualDescriptor(EditorIcons.CUBE, theme.AccentHovered, theme.AccentHovered);
                return true;
            }

            descriptor = default;
            return false;
        }
    }

    [ModuleInitializer]
    internal static void RegisterBuiltInVisuals()
    {
        var registry = HierarchyVisualRegistry.Default;
        registry.SetDefaultEntityGlyph(EditorIcons.ENTITY);

        registry.RegisterNodeRule(new SceneNodeVisualRule());
        registry.RegisterNodeRule(new PrefabInstanceVisualRule());

        registry.RegisterComponent<DirectionalLight>(EditorIcons.DIRECTIONAL_LIGHT, static _ => HierarchyThemeColors.FromRgba(0xF5, 0xC4, 0x51), priority: 20);
        registry.RegisterComponent<PunctualLight>(EditorIcons.PUNCTUAL_LIGHT, static _ => HierarchyThemeColors.FromRgba(0xF5, 0xC4, 0x51), priority: 20);
        registry.RegisterComponent<Camera>(EditorIcons.CAMERA, static t => t.Accent, priority: 20);
        registry.RegisterComponent<RenderVolume>(EditorIcons.LAYERS, static _ => HierarchyThemeColors.FromRgba(0xB8, 0x8A, 0xE8), priority: 15);
        registry.RegisterComponent<MeshInstance>(EditorIcons.CUBE, static _ => HierarchyThemeColors.FromRgba(0x6C, 0xB8, 0xFF), priority: 10);
    }
}
