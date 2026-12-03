using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Ghost.AssetForge.Core.Services;
using System;
using System.IO;

namespace Ghost.Studio;

public partial class App : Application
{
    private BakerRegistry? _bakerRegistry;
    private string? _tempSmokeProjectDir;

    public static StudioLaunchOptions LaunchOptions { get; set; } = null!;
    public static int ExitCode { get; set; } = 0;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        _bakerRegistry = new BakerRegistry();
        var projectService = new ProjectService(_bakerRegistry);

        if (!string.IsNullOrEmpty(LaunchOptions.ProjectPath))
        {
            projectService.OpenProject(LaunchOptions.ProjectPath);
        }
        else if (LaunchOptions.AutoCreateTempSmokeProject)
        {
            _tempSmokeProjectDir = Path.Combine(Path.GetTempPath(), "GhostStudioSmoke_" + Guid.NewGuid().ToString("N"));
            projectService.CreateProject(_tempSmokeProjectDir, "SmokeProject");
        }

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow(projectService, LaunchOptions);
            desktop.Exit += (_, _) =>
            {
                _bakerRegistry?.Dispose();
                _bakerRegistry = null;

                if (!string.IsNullOrEmpty(_tempSmokeProjectDir) && Directory.Exists(_tempSmokeProjectDir))
                {
                    try
                    {
                        Directory.Delete(_tempSmokeProjectDir, recursive: true);
                    }
                    catch
                    {
                    }
                }
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
