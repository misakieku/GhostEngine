using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Ghost.Profiler.Views;

namespace Ghost.Profiler;

public sealed class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var initialFile = desktop.Args is { Length: > 0 } args && File.Exists(args[0]) ? args[0] : null;
            desktop.MainWindow = new MainWindow(initialFile);
        }

        base.OnFrameworkInitializationCompleted();
    }
}
