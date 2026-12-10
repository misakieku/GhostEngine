using Ghost.Core;
using Ghost.Graphics.Core;
using Ghost.Graphics.RenderGraphModule;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;
using Misaki.HighPerformance.Mathematics;
using Misaki.HighPerformance.Mathematics.Geometry;

namespace Ghost.Graphics;

public interface IRenderPayload : IDisposable
{
    /// <summary>
    /// Gets or sets the logical CPU frame index associated with this payload.
    /// </summary>
    ulong FrameIndex { get; set; }

    /// <summary>
    /// The list of render requests to be processed by the render pipeline.
    /// </summary>
    ReadOnlySpan<RenderRequest> RenderRequests { get; }

    /// <summary>
    /// Adds a render request to the stateless payload, which will be processed by the render pipeline during the rendering phase.
    /// </summary>
    /// <remarks>
    /// This method is not thread-safe and should be called from the main thread.
    /// </remarks>
    /// <param name="renderRequest">The render request to be added.</param>
    void AddRenderRequest(scoped in RenderRequest renderRequest);

    /// <summary>
    /// Resets the payload, clearing all render requests and preparing it for the next frame.
    /// </summary>
    void Reset();

    /// <summary>
    /// Begins recording for the frame on the simulation thread.
    /// </summary>
    void BeginRecord() { }

    /// <summary>
    /// Finalizes recording of the payload for the current frame before handing off to the render thread.
    /// </summary>
    void EndRecord() { }
}

public interface IRenderPipeline : IDisposable
{
    /// <summary>
    /// Creates a new per-frame payload instance for this render pipeline.
    /// </summary>
    /// <returns>A new instance of <see cref="IRenderPayload"/>.</returns>
    IRenderPayload CreatePayload();

    /// <summary>
    /// Records pre-graph commands into the open <see cref="RenderContext.GraphicsCommandBuffer"/> (the frame prelude).
    /// The command buffer must be open when this is called; the outer frame owns Begin, End, and submission.
    /// </summary>
    /// <param name="ctx">The render context for the current frame.</param>
    /// <param name="commandBuffer">The command buffer to record commands into.</param>
    /// <param name="frameIndex">The index of the current frame.</param>
    /// <param name="payload">The payload containing the render requests for the current frame.</param>
    void RecordPrelude(scoped in RenderContext ctx, ICommandBuffer commandBuffer, int frameIndex, IRenderPayload payload);

    /// <summary>
    /// Compiles and executes the render graph, submitting its native command buffers through the
    /// frame scheduler embedded in <paramref name="executionContext"/>.
    /// </summary>
    /// <param name="ctx">The resource context for the current frame.</param>
    /// <param name="frameIndex">The ring-buffer slot index of the current frame.</param>
    /// <param name="frameNumber">The monotonically increasing submitted frame counter.</param>
    /// <param name="payload">The payload containing the render requests for the current frame.</param>
    /// <param name="executionContext">The execution context containing the frame scheduler and command allocators.</param>
    /// <returns>The result of the graph execution.</returns>
    Result ExecuteGraph(scoped in ResourceContext ctx, int frameIndex, ulong frameNumber, IRenderPayload payload, in RenderGraphExecutionContext executionContext);
}

public readonly ref struct RenderViewData : IDisposable
{
    private readonly ref readonly RenderRequest _request;
    private readonly SwapChainManager _swapChainManager;

    private readonly Handle<GPUTexture> _colorTexture;
    private readonly TextureFormat _colorFormat;
    private readonly uint2 _screenSize;
    private readonly ResourceBarrierData _barrier;

    public readonly ref readonly RenderRequest Request => ref _request;
    public readonly Handle<GPUTexture> ColorTexture => _colorTexture;
    public readonly TextureFormat ColorFormat => _colorFormat;
    public readonly uint2 ScreenSize => _screenSize;
    public readonly ResourceBarrierData Barrier => _barrier;

    public RenderViewData(SwapChainManager swapChainManager, IResourceDatabase resourceDatabase, ref readonly RenderRequest request, ResourceBarrierData colorTargetBarrier)
    {
        _request = ref request;
        _swapChainManager = swapChainManager;

        if (request.swapChainIndex < 0)
        {
            _colorTexture = request.colorTarget;
            _barrier = colorTargetBarrier;

            Logger.DebugAssert(_colorTexture.IsValid, "Invalid color target texture.");

        }
        else if (swapChainManager.TryGetSwapChain(request.swapChainIndex, out var swapChain))
        {
            _colorTexture = swapChain.GetCurrentBackBuffer();
            _barrier = ResourceBarrierData.Present;
        }
        else
        {
            throw new InvalidOperationException($"Invalid swap chain index: {request.swapChainIndex}");
        }

        var (desc, error) = resourceDatabase.GetResourceDescription(_colorTexture.AsResource());
        if (error.IsFailure)
        {
            throw new InvalidOperationException($"Failed to get resource description for color target texture. Error: {error}");
        }

        _colorFormat = desc.TextureDescriptor.Format;
        _screenSize = new uint2(desc.TextureDescriptor.Width, desc.TextureDescriptor.Height);
    }

    public void Dispose()
    {
        if (_request.swapChainIndex >= 0)
        {
            _swapChainManager.ReleaseSwapChain(_request.swapChainIndex);
        }
    }
}

public static class RenderPipelineUtility
{
    public static void GetVPMatrices(scoped in RenderRequest request, uint2 screenSize, out float4x4 view, out float4x4 projection, bool reversedZ = false)
    {
        var aspectScreen = (float)screenSize.x / screenSize.y;

        // Camera-relative view matrix: zero out translation so view matrix is pure rotation
        var camRelLtw = request.view.localToWorld;
        camRelLtw.c3 = new float4(0.0f, 0.0f, 0.0f, 1.0f);
        view = math.inverse(camRelLtw);

        var vfov = 2.0f * math.atan(request.view.sensorSize.y / (2.0f * request.view.focalLength));
        var hfov = 2.0f * math.atan(request.view.sensorSize.x / (2.0f * request.view.focalLength));
        var aspectSensor = request.view.sensorSize.x / request.view.sensorSize.y;

        float vfovF;
        switch (request.view.gateFit)
        {
            case GateFit.Vertical:
                vfovF = vfov;
                break;

            case GateFit.Horizontal:
                // Adjust VFOV so that the sensor width fits the screen width
                var horizontalAspectBuffer = math.tan(hfov * 0.5f);
                vfovF = 2.0f * math.atan(horizontalAspectBuffer / aspectScreen);
                break;

            case GateFit.Fill:
                if (aspectSensor > aspectScreen)
                {
                    goto case GateFit.Vertical;
                }
                else
                {
                    goto case GateFit.Horizontal;
                }

            case GateFit.Overscan:
                if (aspectSensor > aspectScreen)
                {
                    goto case GateFit.Horizontal;
                }
                else
                {
                    goto case GateFit.Vertical;
                }
            default:
                vfovF = vfov;
                break;
        }

        var m_11 = 1.0f / math.tan(vfovF * 0.5f);
        var m_00 = m_11 / aspectScreen;

        float m_22;
        float m_23;

        if (reversedZ)
        {
            // Reversed-Z: Near -> 1.0, Far -> 0.0
            m_22 = request.view.nearClipPlane / (request.view.nearClipPlane - request.view.farClipPlane);
            m_23 = (request.view.farClipPlane * request.view.nearClipPlane) / (request.view.farClipPlane - request.view.nearClipPlane);
        }
        else
        {
            // Standard Z: Near -> 0.0, Far -> 1.0
            m_22 = request.view.farClipPlane / (request.view.farClipPlane - request.view.nearClipPlane);
            m_23 = -(request.view.farClipPlane * request.view.nearClipPlane) / (request.view.farClipPlane - request.view.nearClipPlane);
        }

        projection = new float4x4
        (
            m_00, 0, 0, 0,
            0, m_11, 0, 0,
            0, 0, m_22, m_23,
            0, 0, 1, 0
        );
    }

    public static void GetVPMatricesReversedZ(scoped in RenderRequest request, uint2 screenSize, out float4x4 view, out float4x4 projection)
    {
        GetVPMatrices(in request, screenSize, out view, out projection, reversedZ: true);
    }

    public static void GetVPMatricesReversedZ(scoped in RenderRequest request, uint2 screenSize, float2 jitterPixels, out float4x4 view, out float4x4 jitteredProjection, out float4x4 unjitteredProjection)
    {
        GetVPMatrices(in request, screenSize, out view, out unjitteredProjection, reversedZ: true);
        jitteredProjection = unjitteredProjection;
        if (screenSize.x > 0u && screenSize.y > 0u)
        {
            jitteredProjection.c2.x += 2.0f * jitterPixels.x / screenSize.x;
            jitteredProjection.c2.y -= 2.0f * jitterPixels.y / screenSize.y;
        }
    }
}
