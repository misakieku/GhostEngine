using Ghost.AssetForge.Core.Models;
using Ghost.Core;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;

namespace Ghost.AssetForge.Core.Services;

public partial class ProjectService
{
    private readonly BakerRegistry _bakerRegistry;

    public ProjectService(BakerRegistry bakerRegistry)
    {
        _bakerRegistry = bakerRegistry;
    }

    public BakerRegistry BakerRegistry => _bakerRegistry;

    public Project? CurrentProject { get; private set; }

    public IReadOnlyList<string> AssetDirectories { get; private set; } = Array.Empty<string>();
    public string CacheDirectory { get; private set; } = string.Empty;
    public string BuildDirectory { get; private set; } = string.Empty;

    private readonly JsonSerializerOptions _jsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public event Action? OnProjectLoaded;

    public void SetDefaultScene(string defaultScene)
    {
        if (CurrentProject == null)
        {
            return;
        }

        CurrentProject = CurrentProject with { DefaultScene = defaultScene ?? string.Empty };
    }

    public void SetBackendSettings(string audioBackend, string textureCompressor)
    {
        if (CurrentProject == null)
        {
            return;
        }

        CurrentProject = CurrentProject with
        {
            AudioBackend = string.IsNullOrWhiteSpace(audioBackend) ? "Miniaudio" : audioBackend,
            TextureCompressor = string.IsNullOrWhiteSpace(textureCompressor) ? "BCnEncoder" : textureCompressor,
        };
    }

    public void UpdateProject(Project updated)
    {
        if (CurrentProject == null)
        {
            return;
        }

        updated.RootPath = CurrentProject.RootPath;
        updated.ProjectFilePath = CurrentProject.ProjectFilePath;
        CurrentProject = updated;
    }

    public void InitializeFromArgs(IEnumerable<string> assetDirs, string cacheDir, string buildDir)
    {
        AssetDirectories = assetDirs.ToArray();
        CacheDirectory = cacheDir;
        BuildDirectory = buildDir;

        foreach (var dir in AssetDirectories)
        {
            Directory.CreateDirectory(dir);
            Logger.Info($"Including asset directory: {dir}");
        }

        Directory.CreateDirectory(CacheDirectory);
        Directory.CreateDirectory(BuildDirectory);

        CurrentProject = new Project
        {
            Name = "CLI_Project",
            RootPath = Path.GetDirectoryName(AssetDirectories.FirstOrDefault()) ?? string.Empty
        };

        OnProjectLoaded?.Invoke();
    }

    public void CreateProject(string folderPath, string projectName, string? engineRoot = null)
    {
        folderPath = Path.GetFullPath(folderPath);
        var defaultAssetDir = Path.Combine(folderPath, "Assets");
        var cacheRelDir = Path.Combine("obj", "AssetCache");
        var buildRelDir = Path.Combine("bin", "Assets");
        var ghostProjPath = Path.Combine(folderPath, $"{projectName}{Project.EXTENSION}");
        var runtimeCsprojRel = $"Runtime/{projectName}.Runtime.csproj";
        var editorCsprojRel = $"Editor/{projectName}.Editor.csproj";

        var project = new Project
        {
            SchemaVersion = 1,
            Name = projectName,
            CsprojPath = string.Empty,
            RuntimeCsprojPath = runtimeCsprojRel,
            EditorCsprojPath = editorCsprojRel,
            AssetDirectories = new[] { "Assets" },
            CacheDirectory = cacheRelDir.Replace('\\', '/'),
            BuildDirectory = buildRelDir.Replace('\\', '/'),
            RootPath = folderPath,
            ProjectFilePath = ghostProjPath
        };

        CurrentProject = project;
        AssetDirectories = new[] { defaultAssetDir };
        CacheDirectory = Path.Combine(folderPath, cacheRelDir);
        BuildDirectory = Path.Combine(folderPath, buildRelDir);

        Directory.CreateDirectory(folderPath);
        Directory.CreateDirectory(defaultAssetDir);
        Directory.CreateDirectory(CacheDirectory);
        Directory.CreateDirectory(BuildDirectory);

        var resolvedEngineRoot = ResolveEngineRoot(engineRoot);
        SaveProject();
        ScaffoldGameProjectFiles(folderPath, projectName, resolvedEngineRoot);

        OnProjectLoaded?.Invoke();
    }

    public void OpenProject(string path, string configuration = "Debug")
    {
        path = Path.GetFullPath(path);

        if (File.Exists(path) && path.EndsWith(Project.EXTENSION, StringComparison.OrdinalIgnoreCase))
        {
            LoadGhostProjectFile(path);
            return;
        }

        if (Directory.Exists(path))
        {
            var ghostProjFiles = Directory.GetFiles(path, $"*{Project.EXTENSION}");
            if (ghostProjFiles.Length > 0)
            {
                LoadGhostProjectFile(ghostProjFiles[0]);
                return;
            }
        }

        var csprojPath = path;
        var folderPath = path;

        if (File.Exists(path) && path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
        {
            folderPath = Path.GetDirectoryName(path) ?? string.Empty;
        }
        else if (Directory.Exists(path))
        {
            var csprojFiles = Directory.GetFiles(path, "*.csproj");
            if (csprojFiles.Length > 0)
                csprojPath = csprojFiles[0];
            else
                throw new FileNotFoundException($"No {Project.EXTENSION} or .csproj found in {path}");
        }
        else
        {
            throw new DirectoryNotFoundException($"Path {path} does not exist");
        }

        var project = new Project
        {
            Name = Path.GetFileNameWithoutExtension(csprojPath),
            CsprojPath = Path.GetFileName(csprojPath),
            AssetDirectories = new[] { "Assets" },
            RootPath = folderPath
        };

        CurrentProject = project;

        var defaultAssetDir = Path.Combine(folderPath, "Assets");
        CacheDirectory = Path.Combine(folderPath, "obj", "AssetCache");
        BuildDirectory = Path.Combine(folderPath, "bin", "Assets");

        if (File.Exists(csprojPath))
        {
            try
            {
                var doc = XDocument.Load(csprojPath);
                var ns = doc.Root?.Name.Namespace ?? XNamespace.None;

                var targetFramework = doc.Descendants(ns + "TargetFramework").FirstOrDefault()?.Value ?? "net11.0";

                string ReplaceMacros(string value)
                {
                    if (string.IsNullOrEmpty(value)) return value;
                    value = value.Replace("$(MSBuildProjectDirectory)", folderPath);
                    value = value.Replace("$(Configuration)", configuration);
                    value = value.Replace("$(TargetFramework)", targetFramework);
                    value = value.Replace("$(IntermediateOutputPath)", $@"obj\{configuration}\{targetFramework}\");
                    value = value.Replace("$(TargetDir)", $@"bin\{configuration}\{targetFramework}\");
                    return value.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
                }

                var assetDirNode = doc.Descendants(ns + "GhostAssetDir").FirstOrDefault();
                if (assetDirNode != null) defaultAssetDir = Path.GetFullPath(Path.Combine(folderPath, ReplaceMacros(assetDirNode.Value)));

                var cacheDirNode = doc.Descendants(ns + "GhostAssetCacheDir").FirstOrDefault();
                if (cacheDirNode != null) CacheDirectory = Path.GetFullPath(Path.Combine(folderPath, ReplaceMacros(cacheDirNode.Value)));

                var buildDirNode = doc.Descendants(ns + "GhostAssetBuildDir").FirstOrDefault();
                if (buildDirNode != null) BuildDirectory = Path.GetFullPath(Path.Combine(folderPath, ReplaceMacros(buildDirNode.Value)));
            }
            catch (Exception ex)
            {
                Ghost.Core.Logger.Warning($"Failed to parse csproj for paths, using defaults. {ex.Message}");
            }
        }

        AssetDirectories = new[] { defaultAssetDir };

        Directory.CreateDirectory(defaultAssetDir);
        Directory.CreateDirectory(CacheDirectory);
        Directory.CreateDirectory(BuildDirectory);

        if (!string.IsNullOrWhiteSpace(project.RuntimeCsprojPath) || !string.IsNullOrWhiteSpace(project.EditorCsprojPath))
        {
            var engineRoot = ResolveEngineRoot(null);
            if (!string.IsNullOrEmpty(engineRoot))
            {
                WriteLocalEngineProps(folderPath, engineRoot);
            }
        }

        OnProjectLoaded?.Invoke();
    }

    public void SaveProject()
    {
        if (CurrentProject == null)
        {
            return;
        }

        var filePath = CurrentProject.ProjectFilePath;
        if (string.IsNullOrWhiteSpace(filePath))
        {
            if (string.IsNullOrWhiteSpace(CurrentProject.RootPath))
            {
                return;
            }

            filePath = Path.Combine(CurrentProject.RootPath, $"{CurrentProject.Name}{Project.EXTENSION}");
            CurrentProject.ProjectFilePath = filePath;
        }

        var parentDir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        File.WriteAllText(filePath, JsonSerializer.Serialize(CurrentProject, _jsonOptions));
    }

    private void LoadGhostProjectFile(string ghostProjPath)
    {
        var folderPath = Path.GetDirectoryName(ghostProjPath) ?? string.Empty;
        var json = File.ReadAllText(ghostProjPath);
        var project = JsonSerializer.Deserialize<Project>(json, _jsonOptions)
            ?? throw new InvalidDataException($"Failed to parse project file: {ghostProjPath}");

        if (string.IsNullOrWhiteSpace(project.Name))
        {
            project = project with { Name = Path.GetFileNameWithoutExtension(ghostProjPath) };
        }

        project.RootPath = folderPath;
        project.ProjectFilePath = ghostProjPath;

        var rawAssetDirs = project.AssetDirectories is { Length: > 0 } ? project.AssetDirectories : new[] { "Assets" };
        var resolvedAssetDirs = new string[rawAssetDirs.Length];
        for (var i = 0; i < rawAssetDirs.Length; i++)
        {
            var resolved = ResolveProjectPath(folderPath, rawAssetDirs[i]);
            resolvedAssetDirs[i] = resolved;
            Directory.CreateDirectory(resolved);
        }

        var relCache = string.IsNullOrWhiteSpace(project.CacheDirectory) ? Path.Combine("obj", "AssetCache") : project.CacheDirectory;
        var relBuild = string.IsNullOrWhiteSpace(project.BuildDirectory) ? Path.Combine("bin", "Assets") : project.BuildDirectory;

        CurrentProject = project;
        AssetDirectories = resolvedAssetDirs;
        CacheDirectory = ResolveProjectPath(folderPath, relCache);
        BuildDirectory = ResolveProjectPath(folderPath, relBuild);

        Directory.CreateDirectory(CacheDirectory);
        Directory.CreateDirectory(BuildDirectory);

        if (!string.IsNullOrWhiteSpace(project.RuntimeCsprojPath) || !string.IsNullOrWhiteSpace(project.EditorCsprojPath))
        {
            var engineRoot = ResolveEngineRoot(null);
            if (!string.IsNullOrEmpty(engineRoot))
            {
                WriteLocalEngineProps(folderPath, engineRoot);
            }
        }

        OnProjectLoaded?.Invoke();
    }

    private static string ResolveProjectPath(string rootPath, string relativeOrAbsolute)
    {
        var normalized = relativeOrAbsolute.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
        return Path.GetFullPath(Path.IsPathRooted(normalized) ? normalized : Path.Combine(rootPath, normalized));
    }

    private static string ResolveEngineRoot(string? explicitRoot)
    {
        if (!string.IsNullOrWhiteSpace(explicitRoot) && File.Exists(Path.Combine(explicitRoot, "src", "GhostEngine.targets")))
        {
            return Path.GetFullPath(explicitRoot);
        }

        var envRoot = Environment.GetEnvironmentVariable("GHOST_ENGINE_ROOT");
        if (!string.IsNullOrWhiteSpace(envRoot) && File.Exists(Path.Combine(envRoot, "src", "GhostEngine.targets")))
        {
            return Path.GetFullPath(envRoot);
        }

        var searchRoots = new[]
        {
            AppContext.BaseDirectory,
            Directory.GetCurrentDirectory(),
            Path.GetDirectoryName(typeof(ProjectService).Assembly.Location),
        };

        foreach (var start in searchRoots)
        {
            var dir = start;
            while (!string.IsNullOrEmpty(dir))
            {
                if (File.Exists(Path.Combine(dir, "src", "GhostEngine.targets"))
                    || (File.Exists(Path.Combine(dir, "engine.json")) && Directory.Exists(Path.Combine(dir, "SDK"))))
                {
                    return Path.GetFullPath(dir);
                }

                dir = Directory.GetParent(dir)?.FullName;
            }
        }

        return string.Empty;
    }

    public const string LOCAL_ENGINE_PROPS_FILE = ".ghostengine.local.props";

    /// <summary>
    /// Writes or updates the gitignored machine-local <c>.ghostengine.local.props</c> pointer
    /// so CLI <c>dotnet build</c> and IDEs resolve <c>GhostEngineRoot</c> without hardcoded paths in git.
    /// </summary>
    public static void WriteLocalEngineProps(string folderPath, string engineRoot)
    {
        var propsPath = Path.Combine(folderPath, LOCAL_ENGINE_PROPS_FILE);
        var escapedRoot = System.Security.SecurityElement.Escape(Path.GetFullPath(engineRoot)) ?? string.Empty;
        var settings = GhostEngineSettings.Load();
        var fmodDir = settings.ResolveFmodSdkPath();
        var nvttDir = settings.ResolveNvttSdkPath();
        var fmodLine = !string.IsNullOrEmpty(fmodDir)
            ? $"\n    <FmodSdkDir Condition=\"'$(FmodSdkDir)' == ''\">{System.Security.SecurityElement.Escape(fmodDir)}</FmodSdkDir>"
            : string.Empty;
        var nvttLine = !string.IsNullOrEmpty(nvttDir)
            ? $"\n    <NvttSdkDir Condition=\"'$(NvttSdkDir)' == ''\">{System.Security.SecurityElement.Escape(nvttDir)}</NvttSdkDir>"
            : string.Empty;

        var content = $"""
<Project>
  <PropertyGroup>
    <GhostEngineRoot Condition="'$(GhostEngineRoot)' == ''">{escapedRoot}</GhostEngineRoot>{fmodLine}{nvttLine}
  </PropertyGroup>
</Project>
""";
        if (File.Exists(propsPath) && string.Equals(File.ReadAllText(propsPath), content, StringComparison.Ordinal))
        {
            return;
        }

        File.WriteAllText(propsPath, content);
    }

    private static void ScaffoldGameProjectFiles(string folderPath, string projectName, string engineRoot)
    {
        var rootNamespace = SanitizeIdentifier(projectName);

        var runtimeDir = Path.Combine(folderPath, "Runtime");
        var editorDir = Path.Combine(folderPath, "Editor");
        Directory.CreateDirectory(runtimeDir);
        Directory.CreateDirectory(editorDir);

        var directoryBuildPropsPath = Path.Combine(folderPath, "Directory.Build.props");
        if (!File.Exists(directoryBuildPropsPath))
        {
            var directoryBuildPropsContent = $"""
<Project>

  <!-- Machine-local engine root written by Ghost.Studio (gitignored). -->
  <Import Project="$(MSBuildThisFileDirectory){LOCAL_ENGINE_PROPS_FILE}" Condition="'$(GhostEngineRoot)' == '' and Exists('$(MSBuildThisFileDirectory){LOCAL_ENGINE_PROPS_FILE}')" />

  <PropertyGroup>
    <GhostEngineRoot Condition="'$(GhostEngineRoot)' == '' and '$(GHOST_ENGINE_ROOT)' != ''">$(GHOST_ENGINE_ROOT)</GhostEngineRoot>
  </PropertyGroup>

  <Import Project="$(GhostEngineRoot)\src\Ghost.Sdk.props" Condition="'$(GhostEngineRoot)' != '' and Exists('$(GhostEngineRoot)\src\Ghost.Sdk.props')" />
  <Import Project="$(GhostEngineRoot)\SDK\Ghost.Sdk.props" Condition="'$(GhostEngineRoot)' != '' and !Exists('$(GhostEngineRoot)\src\Ghost.Sdk.props') and Exists('$(GhostEngineRoot)\SDK\Ghost.Sdk.props')" />

  <PropertyGroup Condition="'$(GhostEngineRoot)' == '' or (!Exists('$(GhostEngineRoot)\src\Ghost.Sdk.props') and !Exists('$(GhostEngineRoot)\SDK\Ghost.Sdk.props'))">
    <TargetFramework Condition="'$(TargetFramework)' == ''">net11.0</TargetFramework>
    <ImplicitUsings Condition="'$(ImplicitUsings)' == ''">enable</ImplicitUsings>
    <Nullable Condition="'$(Nullable)' == ''">enable</Nullable>
    <AllowUnsafeBlocks Condition="'$(AllowUnsafeBlocks)' == ''">true</AllowUnsafeBlocks>
    <Configurations Condition="'$(Configurations)' == ''">Debug;Release;Debug_Editor;Release_Editor</Configurations>
  </PropertyGroup>

</Project>
""";
            File.WriteAllText(directoryBuildPropsPath, directoryBuildPropsContent);
        }

        var directoryBuildTargetsPath = Path.Combine(folderPath, "Directory.Build.targets");
        if (!File.Exists(directoryBuildTargetsPath))
        {
            const string directoryBuildTargetsContent = """
<Project>

  <Import Project="$(GhostEngineRoot)\src\Ghost.Sdk.targets" Condition="'$(GhostEngineRoot)' != '' and Exists('$(GhostEngineRoot)\src\Ghost.Sdk.targets')" />
  <Import Project="$(GhostEngineRoot)\SDK\Ghost.Sdk.targets" Condition="'$(GhostEngineRoot)' != '' and !Exists('$(GhostEngineRoot)\src\Ghost.Sdk.targets') and Exists('$(GhostEngineRoot)\SDK\Ghost.Sdk.targets')" />

</Project>
""";
            File.WriteAllText(directoryBuildTargetsPath, directoryBuildTargetsContent);
        }

        if (!string.IsNullOrEmpty(engineRoot))
        {
            WriteLocalEngineProps(folderPath, engineRoot);
        }

        var runtimeCsprojName = $"{projectName}.Runtime.csproj";
        var runtimeCsprojPath = Path.Combine(runtimeDir, runtimeCsprojName);
        if (!File.Exists(runtimeCsprojPath))
        {
            var runtimeCsprojContent = $"""
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <GhostProjectRole>Runtime</GhostProjectRole>
    <RootNamespace>{rootNamespace}</RootNamespace>
  </PropertyGroup>

</Project>
""";
            File.WriteAllText(runtimeCsprojPath, runtimeCsprojContent);
        }

        var editorCsprojPath = Path.Combine(editorDir, $"{projectName}.Editor.csproj");
        if (!File.Exists(editorCsprojPath))
        {
            var editorCsprojContent = $"""
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <GhostProjectRole>Editor</GhostProjectRole>
    <RootNamespace>{rootNamespace}.Editor</RootNamespace>
  </PropertyGroup>

  <ItemGroup>
    <ProjectReference Include="..\Runtime\{runtimeCsprojName}" />
  </ItemGroup>

</Project>
""";
            File.WriteAllText(editorCsprojPath, editorCsprojContent);
        }

        var slnxPath = Path.Combine(folderPath, $"{projectName}.slnx");
        if (!File.Exists(slnxPath))
        {
            var slnxContent = $"""
<Solution>
  <Configurations>
    <BuildType Name="Debug" />
    <BuildType Name="Release" />
    <BuildType Name="Debug_Editor" />
    <BuildType Name="Release_Editor" />
    <Platform Name="x64" />
  </Configurations>
  <Project Path="Runtime/{runtimeCsprojName}" />
  <Project Path="Editor/{projectName}.Editor.csproj" />
</Solution>
""";
            File.WriteAllText(slnxPath, slnxContent);
        }

        var gitignorePath = Path.Combine(folderPath, ".gitignore");
        if (!File.Exists(gitignorePath))
        {
            File.WriteAllText(gitignorePath, $"bin/\nobj/\n.vs/\n.ghoststudio/\n{LOCAL_ENGINE_PROPS_FILE}\n");
        }
    }

    private static string SanitizeIdentifier(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "GhostGame";
        }

        Span<char> buffer = stackalloc char[name.Length];
        var len = 0;
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (char.IsLetterOrDigit(c) || c == '_')
            {
                buffer[len++] = c;
            }
            else if (len == 0 || buffer[len - 1] != '_')
            {
                buffer[len++] = '_';
            }
        }

        var result = new string(buffer[..len]).Trim('_');
        if (string.IsNullOrEmpty(result))
        {
            return "GhostGame";
        }

        return char.IsDigit(result[0]) ? "_" + result : result;
    }

}
