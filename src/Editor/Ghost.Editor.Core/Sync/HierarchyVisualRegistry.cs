using Ghost.Core;
using Ghost.Editor.Core.Assets;
using System.Numerics;
using System.Reflection;

namespace Ghost.Editor.Core.Sync;

/// <summary>
/// Extensible, data-driven registry that resolves Hierarchy icons and label colors via O(1) component-type lookup
/// and prioritized structural rules, with automatic assembly discovery of <see cref="HierarchyIconAttribute"/> and custom providers.
/// </summary>
public sealed class HierarchyVisualRegistry
{
    private sealed class DelegateComponentProvider : IComponentHierarchyVisualProvider
    {
        private readonly string _iconGlyph;
        private readonly Func<HierarchyThemeColors, Vector4> _iconColorSelector;
        private readonly Func<HierarchyThemeColors, Vector4?>? _labelColorSelector;

        public Type ComponentType { get; }
        public int Priority { get; }

        public DelegateComponentProvider(Type componentType, string iconGlyph, Func<HierarchyThemeColors, Vector4> iconColorSelector, int priority, Func<HierarchyThemeColors, Vector4?>? labelColorSelector)
        {
            ComponentType = componentType;
            _iconGlyph = iconGlyph;
            _iconColorSelector = iconColorSelector;
            Priority = priority;
            _labelColorSelector = labelColorSelector;
        }

        public HierarchyVisualDescriptor Resolve(EntityNode entity, ComponentNode component, in HierarchyThemeColors theme)
        {
            return new HierarchyVisualDescriptor(_iconGlyph, _iconColorSelector(theme), _labelColorSelector?.Invoke(theme));
        }
    }

    private sealed class AttributeComponentProvider : IComponentHierarchyVisualProvider
    {
        private readonly string _iconGlyph;
        private readonly Vector4 _iconColor;
        private readonly Vector4? _labelColor;

        public Type ComponentType { get; }
        public int Priority { get; }

        public AttributeComponentProvider(Type componentType, HierarchyIconAttribute attr)
        {
            ComponentType = componentType;
            Priority = attr.Priority;
            _iconGlyph = attr.IconGlyph;
            _iconColor = HierarchyThemeColors.UnpackRgba(attr.IconRgba);
            _labelColor = attr.LabelRgba != 0u ? HierarchyThemeColors.UnpackRgba(attr.LabelRgba) : null;
        }

        public HierarchyVisualDescriptor Resolve(EntityNode entity, ComponentNode component, in HierarchyThemeColors theme)
        {
            return new HierarchyVisualDescriptor(_iconGlyph, _iconColor, _labelColor);
        }
    }

    public static HierarchyVisualRegistry Default { get; } = CreateDefault();

    private static HierarchyVisualRegistry CreateDefault()
    {
        var registry = new HierarchyVisualRegistry();
        BuiltInHierarchyVisuals.Register(registry);
        return registry;
    }

    private readonly object _lock = new();
    private readonly List<IHierarchyVisualRule> _nodeRules = new();
    private readonly Dictionary<Type, IComponentHierarchyVisualProvider> _componentProviders = new();
    private readonly HashSet<Assembly> _scannedAssemblies = new();
    private int _lastAssemblyCount = -1;
    private string _defaultEntityGlyph = string.Empty;

    public void SetDefaultEntityGlyph(string iconGlyph)
    {
        lock (_lock)
        {
            _defaultEntityGlyph = iconGlyph;
        }
    }

    public void RegisterNodeRule(IHierarchyVisualRule rule)
    {
        lock (_lock)
        {
            InsertNodeRuleLocked(rule);
        }
    }

    public void RegisterComponent(IComponentHierarchyVisualProvider provider)
    {
        lock (_lock)
        {
            RegisterComponentLocked(provider);
        }
    }

    public void RegisterComponent<TComponent>(string iconGlyph, Vector4 iconColor, int priority = 0, Vector4? labelColor = null)
    {
        RegisterComponent(new DelegateComponentProvider(typeof(TComponent), iconGlyph, _ => iconColor, priority, labelColor.HasValue ? _ => labelColor : null));
    }

    public void RegisterComponent<TComponent>(string iconGlyph, Func<HierarchyThemeColors, Vector4> iconColorSelector, int priority = 0, Func<HierarchyThemeColors, Vector4?>? labelColorSelector = null)
    {
        RegisterComponent(new DelegateComponentProvider(typeof(TComponent), iconGlyph, iconColorSelector, priority, labelColorSelector));
    }

    public void RegisterAssembly(Assembly assembly)
    {
        lock (_lock)
        {
            ScanAssemblyLocked(assembly);
        }
    }

    public HierarchyVisualDescriptor Resolve(HierarchyNode node, in HierarchyThemeColors theme)
    {
        EnsureLoadedAssembliesScanned();

        lock (_lock)
        {
            for (var i = 0; i < _nodeRules.Count; i++)
            {
                if (_nodeRules[i].TryResolve(node, in theme, out var ruleDescriptor))
                {
                    return ruleDescriptor;
                }
            }

            if (node is EntityNode entity)
            {
                IComponentHierarchyVisualProvider? bestProvider = null;
                ComponentNode? bestComponent = null;
                var bestPriority = int.MinValue;

                var components = entity.Components;
                for (var i = 0; i < components.Count; i++)
                {
                    var comp = components[i];
                    if (_componentProviders.TryGetValue(comp.ComponentType, out var provider) && provider.Priority > bestPriority)
                    {
                        bestPriority = provider.Priority;
                        bestProvider = provider;
                        bestComponent = comp;
                    }
                }

                if (bestProvider != null && bestComponent != null)
                {
                    return bestProvider.Resolve(entity, bestComponent, in theme);
                }
            }

            return new HierarchyVisualDescriptor(_defaultEntityGlyph, theme.TextSecondary);
        }
    }

    private void InsertNodeRuleLocked(IHierarchyVisualRule rule)
    {
        for (var i = 0; i < _nodeRules.Count; i++)
        {
            if (ReferenceEquals(_nodeRules[i], rule) || _nodeRules[i].GetType() == rule.GetType())
            {
                _nodeRules[i] = rule;
                SortNodeRulesLocked();
                return;
            }
        }

        _nodeRules.Add(rule);
        SortNodeRulesLocked();
    }

    private void SortNodeRulesLocked()
    {
        _nodeRules.Sort((a, b) => b.Priority.CompareTo(a.Priority));
    }

    private void RegisterComponentLocked(IComponentHierarchyVisualProvider provider)
    {
        if (!_componentProviders.TryGetValue(provider.ComponentType, out var existing) || provider.Priority >= existing.Priority)
        {
            _componentProviders[provider.ComponentType] = provider;
        }
    }

    private void EnsureLoadedAssembliesScanned()
    {
        var assemblies = AppDomain.CurrentDomain.GetAssemblies();
        lock (_lock)
        {
            if (_lastAssemblyCount == assemblies.Length)
            {
                return;
            }

            for (var i = 0; i < assemblies.Length; i++)
            {
                ScanAssemblyLocked(assemblies[i]);
            }

            _lastAssemblyCount = assemblies.Length;
        }
    }

    private void ScanAssemblyLocked(Assembly assembly)
    {
        if (assembly.IsDynamic || !_scannedAssemblies.Add(assembly))
        {
            return;
        }

        var name = assembly.GetName().Name;
        if (name != null && (name.StartsWith("System.", StringComparison.Ordinal) || name.StartsWith("Microsoft.", StringComparison.Ordinal) || name == "mscorlib" || name == "netstandard" || name.StartsWith("Hexa.", StringComparison.Ordinal)))
        {
            return;
        }

        Type[] types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            types = Array.FindAll(ex.Types, t => t != null)!;
        }

        for (var i = 0; i < types.Length; i++)
        {
            var type = types[i];
            if (type.IsGenericTypeDefinition)
            {
                continue;
            }

            var iconAttr = type.GetCustomAttribute<HierarchyIconAttribute>(false);
            if (iconAttr != null)
            {
                RegisterComponentLocked(new AttributeComponentProvider(type, iconAttr));
            }

            if (type.IsAbstract || type.IsInterface)
            {
                continue;
            }

            const BindingFlags ctorFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            if (typeof(IComponentHierarchyVisualProvider).IsAssignableFrom(type) && type.GetConstructor(ctorFlags, null, Type.EmptyTypes, null) != null)
            {
                if (Activator.CreateInstance(type, nonPublic: true) is IComponentHierarchyVisualProvider provider)
                {
                    RegisterComponentLocked(provider);
                }
            }
            else if (typeof(IHierarchyVisualRule).IsAssignableFrom(type) && type.GetConstructor(ctorFlags, null, Type.EmptyTypes, null) != null)
            {
                if (Activator.CreateInstance(type, nonPublic: true) is IHierarchyVisualRule rule)
                {
                    InsertNodeRuleLocked(rule);
                }
            }
        }
    }
}
