using Ghost.AssetForge.Core.Services;
using Ghost.Core;
using Ghost.Engine.PlayMode;
using System.Diagnostics;
using System.IO.Pipes;

namespace Ghost.Editor.Core.Services;

/// <summary>
/// Execution state of an out-of-process Play Mode session.
/// </summary>
public enum PlayModeState
{
    Stopped = 0,
    Building = 1,
    Running = 2,
    Stopping = 3,
}

/// <summary>
/// Builds and launches the active game project in a separate child process with a Named Pipe bridge
/// for live log streaming, graceful Stop, and asset reimport notifications.
/// </summary>
public sealed class PlayModeService : IDisposable
{
    private readonly Lock _stateLock = new Lock();
    private readonly SemaphoreSlim _writeLock = new SemaphoreSlim(1, 1);

    private PlayModeState _state = PlayModeState.Stopped;
    private string _statusText = string.Empty;
    private Process? _gameProcess;
    private NamedPipeServerStream? _pipeServer;
    private CancellationTokenSource? _cts;
    private bool _disposed;

    public PlayModeState State => _state;
    public string StatusText => _statusText;
    public bool IsActive => _state != PlayModeState.Stopped;

    public event Action<PlayModeState, string>? StateChanged;
    public event Action<LogLevel, string, string?>? GameLogReceived;

    private void SetState(PlayModeState state, string statusText)
    {
        lock (_stateLock)
        {
            _state = state;
            _statusText = statusText;
        }

        StateChanged?.Invoke(state, statusText);
    }

    public async Task<bool> StartPlayAsync(ProjectService projectService, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_stateLock)
        {
            if (_state != PlayModeState.Stopped)
            {
                return false;
            }
        }

        var project = projectService.CurrentProject;
        if (project == null)
        {
            Logger.Warning("[PlayMode] No active project loaded.");
            return false;
        }

        var engineRoot = TryFindGhostEngineRoot();
        string? csprojPath;
        string expectedAssemblyName;
        var isGeneratedPlayer = false;

        if (!string.IsNullOrWhiteSpace(project.RuntimeCsprojPath))
        {
            try
            {
                csprojPath = PlayerHostProjectGenerator.Generate(projectService, engineRoot);
                expectedAssemblyName = SanitizeAssemblyName(project.Name);
                isGeneratedPlayer = true;
            }
            catch (Exception ex)
            {
                Logger.Error($"[PlayMode] Failed to generate player host project: {ex.Message}");
                return false;
            }
        }
        else
        {
            csprojPath = !string.IsNullOrWhiteSpace(project.CsprojPath)
                ? Path.Combine(project.RootPath, project.CsprojPath)
                : Directory.EnumerateFiles(project.RootPath, "*.csproj").FirstOrDefault();
            expectedAssemblyName = !string.IsNullOrEmpty(csprojPath) ? Path.GetFileNameWithoutExtension(csprojPath) : project.Name;
        }

        if (string.IsNullOrEmpty(csprojPath) || !File.Exists(csprojPath))
        {
            Logger.Error($"[PlayMode] Game project file not found under '{project.RootPath}'.");
            return false;
        }

        SetState(PlayModeState.Building, "Building...");

        _cts?.Dispose();
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var sessionToken = _cts.Token;

        try
        {
            var buildArgs = $"build \"{csprojPath}\" -c Debug -p:Platform=x64 -p:PublishAot=false -v q --nologo /clp:WarningsOnly";
            if (!string.IsNullOrEmpty(engineRoot))
            {
                buildArgs += $" -p:GhostEngineRoot=\"{engineRoot}\"";
            }

            Logger.Info($"[PlayMode] Building '{Path.GetFileName(csprojPath)}'...");

            var psi = new ProcessStartInfo("dotnet", buildArgs)
            {
                WorkingDirectory = project.RootPath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            using var buildProcess = Process.Start(psi);
            if (buildProcess == null)
            {
                SetState(PlayModeState.Stopped, "Build failed");
                return false;
            }

            var outTask = Task.Run(() =>
            {
                string? line;
                while ((line = buildProcess.StandardOutput.ReadLine()) != null)
                {
                    if (!string.IsNullOrWhiteSpace(line))
                    {
                        var level = line.Contains(": error ", StringComparison.OrdinalIgnoreCase) ? LogLevel.Error
                            : (line.Contains(": warning ", StringComparison.OrdinalIgnoreCase) ? LogLevel.Warning : LogLevel.Info);
                        GameLogReceived?.Invoke(level, $"[Build] {line}", null);
                    }
                }
            }, CancellationToken.None);

            var errTask = Task.Run(() =>
            {
                string? line;
                while ((line = buildProcess.StandardError.ReadLine()) != null)
                {
                    if (!string.IsNullOrWhiteSpace(line))
                    {
                        GameLogReceived?.Invoke(LogLevel.Error, $"[Build] {line}", null);
                    }
                }
            }, CancellationToken.None);

            try
            {
                await buildProcess.WaitForExitAsync(sessionToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    if (!buildProcess.HasExited)
                    {
                        buildProcess.Kill(entireProcessTree: true);
                    }
                }
                catch
                {
                }

                SetState(PlayModeState.Stopped, "Build cancelled");
                return false;
            }

            await Task.WhenAll(outTask, errTask).ConfigureAwait(false);

            if (buildProcess.ExitCode != 0)
            {
                Logger.Error($"[PlayMode] Build failed with exit code {buildProcess.ExitCode}.");
                SetState(PlayModeState.Stopped, "Build failed");
                return false;
            }
        }
        catch (Exception ex)
        {
            Logger.Error($"[PlayMode] Build failed: {ex.Message}");
            SetState(PlayModeState.Stopped, "Build failed");
            return false;
        }

        var csprojDir = Path.GetDirectoryName(csprojPath) ?? project.RootPath;
        var gameExe = FindBuiltGameExecutable(isGeneratedPlayer ? csprojDir : project.RootPath, expectedAssemblyName, fallbackRoot: project.RootPath);
        if (string.IsNullOrEmpty(gameExe))
        {
            Logger.Error($"[PlayMode] Built game executable not found under '{Path.Combine(csprojDir, "bin")}'.");
            SetState(PlayModeState.Stopped, "Executable not found");
            return false;
        }

        var pipeName = $"GhostStudio.Play.{Environment.ProcessId}.{Guid.NewGuid():N}";
        var pipeServer = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        _pipeServer = pipeServer;

        var launchArgs = $"--editor-pipe \"{pipeName}\"";

        var process = new Process
        {
            StartInfo = new ProcessStartInfo(gameExe, launchArgs)
            {
                WorkingDirectory = Path.GetDirectoryName(gameExe),
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = false,
            },
            EnableRaisingEvents = true,
        };
        _gameProcess = process;

        process.OutputDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
            {
                GameLogReceived?.Invoke(LogLevel.Info, e.Data, null);
            }
        };

        process.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
            {
                GameLogReceived?.Invoke(LogLevel.Error, e.Data, null);
            }
        };

        process.Exited += (_, _) => HandleProcessExited(process, pipeServer);

        try
        {
            if (!process.Start())
            {
                CleanupSessionResources(process, pipeServer);
                SetState(PlayModeState.Stopped, "Launch failed");
                return false;
            }

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }
        catch (Exception ex)
        {
            Logger.Error($"[PlayMode] Failed to launch '{gameExe}': {ex.Message}");
            CleanupSessionResources(process, pipeServer);
            SetState(PlayModeState.Stopped, "Launch failed");
            return false;
        }

        _ = Task.Run(() => RunPipeReadLoopAsync(pipeServer, sessionToken), CancellationToken.None);

        Logger.Info($"[PlayMode] Launched '{Path.GetFileName(gameExe)}' (PID {process.Id}).");
        SetState(PlayModeState.Running, "Playing");
        return true;
    }

    public async Task StopPlayAsync()
    {
        Process? process;
        NamedPipeServerStream? pipe;

        lock (_stateLock)
        {
            if (_state == PlayModeState.Stopped)
            {
                return;
            }

            if (_state == PlayModeState.Building)
            {
                _cts?.Cancel();
                SetState(PlayModeState.Stopped, "Build cancelled");
                return;
            }

            if (_state == PlayModeState.Stopping)
            {
                return;
            }

            _state = PlayModeState.Stopping;
            _statusText = "Stopping...";
            process = _gameProcess;
            pipe = _pipeServer;
        }

        StateChanged?.Invoke(PlayModeState.Stopping, "Stopping...");

        if (pipe != null && pipe.IsConnected)
        {
            try
            {
                await _writeLock.WaitAsync().ConfigureAwait(false);
                try
                {
                    await PlayModePipeCodec.WriteStopAsync(pipe, CancellationToken.None).ConfigureAwait(false);
                }
                finally
                {
                    _writeLock.Release();
                }
            }
            catch
            {
            }
        }

        if (process != null)
        {
            try
            {
                if (!process.HasExited)
                {
                    using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(2.5));
                    try
                    {
                        await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        if (!process.HasExited)
                        {
                            process.Kill(entireProcessTree: true);
                        }
                    }
                }
            }
            catch
            {
            }
        }

        CleanupSessionResources(process, pipe);
        SetState(PlayModeState.Stopped, "Stopped");
    }

    public void NotifyAssetReimported(Guid assetGuid)
    {
        if (assetGuid == Guid.Empty)
        {
            return;
        }

        var pipe = _pipeServer;
        if (_state != PlayModeState.Running || pipe == null || !pipe.IsConnected)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await _writeLock.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (pipe.IsConnected)
                    {
                        await PlayModePipeCodec.WriteAssetReimportedAsync(pipe, assetGuid, CancellationToken.None).ConfigureAwait(false);
                    }
                }
                finally
                {
                    _writeLock.Release();
                }
            }
            catch
            {
            }
        });
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_state != PlayModeState.Stopped)
        {
            try
            {
                StopPlayAsync().Wait(TimeSpan.FromSeconds(2));
            }
            catch
            {
            }
        }

        _cts?.Dispose();
        _cts = null;
        _writeLock.Dispose();
    }

    private async Task RunPipeReadLoopAsync(NamedPipeServerStream pipeServer, CancellationToken ct)
    {
        try
        {
            await pipeServer.WaitForConnectionAsync(ct).ConfigureAwait(false);
            while (!ct.IsCancellationRequested && pipeServer.IsConnected)
            {
                var msg = await PlayModePipeCodec.TryReadMessageAsync(pipeServer, ct).ConfigureAwait(false);
                if (msg == null)
                {
                    break;
                }

                switch (msg.Value.Type)
                {
                    case PlayModeMessageType.Log:
                        GameLogReceived?.Invoke(msg.Value.LogLevel, msg.Value.Text ?? string.Empty, msg.Value.StackTrace);
                        break;
                    case PlayModeMessageType.Ready:
                        Logger.Info($"[PlayMode] Game bridge connected (PID {msg.Value.ProcessId}).");
                        break;
                    case PlayModeMessageType.Exiting:
                        Logger.Info($"[PlayMode] Game exiting (code {msg.Value.ExitCode}).");
                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (IOException)
        {
        }
    }

    private void HandleProcessExited(Process process, NamedPipeServerStream pipeServer)
    {
        var exitCode = 0;
        try
        {
            exitCode = process.ExitCode;
        }
        catch
        {
        }

        bool shouldTransition;
        lock (_stateLock)
        {
            shouldTransition = _state == PlayModeState.Running && ReferenceEquals(_gameProcess, process);
        }

        if (!shouldTransition)
        {
            return;
        }

        if (exitCode != 0)
        {
            Logger.Warning($"[PlayMode] Game process exited with non-zero code {exitCode}.");
        }
        else
        {
            Logger.Info("[PlayMode] Game process exited cleanly.");
        }

        CleanupSessionResources(process, pipeServer);
        SetState(PlayModeState.Stopped, exitCode != 0 ? $"Exited ({exitCode})" : "Stopped");
    }

    private void CleanupSessionResources(Process? process, NamedPipeServerStream? pipeServer)
    {
        try
        {
            _cts?.Cancel();
        }
        catch
        {
        }

        lock (_stateLock)
        {
            if (ReferenceEquals(_gameProcess, process))
            {
                _gameProcess = null;
            }

            if (ReferenceEquals(_pipeServer, pipeServer))
            {
                _pipeServer = null;
            }
        }

        try { pipeServer?.Dispose(); } catch { }
        try { process?.Dispose(); } catch { }
    }

    private static string? TryFindGhostEngineRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if ((File.Exists(Path.Combine(dir.FullName, "GhostEngine.slnx"))
                && File.Exists(Path.Combine(dir.FullName, "src", "GhostEngine.targets")))
                || (File.Exists(Path.Combine(dir.FullName, "engine.json"))
                && Directory.Exists(Path.Combine(dir.FullName, "SDK"))))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        return null;
    }

    private static string? FindBuiltGameExecutable(string searchRoot, string assemblyName, string? fallbackRoot = null)
    {
        var result = FindBuiltGameExecutableInDir(Path.Combine(searchRoot, "bin"), assemblyName);
        if (result != null)
        {
            return result;
        }

        if (!string.IsNullOrEmpty(fallbackRoot) && !string.Equals(fallbackRoot, searchRoot, StringComparison.OrdinalIgnoreCase))
        {
            return FindBuiltGameExecutableInDir(Path.Combine(fallbackRoot, "bin"), assemblyName);
        }

        return null;
    }

    private static string? FindBuiltGameExecutableInDir(string binDir, string assemblyName)
    {
        if (!Directory.Exists(binDir))
        {
            return null;
        }

        var exeName = assemblyName + ".exe";
        var candidates = Directory.EnumerateFiles(binDir, exeName, SearchOption.AllDirectories)
            .Where(static p => p.Contains($"{Path.DirectorySeparatorChar}Debug{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .ToList();

        if (candidates.Count > 0)
        {
            return candidates[0];
        }

        return Directory.EnumerateFiles(binDir, exeName, SearchOption.AllDirectories)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
    }

    private static string SanitizeAssemblyName(string name)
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
