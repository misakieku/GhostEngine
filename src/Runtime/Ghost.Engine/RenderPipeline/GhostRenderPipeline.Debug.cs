using Ghost.Core;
using Ghost.Graphics.RenderGraphModule;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.CompilerServices;

namespace Ghost.Engine.RenderPipeline;

internal partial class GhostRenderPipeline
{
    private delegate Identifier<RGTexture> DebugViewRecorder(RenderGraph renderGraph, Identifier<RGTexture> target, Identifier<RGTexture> depthTexture, uint2 screenSize);

    private DebugViewRecorder?[] _debugViews = Array.Empty<DebugViewRecorder?>();

    private void InitializeDebugViews()
    {
        var values = Enum.GetValues<RenderPipelineDebugMode>();
        var maxIndex = 0;
        for (var i = 0; i < values.Length; i++)
        {
            var index = (int)values[i];
            if (index > maxIndex)
            {
                maxIndex = index;
            }
        }

        _debugViews = new DebugViewRecorder?[maxIndex + 1];

        RegisterDebugView(RenderPipelineDebugMode.VsmPageStateHeatmap, RecordVsmDebugView);
        RegisterDebugView(RenderPipelineDebugMode.VsmClipmapLevels, RecordVsmDebugView);
        RegisterDebugView(RenderPipelineDebugMode.VsmStaticDynamicLayer, RecordVsmDebugView);
        RegisterDebugView(RenderPipelineDebugMode.VsmReceiverMask, RecordVsmDebugView);
        RegisterDebugView(RenderPipelineDebugMode.VsmInvalidation, RecordVsmDebugView);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void RegisterDebugView(RenderPipelineDebugMode mode, DebugViewRecorder recorder)
    {
        var index = (int)mode;
        Logger.DebugAssert(mode != RenderPipelineDebugMode.None && (uint)index < (uint)_debugViews.Length, "Invalid debug view mode registration.");
        _debugViews[index] = recorder;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool IsDebugModeActive(RenderPipelineDebugMode mode) => _settings.DebugMode == mode;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool IsVsmDebugModeActive()
    {
        return _settings.DebugMode is RenderPipelineDebugMode.VsmPageStateHeatmap
            or RenderPipelineDebugMode.VsmClipmapLevels
            or RenderPipelineDebugMode.VsmStaticDynamicLayer
            or RenderPipelineDebugMode.VsmReceiverMask
            or RenderPipelineDebugMode.VsmInvalidation;
    }

    private Identifier<RGTexture> AddDebugViewPass(RenderGraph renderGraph, Identifier<RGTexture> target, Identifier<RGTexture> depthTexture, uint2 screenSize)
    {
        var mode = _settings.DebugMode;
        if (mode == RenderPipelineDebugMode.None)
        {
            return target;
        }

        var index = (int)mode;
        if ((uint)index >= (uint)_debugViews.Length)
        {
            return target;
        }

        var recorder = _debugViews[index];
        if (recorder == null)
        {
            return target;
        }

        return recorder(renderGraph, target, depthTexture, screenSize);
    }
}
