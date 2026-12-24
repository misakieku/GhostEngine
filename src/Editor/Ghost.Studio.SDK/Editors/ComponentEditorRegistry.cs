using Ghost.Core;
using System.Reflection;

namespace Ghost.Studio.SDK.Editors;

/// <summary>
/// Discovers and resolves <see cref="ComponentEditor"/> implementations tagged with <see cref="CustomEditorAttribute"/>
/// via O(1) component-type lookup across loaded assemblies.
/// </summary>
public sealed class ComponentEditorRegistry
{
    private readonly struct RegisteredEditor
    {
        public readonly ComponentEditor Editor;
        public readonly int Priority;

        public RegisteredEditor(ComponentEditor editor, int priority)
        {
            Editor = editor;
            Priority = priority;
        }
    }

    public static ComponentEditorRegistry Default { get; } = new();

    private readonly object _lock = new();
    private readonly Dictionary<Type, RegisteredEditor> _editors = new();
    private readonly HashSet<Assembly> _scannedAssemblies = new();
    private int _lastAssemblyCount = -1;

    /// <summary>
    /// Registers a <see cref="ComponentEditor"/> using its <see cref="CustomEditorAttribute"/> metadata.
    /// </summary>
    public void Register(ComponentEditor editor)
    {
        var attr = editor.GetType().GetCustomAttribute<CustomEditorAttribute>(false);
        if (attr == null)
        {
            Logger.Warning($"Component editor {editor.GetType().FullName} is missing [CustomEditor] and was not registered.");
            return;
        }

        Register(attr.TargetType, editor, attr.Priority);
    }

    /// <summary>
    /// Registers a <see cref="ComponentEditor"/> for <paramref name="targetType"/> with an optional override priority.
    /// Higher priority replaces lower priority; equal priority replaces the previous editor.
    /// </summary>
    public void Register(Type targetType, ComponentEditor editor, int priority = 0)
    {
        lock (_lock)
        {
            RegisterLocked(targetType, editor, priority);
        }
    }

    /// <summary>
    /// Explicitly scans an assembly for <see cref="ComponentEditor"/> classes decorated with <see cref="CustomEditorAttribute"/>.
    /// </summary>
    public void RegisterAssembly(Assembly assembly)
    {
        lock (_lock)
        {
            ScanAssemblyLocked(assembly);
        }
    }

    /// <summary>
    /// Returns the registered <see cref="ComponentEditor"/> for <paramref name="componentType"/>, or <c>null</c> if none is registered.
    /// </summary>
    public ComponentEditor? GetEditor(Type componentType)
    {
        EnsureLoadedAssembliesScanned();
        lock (_lock)
        {
            return _editors.TryGetValue(componentType, out var entry) ? entry.Editor : null;
        }
    }

    private void RegisterLocked(Type targetType, ComponentEditor editor, int priority)
    {
        if (_editors.TryGetValue(targetType, out var existing) && existing.Priority > priority)
        {
            return;
        }

        _editors[targetType] = new RegisteredEditor(editor, priority);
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
            if (!type.IsClass || type.IsAbstract || type.IsGenericTypeDefinition || !typeof(ComponentEditor).IsAssignableFrom(type))
            {
                continue;
            }

            var attr = type.GetCustomAttribute<CustomEditorAttribute>(false);
            if (attr == null)
            {
                continue;
            }

            if (type.GetConstructor(ctorFlags, null, Type.EmptyTypes, null) == null)
            {
                Logger.Warning($"Custom component editor {type.FullName} does not have a parameterless constructor.");
                continue;
            }

            if (Activator.CreateInstance(type, nonPublic: true) is ComponentEditor editor)
            {
                RegisterLocked(attr.TargetType, editor, attr.Priority);
            }
        }
    }
}
