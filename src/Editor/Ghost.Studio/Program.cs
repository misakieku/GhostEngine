#if !GHOST_EDITOR && !GHOST_BYPASS_EDITOR
#error Ghost.Studio was built without GHOST_EDITOR. Switch configuration to Debug_Editor or Release_Editor to enable gizmos, picking, and prefab component inspection.
#endif

using Avalonia;
using Ghost.Core;
using TKCode.Arc;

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

        for (var i = 0; i < args.Length; i++)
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
            .UseArc(arc => arc
                .UseArcControls()
                .UseArcDock()
                .WithTheme(t => t
                    .Appearance(ArcAppearance.System)
                    .Accent(ArcAccentPreset.Neutral)
                    .Compact()
                    .Token("TypeXS", "11")
                    .Token("TypeSM", "12")
                    .Token("TypeBase", "13")
                    .Token("ControlSizeSM", "24")
                    .Token("ControlSizeMD", "28")
                    .Token("RadiusControl", "6")
                    .Token("RadiusPanel", "8")
                    .Token("RadiusSurface", "10")
                    .Token("RadiusStep15", "4")
                    .Token("ToggleGroup", "GroupPadding", "2")
                    .Token("ToggleGroup", "ItemSizeSM", "18")
                    .Token("TitleBar", "Height", "30")
                    .Token("TitleBar", "TitleFontSize", "12")
                    .Token("TitleBar", "CaptionButtonSize", "24")
                    .Token("DockTab", "Height", "24")
                    .Token("DockTab", "FontSize", "12")
                    .Token("DockTab", "InlinePadding", "8,0")
                    .Token("DockGroupView", "StripHeight", "26")
                    .Token("MenuEntry", "RowHeight", "24")
                    .Token("MenuEntry", "ContextRowHeight", "24")
                    .Token("MenuEntry", "RowRadius", "6")
                    .Token("TreeView", "RowSlotHeight", "24")
                    .Token("TreeView", "RowRadius", "4")
                    .Token("TreeView", "IndentWidth", "16")
                    .Token("TreeView", "RowInlinePadding", "6")
                    .Token("TreeView", "ContentGap", "6")
                    .Token("TreeView", "TreePadding", "4")
                    .Token("TreeView", "TreeCornerRadius", "0")
                    .Token("ScrubInput", "ShellHeightSM", "24")
                    .Token("ScrubInput", "ShellRadiusSM", "4")
                    .Token("ScrubInput", "HandleMinWidth", "18")
                    .Token("ScrubInput", "HandlePadding", "5,0,2,0")
                    .Token("ScrubInput", "BodyPadding", "0,0,5,0")
                    .Token("ScrubInput", "EditorPadding", "2,0,0,0")
                    .Token("ColorPicker", "TriggerHeightSM", "24")
                    .Token("ColorPicker", "TriggerRadiusSM", "4")
                    .Token("ColorPicker", "TriggerInsetSM", "4,3,8,3")
                    .Token("ColorPicker", "ChipDiameterSM", "16")))
            .LogToTrace()
            .With(new Win32PlatformOptions
            {
                RenderingMode = new[] { Win32RenderingMode.AngleEgl, Win32RenderingMode.Software },
                CompositionMode = new[] { Win32CompositionMode.WinUIComposition, Win32CompositionMode.DirectComposition, Win32CompositionMode.RedirectionSurface }
            });
}
