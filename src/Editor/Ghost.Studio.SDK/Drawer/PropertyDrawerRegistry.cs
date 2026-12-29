using Ghost.Core;
using System.Reflection;

namespace Ghost.Studio.SDK.Drawer;

/// <summary>
/// Discovers and resolves <see cref="PropertyDrawer"/> implementations tagged with <see cref="CustomPropertyDrawerAttribute"/>
/// across loaded assemblies.
/// </summary>
public sealed class PropertyDrawerRegistry
{
    public static PropertyDrawerRegistry Default { get; } = new();

    private readonly object _lock = new();
    private readonly Dictionary<Type, PropertyDrawer> _drawers = new();
    private readonly HashSet<Assembly> _scannedAssemblies = new();
    private int _lastAssemblyCount = -1;

    /// <summary>
    /// Registers a <see cref="PropertyDrawer"/> using its <see cref="CustomPropertyDrawerAttribute"/> metadata.
    /// </summary>
    public void Register(PropertyDrawer drawer)
    {
        var attr = drawer.GetType().GetCustomAttribute<CustomPropertyDrawerAttribute>(false);
        if (attr == null)
        {
            Logger.Warning($"Custom property drawer {drawer.GetType().FullName} is missing [CustomPropertyDrawer] and was not registered.");
            return;
        }

        Register(attr.TargetType, drawer);
    }

    /// <summary>
    /// Registers a <see cref="PropertyDrawer"/> for <paramref name="targetType"/>.
    /// </summary>
    public void Register(Type targetType, PropertyDrawer drawer)
    {
        lock (_lock)
        {
            _drawers[targetType] = drawer;
        }
    }

    /// <summary>
    /// Explicitly scans an assembly for <see cref="PropertyDrawer"/> classes decorated with <see cref="CustomPropertyDrawerAttribute"/>.
    /// </summary>
    public void RegisterAssembly(Assembly assembly)
    {
        lock (_lock)
        {
            ScanAssemblyLocked(assembly);
        }
    }

    /// <summary>
    /// Returns the registered <see cref="PropertyDrawer"/> for <paramref name="valueType"/>, or <c>null</c> if none is registered.
    /// </summary>
    public PropertyDrawer? GetDrawer(Type valueType)
    {
        EnsureLoadedAssembliesScanned();
        lock (_lock)
        {
            return _drawers.TryGetValue(valueType, out var drawer) ? drawer : null;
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
        if (name != null && (name.StartsWith("System.", StringComparison.Ordinal) || name.StartsWith("Microsoft.", StringComparison.Ordinal) || name == "mscorlib" || name == "netstandard" || name.StartsWith("Hexa.", StringComparison.Ordinal) || name.StartsWith("Avalonia", StringComparison.Ordinal)))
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

        const BindingFlags ctorFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        for (var i = 0; i < types.Length; i++)
        {
            var type = types[i];
            if (!type.IsClass || type.IsAbstract || type.IsGenericTypeDefinition || !typeof(PropertyDrawer).IsAssignableFrom(type))
            {
                continue;
            }

            var attr = type.GetCustomAttribute<CustomPropertyDrawerAttribute>(false);
            if (attr == null)
            {
                continue;
            }

            if (type.GetConstructor(ctorFlags, null, Type.EmptyTypes, null) == null)
            {
                Logger.Warning($"Custom property drawer {type.FullName} does not have a parameterless constructor.");
                continue;
            }

            if (Activator.CreateInstance(type, nonPublic: true) is PropertyDrawer drawer)
            {
                _drawers[attr.TargetType] = drawer;
            }
        }
    }
}
