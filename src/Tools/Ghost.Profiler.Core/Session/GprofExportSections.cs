namespace Ghost.Profiler.Core;

[Flags]
public enum GprofExportSections
{
    None = 0,
    Timeline = 1 << 0,
    RenderGraph = 1 << 1,
    All = Timeline | RenderGraph,
}
