using Ghost.Core;
using Ghost.Editor.Core.Sync;
using Ghost.Engine.Components;
using Ghost.Entities;
using System.Reflection;

namespace Ghost.Editor.Core.Gizmos;

/// <summary>
/// Extensible registry that discovers and dispatches <see cref="IEditorGizmoDrawer"/> and <see cref="GizmoIconAttribute"/> gizmos
/// via O(1) component-type lookup instead of linear per-entity drawer scanning.
/// </summary>
public sealed class EditorGizmoRegistry
{
    private readonly struct RegisteredDrawer
    {
        public readonly IEditorGizmoDrawer Drawer;
        public readonly string Category;
        public readonly int Priority;

        public RegisteredDrawer(IEditorGizmoDrawer drawer, string category, int priority)
        {
            Drawer = drawer;
            Category = category;
            Priority = priority;
        }
    }

    private sealed class GizmoIconAttributeDrawer : IEditorGizmoDrawer
    {
        private readonly string _iconGlyph;
        private readonly System.Numerics.Vector4 _iconColor;
        private readonly float _radiusPx;

        public string Category { get; }
        public Type? TargetComponentType { get; }
        public int Priority => -10;

        public GizmoIconAttributeDrawer(Type componentType, GizmoIconAttribute attr)
        {
            TargetComponentType = componentType;
            Category = attr.Category;
            _iconGlyph = attr.IconGlyph;
            _iconColor = GizmoThemeColors.UnpackRgba(attr.IconRgba);
            _radiusPx = attr.RadiusPx;
        }

        public void DrawEntityGizmos(EntityManager em, Entity entity, bool isSelected, IGizmoCanvas canvas, in GizmoThemeColors tokens)
        {
            ref readonly var ltw = ref em.GetComponent<LocalToWorld>(entity).matrix;
            var pos = ltw.c3.xyz;
            var bgCol = GizmoThemeColors.WithAlpha(tokens.HeaderBar, 0.88f);
            var borderCol = isSelected ? tokens.Accent : tokens.BorderSubtle;
            canvas.DrawIcon(entity, pos, _iconGlyph, _iconColor, bgCol, borderCol, isSelected, _radiusPx);
        }
    }

    public static EditorGizmoRegistry Default { get; } = new();

    private readonly object _lock = new();
    private readonly Dictionary<Type, List<RegisteredDrawer>> _componentDrawers = new();
    private readonly List<RegisteredDrawer> _globalDrawers = new();
    private readonly List<string> _categories = new();
    private readonly HashSet<Assembly> _scannedAssemblies = new();
    private int _lastAssemblyCount = -1;

    public IReadOnlyList<string> GetCategories()
    {
        EnsureLoadedAssembliesScanned();
        lock (_lock)
        {
            return _categories.ToArray();
        }
    }

    public void Register(IEditorGizmoDrawer drawer)
    {
        var attr = drawer.GetType().GetCustomAttribute<CustomGizmoAttribute>(false);
        var targetType = attr?.TargetType ?? drawer.TargetComponentType;
        var category = !string.IsNullOrWhiteSpace(attr?.Category) ? attr!.Category : drawer.Category;
        var priority = attr?.Priority ?? drawer.Priority;
        RegisterInternal(drawer, targetType, category, priority);
    }

    public void RegisterAssembly(Assembly assembly)
    {
        lock (_lock)
        {
            ScanAssemblyLocked(assembly);
        }
    }

    public void DrawForEntities(EntityManager em, IReadOnlyList<EntityNode> entities, Func<string, bool> isCategoryVisible, Entity selectedEntity, IGizmoCanvas canvas, in GizmoThemeColors tokens)
    {
        EnsureLoadedAssembliesScanned();

        lock (_lock)
        {
            for (var e = 0; e < entities.Count; e++)
            {
                var node = entities[e];
                var entity = node.EcsEntity;
                if (!entity.IsValid || !em.Exists(entity) || !em.HasComponent<LocalToWorld>(entity))
                {
                    continue;
                }

                var isSelected = entity == selectedEntity;

                for (var g = 0; g < _globalDrawers.Count; g++)
                {
                    var entry = _globalDrawers[g];
                    if (isCategoryVisible(entry.Category))
                    {
                        entry.Drawer.DrawEntityGizmos(em, entity, isSelected, canvas, in tokens);
                    }
                }

                var components = node.Components;
                for (var c = 0; c < components.Count; c++)
                {
                    if (!_componentDrawers.TryGetValue(components[c].ComponentType, out var drawers))
                    {
                        continue;
                    }

                    for (var d = 0; d < drawers.Count; d++)
                    {
                        var entry = drawers[d];
                        if (isCategoryVisible(entry.Category))
                        {
                            entry.Drawer.DrawEntityGizmos(em, entity, isSelected, canvas, in tokens);
                        }
                    }
                }
            }
        }
    }

    private void RegisterInternal(IEditorGizmoDrawer drawer, Type? targetType, string category, int priority)
    {
        var resolvedCategory = string.IsNullOrWhiteSpace(category) ? GizmoCategories.CUSTOM : category;
        lock (_lock)
        {
            RegisterInternalLocked(drawer, targetType, resolvedCategory, priority);
        }
    }

    private void RegisterInternalLocked(IEditorGizmoDrawer drawer, Type? targetType, string category, int priority)
    {
        var entry = new RegisteredDrawer(drawer, category, priority);
        AddCategoryLocked(category);

        if (targetType == null)
        {
            InsertOrReplaceLocked(_globalDrawers, entry);
            return;
        }

        if (!_componentDrawers.TryGetValue(targetType, out var list))
        {
            list = new List<RegisteredDrawer>(2);
            _componentDrawers[targetType] = list;
        }

        InsertOrReplaceLocked(list, entry);
    }

    private static void InsertOrReplaceLocked(List<RegisteredDrawer> list, in RegisteredDrawer entry)
    {
        var drawerType = entry.Drawer.GetType();
        for (var i = 0; i < list.Count; i++)
        {
            if (ReferenceEquals(list[i].Drawer, entry.Drawer) || list[i].Drawer.GetType() == drawerType)
            {
                list[i] = entry;
                list.Sort((a, b) => b.Priority.CompareTo(a.Priority));
                return;
            }
        }

        list.Add(entry);
        list.Sort((a, b) => b.Priority.CompareTo(a.Priority));
    }

    private void AddCategoryLocked(string category)
    {
        for (var i = 0; i < _categories.Count; i++)
        {
            if (string.Equals(_categories[i], category, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        _categories.Add(category);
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

            var gizmoIconAttr = type.GetCustomAttribute<GizmoIconAttribute>(false);
            if (gizmoIconAttr != null)
            {
                RegisterInternalLocked(new GizmoIconAttributeDrawer(type, gizmoIconAttr), type, gizmoIconAttr.Category, -10);
            }

            if (type.IsAbstract || type.IsInterface)
            {
                continue;
            }

            const BindingFlags ctorFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            if (typeof(IEditorGizmoDrawer).IsAssignableFrom(type) && type.GetConstructor(ctorFlags, null, Type.EmptyTypes, null) != null)
            {
                if (Activator.CreateInstance(type, nonPublic: true) is IEditorGizmoDrawer drawer)
                {
                    var customAttrs = type.GetCustomAttributes<CustomGizmoAttribute>(false);
                    var hasCustomAttr = false;
                    foreach (var attr in customAttrs)
                    {
                        hasCustomAttr = true;
                        RegisterInternalLocked(drawer, attr.TargetType, attr.Category, attr.Priority);
                    }

                    if (!hasCustomAttr)
                    {
                        RegisterInternalLocked(drawer, drawer.TargetComponentType, drawer.Category, drawer.Priority);
                    }
                }
            }
        }
    }
}
