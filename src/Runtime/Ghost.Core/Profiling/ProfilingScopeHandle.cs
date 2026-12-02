using System.Runtime.CompilerServices;

namespace Ghost.Core.Profiling;

/// <summary>
/// Stack-only scope guard that ends the active <see cref="EngineProfiler"/> scope when disposed.
/// </summary>
public readonly ref struct ProfilingScopeHandle
{
    private readonly bool _active;

    internal ProfilingScopeHandle(bool active)
    {
        _active = active;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Dispose()
    {
        if (_active)
        {
            EngineProfiler.EndProfilingScope();
        }
    }
}
