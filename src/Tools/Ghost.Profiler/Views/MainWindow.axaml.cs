using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Ghost.Profiler.ViewModels;
using Ghost.Profiler.ViewModels.Tools;
using Ghost.Profiler.Views.Dialogs;
using Ghost.Profiler.Views.Tools;

namespace Ghost.Profiler.Views;

public sealed partial class MainWindow : Window
{
    private sealed class CachedToolTemplate : IDataTemplate
    {
        private readonly Dictionary<IProfilerToolViewModel, Control> _cache = new();

        public Control? Build(object? param)
        {
            if (param is not IProfilerToolViewModel vm)
            {
                return null;
            }

            if (_cache.TryGetValue(vm, out var existing))
            {
                return existing;
            }

            Control created = vm switch
            {
                FrameProfilerViewModel => new FrameProfilerView { DataContext = vm },
                RenderGraphViewModel => new RenderGraphView { DataContext = vm },
                _ => new TextBlock { Text = $"Unsupported tool: {vm.Title}" },
            };

            _cache[vm] = created;
            return created;
        }

        public bool Match(object? data) => data is IProfilerToolViewModel;
    }

    private readonly MainWindowViewModel _viewModel;

    public MainWindow()
        : this(null)
    {
    }

    public MainWindow(string? initialTraceFile)
    {
        InitializeComponent();

        _viewModel = new MainWindowViewModel();
        DataContext = _viewModel;
        ToolContentHost.ContentTemplate = new CachedToolTemplate();

        if (!string.IsNullOrEmpty(initialTraceFile))
        {
            _viewModel.LoadTraceFile(initialTraceFile);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _viewModel.Dispose();
        base.OnClosed(e);
    }

    private void OnClearClick(object? sender, RoutedEventArgs e)
    {
        _viewModel.ClearSession();
    }

    private async void OnOpenClick(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open GhostEngine Profiler Trace",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("GhostEngine Trace (*.gprof)")
                {
                    Patterns = new[] { "*.gprof" },
                },
            },
        });

        if (files.Count > 0)
        {
            var path = files[0].TryGetLocalPath();
            if (!string.IsNullOrEmpty(path))
            {
                _viewModel.LoadTraceFile(path);
            }
        }
    }

    private async void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        var (frameCount, trackCount, rgCount) = _viewModel.GetExportCounts();
        if (frameCount == 0 && rgCount == 0)
        {
            return;
        }

        var dialog = new SaveGprofDialog(frameCount, trackCount, rgCount);
        var sections = await dialog.ShowDialog<Core.GprofExportSections?>(this);
        if (!sections.HasValue || sections.Value == Core.GprofExportSections.None)
        {
            return;
        }

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save GhostEngine Profiler Trace",
            DefaultExtension = "gprof",
            SuggestedFileName = $"capture_{DateTime.Now:yyyyMMdd_HHmmss}.gprof",
            FileTypeChoices = new[]
            {
                new FilePickerFileType("GhostEngine Trace (*.gprof)")
                {
                    Patterns = new[] { "*.gprof" },
                },
            },
        });

        if (file != null)
        {
            var path = file.TryGetLocalPath();
            if (!string.IsNullOrEmpty(path))
            {
                _viewModel.SaveTraceFile(path, sections.Value);
            }
        }
    }
}
