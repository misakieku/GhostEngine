using System.ComponentModel;

namespace Ghost.Profiler.ViewModels;

public interface IProfilerToolViewModel : INotifyPropertyChanged
{
    string Id { get; }
    string Title { get; }
    string IconGlyph { get; }
    string StatusText { get; }
    string HintText { get; }

    void OnSessionCleared();
}
