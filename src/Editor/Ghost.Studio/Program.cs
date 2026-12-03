using Avalonia;
using System;
using System.IO;
using Ghost.Core;

namespace Ghost.Studio;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        Environment.CurrentDirectory = Path.GetDirectoryName(Environment.ProcessPath)!;

        Logger.Impl.OnLogAdded += static log => Console.WriteLine($"[{log.Level}] {log.Message}");

        var projectPath = (string?)null;
        var smokeFrames = (int?)null;

        for (int i = 0; i < args.Length; i++)
        {
            if ((args[i] == "--project" || args[i] == "-p") && i + 1 < args.Length)
            {
                projectPath = args[++i];
            }
            else if (args[i] == "--smoke-frames" && i + 1 < args.Length)
            {
                smokeFrames = int.Parse(args[++i]);
            }
            else if (string.IsNullOrEmpty(projectPath))
            {
                projectPath = args[i];
            }
        }

        var options = new StudioLaunchOptions
        {
            ProjectPath = projectPath,
            SmokeFrames = smokeFrames,
            AutoCreateTempSmokeProject = string.IsNullOrEmpty(projectPath) && smokeFrames.HasValue
        };

        App.LaunchOptions = options;

        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[FATAL] {ex}");
            return 1;
        }

        return App.ExitCode;
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace()
            .With(new Win32PlatformOptions
            {
                RenderingMode = new[] { Win32RenderingMode.AngleEgl, Win32RenderingMode.Software },
                CompositionMode = new[] { Win32CompositionMode.WinUIComposition, Win32CompositionMode.DirectComposition, Win32CompositionMode.RedirectionSurface }
            });
}
