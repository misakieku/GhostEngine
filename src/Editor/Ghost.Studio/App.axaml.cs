using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using Ghost.AssetForge.Core.Models;
using Ghost.AssetForge.Core.Services;
using Ghost.Studio.Dialogs;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;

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
        var userSettings = GhostEngineSettings.Load();
        if (!string.IsNullOrWhiteSpace(userSettings.ThemePreference) && !string.Equals(userSettings.ThemePreference, "System", StringComparison.OrdinalIgnoreCase))
        {
            ProjectHubWindow.ApplyThemePreference(userSettings.ThemePreference);
        }

        SyncStudioBrushesFromArc();
        ArcTheme.Manager.StateChanged += (_, _) => SyncStudioBrushesFromArc();

        _bakerRegistry = new BakerRegistry();
        var projectService = new ProjectService(_bakerRegistry);
        RegisterCurrentEngineInstall();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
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

            if (!string.IsNullOrEmpty(LaunchOptions.ProjectPath))
            {
                var projName = Path.GetFileNameWithoutExtension(LaunchOptions.ProjectPath);
                var splash = LaunchOptions.SmokeFrames.HasValue
                    ? null
                    : new StudioSplashWindow($"Opening {projName}", "Loading project configuration...");
                splash?.Show();

                projectService.OpenProject(LaunchOptions.ProjectPath);
                if (!LaunchOptions.SmokeFrames.HasValue && projectService.CurrentProject != null)
                {
                    GhostEngineSettings.RecordRecentProject(projectService.CurrentProject);
                }

                desktop.MainWindow = new MainWindow(projectService, LaunchOptions, splash);
            }
            else if (LaunchOptions.AutoCreateTempSmokeProject)
            {
                _tempSmokeProjectDir = Path.Combine(Path.GetTempPath(), "GhostStudioSmoke_" + Guid.NewGuid().ToString("N"));
                projectService.CreateProject(_tempSmokeProjectDir, "SmokeProject");
                desktop.MainWindow = new MainWindow(projectService, LaunchOptions);
            }
            else
            {
                var hub = new ProjectHubWindow(projectService);
                hub.ProjectReady += _ =>
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        var projName = projectService.CurrentProject?.Name ?? "Project";
                        var splash = new StudioSplashWindow($"Opening {projName}", "Preparing Studio workspace...");
                        splash.Show();

                        var mainWindow = new MainWindow(projectService, LaunchOptions, splash);
                        desktop.MainWindow = mainWindow;
                        mainWindow.Show();
                        hub.Close();
                    });
                };
                desktop.MainWindow = hub;
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static void RegisterCurrentEngineInstall()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var isSource = File.Exists(Path.Combine(dir.FullName, "src", "GhostEngine.targets"));
            var isBinary = File.Exists(Path.Combine(dir.FullName, "engine.json")) && Directory.Exists(Path.Combine(dir.FullName, "SDK"));
            if (isSource || isBinary)
            {
                GhostEngineSettings.RegisterEngine(isSource ? "dev" : "0.1.0", dir.FullName);
                return;
            }

            dir = dir.Parent;
        }
    }

    private void SyncStudioBrushesFromArc()
    {
        SyncBrush("StudioCanvasBrush", ArcDesignTokenKind.Background);
        SyncBrush("StudioPanelBrush", ArcDesignTokenKind.Surface);
        SyncBrush("StudioPanelElevatedBrush", ArcDesignTokenKind.SurfaceRaised);
        SyncBrush("StudioHeaderBarBrush", ArcDesignTokenKind.SurfaceMuted);
        SyncBrush("StudioRecessedBrush", ArcDesignTokenKind.SurfaceMuted);
        SyncBrush("StudioControlBrush", ArcDesignTokenKind.ControlFill);
        SyncBrush("StudioControlHoveredBrush", ArcDesignTokenKind.SurfaceRaised);
        SyncBrush("StudioControlActiveBrush", ArcDesignTokenKind.BorderStrong);
        SyncBrush("StudioBorderBrush", ArcDesignTokenKind.Border);
        SyncBrush("StudioBorderSubtleBrush", ArcDesignTokenKind.BorderSubtle);
        SyncBrush("StudioTextPrimaryBrush", ArcDesignTokenKind.Foreground);
        SyncBrush("StudioTextSecondaryBrush", ArcDesignTokenKind.TextSecondary);
        SyncBrush("StudioTextDisabledBrush", ArcDesignTokenKind.TextMuted);
        SyncBrush("StudioAccentBrush", ArcDesignTokenKind.Accent);
        SyncBrush("StudioAccentHoveredBrush", ArcDesignTokenKind.AccentStrong);
        SyncBrush("StudioAccentActiveBrush", ArcDesignTokenKind.AccentStrong);
        SyncBrush("StudioAccentSubtleBrush", ArcDesignTokenKind.AccentSubtle);
        SyncBrush("StudioErrorBrush", ArcDesignTokenKind.Danger);
        SyncBrush("StudioWarningBrush", ArcDesignTokenKind.Warning);
        SyncBrush("StudioSuccessBrush", ArcDesignTokenKind.Success);
        SyncSelectionBrushes();
    }

    private void SyncSelectionBrushes()
    {
        if (this.TryFindResource(ArcDesignTokenKind.Surface, ActualThemeVariant, out var sVal) && sVal is ISolidColorBrush surfaceBrush
            && this.TryFindResource(ArcDesignTokenKind.ControlOn, ActualThemeVariant, out var cVal) && cVal is ISolidColorBrush controlOnBrush)
        {
            var s = surfaceBrush.Color;
            var c = controlOnBrush.Color;
            Resources["StudioSelectionBrush"] = new SolidColorBrush(BlendColor(s, c, 0.30));
            Resources["StudioSelectionBorderBrush"] = new SolidColorBrush(BlendColor(s, c, 0.65));
        }
    }

    private static Color BlendColor(Color baseColor, Color tintColor, double amount)
    {
        var t = Math.Clamp(amount, 0.0, 1.0);
        var r = (byte)Math.Clamp(Math.Round(baseColor.R + (tintColor.R - baseColor.R) * t), 0, 255);
        var g = (byte)Math.Clamp(Math.Round(baseColor.G + (tintColor.G - baseColor.G) * t), 0, 255);
        var b = (byte)Math.Clamp(Math.Round(baseColor.B + (tintColor.B - baseColor.B) * t), 0, 255);
        return Color.FromArgb(255, r, g, b);
    }

    private void SyncBrush(string studioKey, ArcDesignTokenKind tokenKind)
    {
        if (this.TryFindResource(tokenKind, ActualThemeVariant, out var value) && value is IBrush brush)
        {
            Resources[studioKey] = brush;
        }
    }
}
