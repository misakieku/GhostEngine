using Ghost.AssetForge.Core.Models;
using Ghost.Core;
using Ghost.Editor.Core.Gizmos;
using Ghost.Editor.Core.Menus;
using Ghost.Editor.Core.Serialization;
using Ghost.Editor.Core.Sync;
using Ghost.Studio.SDK.Drawer;
using Ghost.Studio.SDK.Editors;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

namespace Ghost.Studio.Services;

/// <summary>
/// Builds, shadow-copies, and loads user <c>Runtime</c> and <c>Editor</c> project assemblies into <c>Ghost.Studio</c>
/// while preserving shared host assembly type identity and avoiding file locks on <c>bin/</c>.
/// </summary>
public sealed class ProjectAssemblyLoader
{
    private const string SHADOW_ROOT_DIR = "StudioShadow";

    private sealed class ProjectAssemblyLoadContext : AssemblyLoadContext
    {
        private readonly string _shadowDir;
        private readonly AssemblyDependencyResolver _resolver;

        public ProjectAssemblyLoadContext(string name, string shadowTargetDllPath)
            : base(name, isCollectible: false)
        {
            _shadowDir = Path.GetDirectoryName(shadowTargetDllPath) ?? string.Empty;
            _resolver = new AssemblyDependencyResolver(shadowTargetDllPath);
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            var simpleName = assemblyName.Name;
            if (string.IsNullOrEmpty(simpleName))
            {
                return null;
            }

            if (IsSharedHostAssembly(simpleName))
            {
                return null;
            }

            var shadowCandidate = Path.Combine(_shadowDir, simpleName + ".dll");
            if (File.Exists(shadowCandidate))
            {
                return LoadFromAssemblyPath(shadowCandidate);
            }

            var resolvedPath = _resolver.ResolveAssemblyToPath(assemblyName);
            if (!string.IsNullOrEmpty(resolvedPath) && File.Exists(resolvedPath))
            {
                return LoadFromAssemblyPath(resolvedPath);
            }

            return null;
        }
    }

    private readonly List<Assembly> _loadedAssemblies = new();
    private ProjectAssemblyLoadContext? _loadContext;

    /// <summary>
    /// Gets the project assemblies loaded during this Studio session.
    /// </summary>
    public IReadOnlyList<Assembly> LoadedAssemblies => _loadedAssemblies;

    /// <summary>
    /// Gets the root path of the project whose assemblies are currently loaded.
    /// </summary>
    public string? LoadedProjectRoot { get; private set; }

    /// <summary>
    /// Gets whether any project assembly has been loaded into this Studio process.
    /// </summary>
    public bool HasLoadedProjectAssemblies => _loadedAssemblies.Count > 0;

    /// <summary>
    /// Gets the most recent build or load failure message, or <c>null</c> on success.
    /// </summary>
    public string? LastBuildError { get; private set; }

    /// <summary>
    /// Resolves, builds (when <paramref name="build"/> is <c>true</c>), shadow-copies, and loads the project's
    /// <c>Editor</c> (and referenced <c>Runtime</c>) or <c>Runtime</c>-only assemblies.
    /// Code-first projects with neither <see cref="Project.RuntimeCsprojPath"/> nor <see cref="Project.EditorCsprojPath"/>
    /// are skipped cleanly and return <c>true</c>.
    /// </summary>
    public bool LoadProjectAssemblies(Project? project, bool build = true, string? engineRoot = null)
    {
        LastBuildError = null;
        if (project == null || string.IsNullOrWhiteSpace(project.RootPath))
        {
            return true;
        }

        var runtimeCsproj = ResolveExistingProjectFile(project.RootPath, project.RuntimeCsprojPath);
        var editorCsproj = ResolveExistingProjectFile(project.RootPath, project.EditorCsprojPath);
        var targetCsproj = editorCsproj ?? runtimeCsproj;
        if (string.IsNullOrEmpty(targetCsproj))
        {
            return true;
        }

        var configuration = SupportsDebugEditorConfig(targetCsproj) ? "Debug_Editor" : "Debug";
        if (build)
        {
            var resolvedEngineRoot = engineRoot ?? TryFindGhostEngineRoot();
            if (!BuildProject(targetCsproj, project.RootPath, configuration, resolvedEngineRoot, out var buildError))
            {
                LastBuildError = buildError;
                Logger.Error($"[ProjectLoader] {buildError}");
                return false;
            }
        }

        var targetAssemblyName = Path.GetFileNameWithoutExtension(targetCsproj);
        var targetDll = FindBuiltAssembly(targetCsproj, configuration, targetAssemblyName);
        if (string.IsNullOrEmpty(targetDll))
        {
            LastBuildError = $"Built assembly '{targetAssemblyName}.dll' was not found under '{Path.GetDirectoryName(targetCsproj)}'.";
            Logger.Error($"[ProjectLoader] {LastBuildError}");
            return false;
        }

        var runtimeAssemblyName = !string.IsNullOrEmpty(runtimeCsproj) ? Path.GetFileNameWithoutExtension(runtimeCsproj) : null;
        return LoadFromBuiltAssembly(project.RootPath, targetDll, runtimeAssemblyName);
    }

    /// <summary>
    /// Asynchronously builds and shadow-copies the project's assemblies on a background thread so the UI
    /// splash stays responsive, then loads and registers them on the caller's thread.
    /// </summary>
    public async Task<bool> LoadProjectAssembliesAsync(Project? project, Action<string>? onStatus = null, bool build = true, string? engineRoot = null)
    {
        LastBuildError = null;
        if (project == null || string.IsNullOrWhiteSpace(project.RootPath))
        {
            return true;
        }

        var runtimeCsproj = ResolveExistingProjectFile(project.RootPath, project.RuntimeCsprojPath);
        var editorCsproj = ResolveExistingProjectFile(project.RootPath, project.EditorCsprojPath);
        var targetCsproj = editorCsproj ?? runtimeCsproj;
        if (string.IsNullOrEmpty(targetCsproj))
        {
            return true;
        }

        var configuration = SupportsDebugEditorConfig(targetCsproj) ? "Debug_Editor" : "Debug";
        var targetAssemblyName = Path.GetFileNameWithoutExtension(targetCsproj);
        var runtimeAssemblyName = !string.IsNullOrEmpty(runtimeCsproj) ? Path.GetFileNameWithoutExtension(runtimeCsproj) : null;
        var projectRoot = project.RootPath;
        var resolvedEngineRoot = engineRoot ?? TryFindGhostEngineRoot();

        string? preparedShadowDll = null;
        string? error = null;

        await Task.Run(() =>
        {
            if (build)
            {
                onStatus?.Invoke($"Building {targetAssemblyName} ({configuration})...");
                if (!BuildProject(targetCsproj, projectRoot, configuration, resolvedEngineRoot, out var buildError))
                {
                    error = buildError;
                    return;
                }
            }

            var targetDll = FindBuiltAssembly(targetCsproj, configuration, targetAssemblyName);
            if (string.IsNullOrEmpty(targetDll))
            {
                error = $"Built assembly '{targetAssemblyName}.dll' was not found under '{Path.GetDirectoryName(targetCsproj)}'.";
                return;
            }

            onStatus?.Invoke("Shadow-copying project assemblies...");
            var sourceDir = Path.GetDirectoryName(Path.GetFullPath(targetDll)) ?? string.Empty;
            var shadowRoot = Path.Combine(projectRoot, "obj", SHADOW_ROOT_DIR);
            CleanupStaleShadowDirs(shadowRoot);

            var shadowDir = Path.Combine(shadowRoot, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(shadowDir);
            ShadowCopyOutputs(sourceDir, shadowDir);

            var shadowTargetDll = Path.Combine(shadowDir, Path.GetFileName(targetDll));
            if (!File.Exists(shadowTargetDll))
            {
                error = $"Failed to shadow-copy '{Path.GetFileName(targetDll)}' to '{shadowDir}'.";
                return;
            }

            preparedShadowDll = shadowTargetDll;
        });

        if (error != null)
        {
            LastBuildError = error;
            Logger.Error($"[ProjectLoader] {error}");
            return false;
        }

        if (string.IsNullOrEmpty(preparedShadowDll))
        {
            return true;
        }

        onStatus?.Invoke("Loading and registering project assemblies...");
        return LoadFromShadowedAssembly(projectRoot, preparedShadowDll, runtimeAssemblyName);
    }

    /// <summary>
    /// Shadow-copies <paramref name="targetDllPath"/> (and its non-host sibling assemblies) into
    /// <c>&lt;projectRoot&gt;/obj/StudioShadow/&lt;guid&gt;/</c>, loads them into a non-collectible ALC sharing
    /// host assemblies with <see cref="AssemblyLoadContext.Default"/>, invokes module initializers, and registers
    /// them across all editor registries.
    /// </summary>
    public bool LoadFromBuiltAssembly(string projectRoot, string targetDllPath, string? runtimeAssemblyName = null)
    {
        LastBuildError = null;
        if (!File.Exists(targetDllPath))
        {
            LastBuildError = $"Assembly not found: '{targetDllPath}'.";
            Logger.Error($"[ProjectLoader] {LastBuildError}");
            return false;
        }

        var sourceDir = Path.GetDirectoryName(Path.GetFullPath(targetDllPath)) ?? string.Empty;
        var shadowRoot = Path.Combine(projectRoot, "obj", SHADOW_ROOT_DIR);
        CleanupStaleShadowDirs(shadowRoot);

        var shadowDir = Path.Combine(shadowRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(shadowDir);

        var targetFileName = Path.GetFileName(targetDllPath);
        ShadowCopyOutputs(sourceDir, shadowDir);

        var shadowTargetDll = Path.Combine(shadowDir, targetFileName);
        if (!File.Exists(shadowTargetDll))
        {
            LastBuildError = $"Failed to shadow-copy '{targetFileName}' to '{shadowDir}'.";
            Logger.Error($"[ProjectLoader] {LastBuildError}");
            return false;
        }

        return LoadFromShadowedAssembly(projectRoot, shadowTargetDll, runtimeAssemblyName);
    }

    private bool LoadFromShadowedAssembly(string projectRoot, string shadowTargetDll, string? runtimeAssemblyName)
    {
        var shadowDir = Path.GetDirectoryName(shadowTargetDll) ?? string.Empty;
        var targetFileName = Path.GetFileName(shadowTargetDll);

        try
        {
            var alcName = $"GhostProject.{Path.GetFileNameWithoutExtension(targetFileName)}.{Guid.NewGuid():N}";
            _loadContext ??= new ProjectAssemblyLoadContext(alcName, shadowTargetDll);

            var loadedThisCall = new List<Assembly>(2);

            if (!string.IsNullOrEmpty(runtimeAssemblyName))
            {
                var shadowRuntimeDll = Path.Combine(shadowDir, runtimeAssemblyName + ".dll");
                if (File.Exists(shadowRuntimeDll) && !string.Equals(Path.GetFullPath(shadowRuntimeDll), Path.GetFullPath(shadowTargetDll), StringComparison.OrdinalIgnoreCase))
                {
                    var runtimeAsm = _loadContext.LoadFromAssemblyPath(shadowRuntimeDll);
                    loadedThisCall.Add(runtimeAsm);
                }
            }

            var targetAsm = _loadContext.LoadFromAssemblyPath(shadowTargetDll);
            if (!loadedThisCall.Contains(targetAsm))
            {
                loadedThisCall.Add(targetAsm);
            }

            for (var i = 0; i < loadedThisCall.Count; i++)
            {
                var asm = loadedThisCall[i];
                RuntimeHelpers.RunModuleConstructor(asm.ManifestModule.ModuleHandle);
                RegisterAssemblyWithEditor(asm);
                if (!_loadedAssemblies.Contains(asm))
                {
                    _loadedAssemblies.Add(asm);
                }

                Logger.Info($"[ProjectLoader] Loaded '{asm.GetName().Name}' from shadow cache.");
            }

            InvalidateStaticEditorCaches();
            LoadedProjectRoot = Path.GetFullPath(projectRoot);
            return true;
        }
        catch (Exception ex)
        {
            LastBuildError = $"Failed to load project assembly '{targetFileName}': {ex.Message}";
            Logger.Error($"[ProjectLoader] {LastBuildError}");
            return false;
        }
    }

    private static void RegisterAssemblyWithEditor(Assembly assembly)
    {
        ComponentEditorRegistry.Default.RegisterAssembly(assembly);
        PropertyDrawerRegistry.Default.RegisterAssembly(assembly);
        EditorMenuRegistry.Default.RegisterAssembly(assembly);
        EditorGizmoRegistry.Default.RegisterAssembly(assembly);
        HierarchyVisualRegistry.Default.RegisterAssembly(assembly);
    }

    private static void InvalidateStaticEditorCaches()
    {
        ComponentNodeFactory.InvalidateCache();
        VolumeTypeRegistry.InvalidateCache();
        SceneSerializer.InvalidateTypeCache();
    }

    private static void ShadowCopyOutputs(string sourceDir, string shadowDir)
    {
        var files = Directory.GetFiles(sourceDir);
        for (var i = 0; i < files.Length; i++)
        {
            var file = files[i];
            var ext = Path.GetExtension(file);
            if (!ext.Equals(".dll", StringComparison.OrdinalIgnoreCase)
                && !ext.Equals(".pdb", StringComparison.OrdinalIgnoreCase)
                && !ext.Equals(".deps.json", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var baseName = Path.GetFileNameWithoutExtension(file);
            if (ext.Equals(".dll", StringComparison.OrdinalIgnoreCase) || ext.Equals(".pdb", StringComparison.OrdinalIgnoreCase))
            {
                if (IsSharedHostAssembly(baseName))
                {
                    continue;
                }
            }

            var destPath = Path.Combine(shadowDir, Path.GetFileName(file));
            File.Copy(file, destPath, overwrite: true);
        }
    }

    private static void CleanupStaleShadowDirs(string shadowRoot)
    {
        if (!Directory.Exists(shadowRoot))
        {
            return;
        }

        var dirs = Directory.GetDirectories(shadowRoot);
        for (var i = 0; i < dirs.Length; i++)
        {
            try
            {
                Directory.Delete(dirs[i], recursive: true);
            }
            catch
            {
                // Ignore directories still locked by another running Studio instance.
            }
        }
    }

    private static bool IsSharedHostAssembly(string simpleName)
    {
        if (simpleName.StartsWith("System.", StringComparison.OrdinalIgnoreCase)
            || simpleName.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase)
            || simpleName.StartsWith("Avalonia", StringComparison.OrdinalIgnoreCase)
            || simpleName.StartsWith("TKCode.Arc", StringComparison.OrdinalIgnoreCase)
            || simpleName.StartsWith("Misaki.", StringComparison.OrdinalIgnoreCase)
            || simpleName.StartsWith("Hexa.", StringComparison.OrdinalIgnoreCase)
            || simpleName.Equals("mscorlib", StringComparison.OrdinalIgnoreCase)
            || simpleName.Equals("netstandard", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (simpleName.Equals("Ghost.Core", StringComparison.OrdinalIgnoreCase)
            || simpleName.Equals("Ghost.Entities", StringComparison.OrdinalIgnoreCase)
            || simpleName.Equals("Ghost.Engine", StringComparison.OrdinalIgnoreCase)
            || simpleName.StartsWith("Ghost.Graphics", StringComparison.OrdinalIgnoreCase)
            || simpleName.Equals("Ghost.AssetForge.Core", StringComparison.OrdinalIgnoreCase)
            || simpleName.Equals("Ghost.Editor.Core", StringComparison.OrdinalIgnoreCase)
            || simpleName.Equals("Ghost.Studio.SDK", StringComparison.OrdinalIgnoreCase)
            || simpleName.Equals("Ghost.Studio", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var loaded = AssemblyLoadContext.Default.Assemblies;
        foreach (var asm in loaded)
        {
            if (string.Equals(asm.GetName().Name, simpleName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool BuildProject(string csprojPath, string workingDir, string configuration, string? engineRoot, out string errorMessage)
    {
        errorMessage = string.Empty;
        var args = $"build \"{csprojPath}\" -c {configuration} -p:Platform=x64 -p:PublishAot=false -v q --nologo /clp:WarningsOnly";
        if (!string.IsNullOrEmpty(engineRoot))
        {
            args += $" -p:GhostEngineRoot=\"{engineRoot}\"";
        }

        Logger.Info($"[ProjectLoader] Building '{Path.GetFileName(csprojPath)}' ({configuration})...");

        try
        {
            var psi = new ProcessStartInfo("dotnet", args)
            {
                WorkingDirectory = workingDir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            using var process = Process.Start(psi);
            if (process == null)
            {
                errorMessage = $"Failed to start dotnet build for '{csprojPath}'.";
                return false;
            }

            var stdout = process.StandardOutput.ReadToEnd();
            var stderr = process.StandardError.ReadToEnd();
            process.WaitForExit();

            LogBuildOutput(stdout, isErrorStream: false);
            LogBuildOutput(stderr, isErrorStream: true);

            if (process.ExitCode != 0)
            {
                errorMessage = $"Build failed for '{Path.GetFileName(csprojPath)}' (exit code {process.ExitCode}).";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            errorMessage = $"Exception while building '{Path.GetFileName(csprojPath)}': {ex.Message}";
            return false;
        }
    }

    private static void LogBuildOutput(string text, bool isErrorStream)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (isErrorStream || line.Contains(": error ", StringComparison.OrdinalIgnoreCase))
            {
                Logger.Error($"[ProjectBuild] {line}");
            }
            else if (line.Contains(": warning ", StringComparison.OrdinalIgnoreCase))
            {
                Logger.Warning($"[ProjectBuild] {line}");
            }
            else
            {
                Logger.Info($"[ProjectBuild] {line}");
            }
        }
    }

    private static string? FindBuiltAssembly(string csprojPath, string configuration, string assemblyName)
    {
        var csprojDir = Path.GetDirectoryName(csprojPath);
        if (string.IsNullOrEmpty(csprojDir))
        {
            return null;
        }

        var directCandidates = new[]
        {
            Path.Combine(csprojDir, "bin", "x64", configuration, "net11.0", assemblyName + ".dll"),
            Path.Combine(csprojDir, "bin", configuration, "net11.0", assemblyName + ".dll"),
        };

        for (var i = 0; i < directCandidates.Length; i++)
        {
            if (File.Exists(directCandidates[i]))
            {
                return directCandidates[i];
            }
        }

        var binDir = Path.Combine(csprojDir, "bin");
        if (!Directory.Exists(binDir))
        {
            return null;
        }

        return Directory.EnumerateFiles(binDir, assemblyName + ".dll", SearchOption.AllDirectories)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
    }

    private static bool SupportsDebugEditorConfig(string csprojPath)
    {
        try
        {
            var text = File.ReadAllText(csprojPath);
            return text.Contains("Debug_Editor", StringComparison.Ordinal) || text.Contains("<GhostProjectRole>", StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private static string? ResolveExistingProjectFile(string rootPath, string relativeOrAbsolute)
    {
        if (string.IsNullOrWhiteSpace(relativeOrAbsolute))
        {
            return null;
        }

        var normalized = relativeOrAbsolute.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
        var full = Path.GetFullPath(Path.IsPathRooted(normalized) ? normalized : Path.Combine(rootPath, normalized));
        return File.Exists(full) ? full : null;
    }

    private static string? TryFindGhostEngineRoot()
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

        return null;
    }
}
