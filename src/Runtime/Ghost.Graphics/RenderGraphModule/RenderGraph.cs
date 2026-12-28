using Ghost.Core;
using Ghost.Core.Graphics;
using Ghost.Graphics.FrameScheduling;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;
using Misaki.HighPerformance.LowLevel.Buffer;
using System.Runtime.CompilerServices;

namespace Ghost.Graphics.RenderGraphModule;

public readonly struct RGExecution
{
    /// <summary>
    /// Gets the optional diagnostic dump generated for this execution.
    /// </summary>
    public RenderGraphDump? Dump
    {
        get; init;
    }

    /// <summary>
    /// Gets the terminal Graphics submission produced by this execution.
    /// </summary>
    public SubmissionHandle GraphicsSubmission
    {
        get; init;
    }

    /// <summary>
    /// Gets the terminal Compute submission produced by this execution, or an invalid handle when no native Compute submission was made.
    /// </summary>
    public SubmissionHandle ComputeSubmission
    {
        get; init;
    }
}

/// <summary>
/// Main render graph class that manages heap allocation and pass execution.
/// </summary>
public sealed class RenderGraph : IDisposable
{
    private static int s_nextId;
    private static readonly Lock s_registryLock = new();
    private static RenderGraph[] s_activeGraphs = Array.Empty<RenderGraph>();

    private readonly IResourceDatabase _resourceDatabase;
    private readonly ResourceManager _resourceManager;

    private MemoryPool<TLSF, TLSF.CreationOptions> _memoryPool;
    private readonly RenderGraphResourceRegistry _resourceRegistry;

    private readonly List<RenderGraphPass> _passes;

    private readonly RenderGraphContext _context;

    private readonly RenderGraphCompiler _compiler;
    private readonly RenderGraphExecutor _executor;

    private readonly RenderGraphBlackboard _blackboard;
    private readonly RenderGraphBuilder _builder;
    private bool _disposed;

    public static IReadOnlyList<RenderGraph> ActiveGraphs => s_activeGraphs;

    public int Id { get; }
    public string Name { get; }
    public RenderGraphBlackboard Blackboard => _blackboard;

    public RenderGraph(IResourceDatabase resourceDatabase, IResourceAllocator resourceAllocator, IPipelineLibrary pipelineLibrary, ResourceManager resourceManager, ShaderLibrary shaderLibrary, string? name = null)
    {
        Id = Interlocked.Increment(ref s_nextId);
        Name = string.IsNullOrWhiteSpace(name) ? $"RenderGraph #{Id}" : name;

        _resourceDatabase = resourceDatabase;
        _resourceManager = resourceManager;

        _memoryPool = new MemoryPool<TLSF, TLSF.CreationOptions>(new TLSF.CreationOptions { alignment = 16, initialChunkSize = 1024 * 1024 * 16 });
        _resourceRegistry = new RenderGraphResourceRegistry(resourceDatabase, resourceAllocator, resourceManager);

        _passes = new List<RenderGraphPass>(32);

        _context = new RenderGraphContext(resourceManager, shaderLibrary, resourceAllocator, resourceDatabase, pipelineLibrary, _resourceRegistry);

        _compiler = new RenderGraphCompiler(resourceAllocator, _resourceRegistry);
        _executor = new RenderGraphExecutor(_resourceRegistry);

        _blackboard = new RenderGraphBlackboard();
        _builder = new RenderGraphBuilder(_resourceRegistry, _blackboard);

        RegisterActiveGraph(this);
        EngineProfiler.RegisterRenderGraph(Id, Name);
    }

    /// <summary>
    /// Begins recording for a new frame with optional active pipeline keywords.
    /// </summary>
    public void BeginRecord(KeywordMask128 activeKeywords = default)
    {
        _blackboard.Reset();
        _resourceRegistry.Reset();

        _context.Reset(activeKeywords);

        // Return passes to the pool and reset count
        for (var i = 0; i < _passes.Count; i++)
        {
            var pass = _passes[i];
            pass.Reset();
        }

        _passes.Clear();
    }

    /// <summary>
    /// Forces the compilation cache to be invalidated.
    /// </summary>
    public void InvalidateCache()
    {
        _compiler.InvalidateCache();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref readonly BufferDesc GetBufferDesc(Identifier<RGBuffer> buffer)
    {
        return ref _resourceRegistry.GetResource(buffer).bufferDesc;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref readonly RGTextureDesc GetTextureDesc(Identifier<RGTexture> texture)
    {
        return ref _resourceRegistry.GetResource(texture).rgTextureDesc;
    }

    /// <summary>
    /// Creates a transient buffer in the render graph.
    /// </summary>
    /// <remarks>
    /// Always prefer <see cref="IRenderGraphBuilder.CreateBuffer(Identifier{RGBuffer}, string?)"/>.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Identifier<RGBuffer> CreateBuffer(scoped in BufferDesc desc, string? name = null)
    {
        return _resourceRegistry.CreateBuffer(in desc, name);
    }

    /// <summary>
    /// Creates a transient texture in the render graph.
    /// </summary>
    /// <remarks>
    /// Always prefer <see cref="IRenderGraphBuilder.CreateTexture(Identifier{RGTexture}, string?)"/>.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Identifier<RGTexture> CreateTexture(scoped in RGTextureDesc desc, string? name = null)
    {
        return _resourceRegistry.CreateTexture(in desc, name);
    }

    /// <summary>
    /// Creates a transient buffer in the render graph.
    /// </summary>
    /// <remarks>
    /// Always prefer <see cref="IRenderGraphBuilder.CreateBuffer(Identifier{RGBuffer}, string?)"/>
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Identifier<RGBuffer> CreateBuffer(Identifier<RGBuffer> relativeTo, string? name = null)
    {
        var desc = _resourceRegistry.GetResource(relativeTo).bufferDesc;
        return _resourceRegistry.CreateBuffer(in desc, name);
    }

    /// <summary>
    /// Creates a transient texture in the render graph.
    /// </summary>
    /// <remarks>
    /// Always prefer <see cref="IRenderGraphBuilder.CreateTexture(Identifier{RGTexture}, string?)"/>
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Identifier<RGTexture> CreateTexture(Identifier<RGTexture> relativeTo, string? name = null)
    {
        var desc = _resourceRegistry.GetResource(relativeTo).rgTextureDesc;
        return _resourceRegistry.CreateTexture(in desc, name);
    }

    /// <summary>
    /// Imports an external texture into the render graph.
    /// </summary>
    /// <param name="texture">The external texture handle.</param>
    /// <returns>The identifier of the imported render graph texture. Invalid if import fails.</returns>
    public Identifier<RGTexture> ImportTexture(
        Handle<GPUTexture> texture, ResourceBarrierData? initialState = null, ResourceBarrierData? finalState = null,
        Color128 clearColor = default, float clearDepth = 1.0f, byte clearStencil = 0,
        bool clearAtFirstUse = false, bool discardAtLastUse = false, bool hasSideEffects = false)
    {
        var r = _resourceDatabase.GetResourceDescription(texture.AsResource());
        if (r.IsFailure)
        {
            Logger.Error("Failed to get resource description for texture handle: " + texture);
            return Identifier<RGTexture>.Invalid;
        }

        var desc = r.Value;
        var name = _resourceDatabase.GetResourceName(texture.AsResource());
        return _resourceRegistry.ImportTexture(
            in desc.TextureDescriptor, texture, name,
            clearColor, clearDepth, clearStencil,
            clearAtFirstUse, discardAtLastUse,
            initialState, finalState, hasSideEffects);
    }

    /// <summary>
    /// Imports an external buffer into the render graph.
    /// </summary>
    /// <param name="buffer">The external buffer handle.</param>
    /// <returns>The identifier of the imported render graph buffer. Invalid if import fails.</returns>
    public Identifier<RGBuffer> ImportBuffer(Handle<GPUBuffer> buffer, ResourceBarrierData? initialBarrierState = null, ResourceBarrierData? finalBarrierState = null, bool hasSideEffects = false)
    {
        var r = _resourceDatabase.GetResourceDescription(buffer.AsResource());
        if (r.IsFailure)
        {
            Logger.Error("Failed to get resource description for buffer handle: " + buffer);
            return Identifier<RGBuffer>.Invalid;
        }

        var desc = r.Value;
        var name = _resourceDatabase.GetResourceName(buffer.AsResource());
        return _resourceRegistry.ImportBuffer(in desc.BufferDescriptor, buffer, name, initialBarrierState, finalBarrierState, hasSideEffects);
    }

    /// <summary>
    /// Queues extraction of a transient texture to an external persistent texture handle upon frame execution.
    /// </summary>
    public void QueueTextureExtraction(Identifier<RGTexture> src, Handle<GPUTexture> dst, ResourceExtractionFlags flags = ResourceExtractionFlags.None)
    {
        ref var resource = ref _resourceRegistry.GetResource(src);
        resource.isExtracted = true;
        resource.hasSideEffects |= flags.HasFlag(ResourceExtractionFlags.HasSideEffects);
        resource.extractionTarget = dst.AsResource();
        resource.extractionFlags = flags;
    }

    /// <summary>
    /// Queues extraction of a transient buffer to an external persistent buffer handle upon frame execution.
    /// </summary>
    public void QueueBufferExtraction(Identifier<RGBuffer> src, Handle<GPUBuffer> dst, ResourceExtractionFlags flags = ResourceExtractionFlags.None)
    {
        ref var resource = ref _resourceRegistry.GetResource(src);
        resource.isExtracted = true;
        resource.hasSideEffects |= flags.HasFlag(ResourceExtractionFlags.HasSideEffects);
        resource.extractionTarget = dst.AsResource();
        resource.extractionFlags = flags;
    }

    /// <summary>
    /// Add a new raster render pass to the render graph.
    /// </summary>
    /// <remarks>
    /// This pass will be merged into native render pass when possible. Viewport and scissor will be set automatically based on the render target size.
    /// </remarks>
    /// <param name="name">The name of the render pass.</param>
    /// <returns>The builder to build the render pass,</returns>
    public IRasterRenderGraphBuilder AddRasterRenderPass<TPassData>(string name)
        where TPassData : struct
    {
        var renderPass = RenderGraphObjectPool.Rent<RasterRenderGraphPass<TPassData>>();
        renderPass.Init(_passes.Count, name, RenderPassType.Raster);

        _passes.Add(renderPass);
        _builder.Reset(renderPass);

        return _builder;
    }

    /// <summary>
    /// Add a new compute render pass to the render graph.
    /// </summary>
    /// <param name="name">The name of the render pass.</param>
    /// <param name="passData">The data that will be used during rendering.</param>
    /// <returns>The builder to build the render pass,</returns>
    public IComputeRenderGraphBuilder AddComputeRenderPass<TPassData>(string name)
        where TPassData : struct
    {
        var renderPass = RenderGraphObjectPool.Rent<ComputeRenderGraphPass<TPassData>>();
        renderPass.Init(_passes.Count, name, RenderPassType.Compute);

        _passes.Add(renderPass);
        _builder.Reset(renderPass);

        return _builder;
    }

    /// <summary>
    /// Add a new unsafe render pass to the render graph.
    /// </summary>
    /// <param name="name">The name of the render pass.</param>
    /// <param name="passData">The data that will be used during rendering.</param>
    /// <returns>The builder to build the render pass,</returns>
    public IUnsafeRenderGraphBuilder AddUnsafeRenderPass<TPassData>(string name)
        where TPassData : struct
    {
        var renderPass = RenderGraphObjectPool.Rent<UnsafeRenderGraphPass<TPassData>>();
        renderPass.Init(_passes.Count, name, RenderPassType.Unsafe);

        _passes.Add(renderPass);
        _builder.Reset(renderPass);

        return _builder;
    }

    /// <summary>
    /// Compiles the render graph for the specified viewport and render graph flags.
    /// </summary>
    /// <param name="viewport">The viewport state used to resolve resource dimensions and compile the graph.</param>
    /// <param name="flags">The flags controlling render graph compilation.</param>
    /// <returns>A result containing a compiled graph token on success, or an error on failure.</returns>
    public Result<CompiledGraphToken, Error> Compile(in ViewportState viewport, RGFlags flags = RGFlags.Default)
    {
        _resourceRegistry.ResolveTextureSizes(in viewport);

        Result<CompiledGraph, Error> result;
        using (EngineProfiler.Scope("RenderGraph.Compile"))
        {
            var graphHash = RenderGraphHasher.ComputeGraphHash(_passes, _resourceRegistry, flags);
            result = _compiler.Compile(in viewport, graphHash, _passes, flags, _memoryPool.AllocationHandle);
        }

        if (result.IsFailure)
        {
            return result.Error;
        }

        return new CompiledGraphToken
        {
            _compiledGraph = result.Value,
            _viewport = viewport,
        };
    }

    /// <summary>
    /// Executes the compiled render graph.
    /// </summary>
    /// <param name="executionContext">The render graph execution context.</param>
    /// <param name="compiledGraphToken">The compiled graph to execute.</param>
    /// <param name="flags">Flags that control execution behavior.</param>
    /// <returns>A result containing the execution details and submissions, or an execution error.</returns>
    public Result<RGExecution, Error> Execute(in RenderGraphExecutionContext executionContext, in CompiledGraphToken compiledGraphToken, RGFlags flags = RGFlags.Default)
    {
        ref readonly var graph = ref compiledGraphToken._compiledGraph;
        _context.ScreenSize = new(compiledGraphToken._viewport.Size.x, compiledGraphToken._viewport.Size.y, 1.0f / compiledGraphToken._viewport.Size.x, 1.0f / compiledGraphToken._viewport.Size.y);
        _context.RelativeScale = new(graph.scale, 0.0f, 0.0f);

        Error error;
        SubmissionHandle graphicsSubmission;
        SubmissionHandle computeSubmission;
        using (EngineProfiler.Scope("RenderGraph.Execute"))
        {
            error = _executor.Execute(executionContext, _context, graph, flags, out graphicsSubmission, out computeSubmission);
        }

        if (error.IsFailure)
        {
            for (var i = 0; i < _resourceRegistry.ResourceCount; i++)
            {
                ref var res = ref _resourceRegistry.GetResourceByIndex(i);
                if (!res.isImported && !res.isExtracted && res.type == RGResourceType.Buffer && res.bufferDesc.HeapType == HeapType.Upload && res.backingResource.IsValid)
                {
                    _resourceManager.ReleasePooledResource(res.backingResource);
                }
            }

            return error;
        }

        for (var i = 0; i < _resourceRegistry.ResourceCount; i++)
        {
            ref var res = ref _resourceRegistry.GetResourceByIndex(i);
            if (!res.isImported && !res.isExtracted && res.type == RGResourceType.Buffer && res.bufferDesc.HeapType == HeapType.Upload && res.backingResource.IsValid)
            {
                _resourceManager.ReleasePooledResourceDeferred(res.backingResource);
                continue;
            }

            if (!res.isExtracted || res.extractionTarget.IsInvalid)
            {
                continue;
            }

            var dst = res.extractionTarget;
            var src = res.backingResource;
            if (src == dst)
            {
                continue;
            }

            // Immediate record + viewGroup swap: no live GPU descriptors are overwritten, so in-flight
            // passes keep reading their baked bindless indices while dst immediately points to this
            // frame's extracted resource for the next CPU frame.
            var dstWasAllocated = _resourceDatabase.IsAllocated(dst);
            _resourceDatabase.Swap(dst, src, preserveBindlessIndex: false);

            if (res.extractionFlags.HasFlag(ResourceExtractionFlags.ReleaseAfterExtract) || !dstWasAllocated)
            {
                _resourceDatabase.ReleaseResource(src);
            }
            else
            {
                _resourceManager.ReleasePooledResourceDeferred(src);
            }
        }

        var profilerCapture = EngineProfiler.TryConsumeRenderGraphCapture(Id);
        var dump = flags.HasFlag(RGFlags.GenerateDump) || profilerCapture
            ? RenderGraphDump.Create(_resourceRegistry, _passes, in graph, compiledGraphToken._viewport)
            : null;

        if (profilerCapture && dump != null)
        {
            EngineProfiler.SubmitRenderGraphSnapshot(dump.ToSnapshot(Id, Name, EngineProfiler.ActiveLogicalFrameIndex));
        }

        return new RGExecution
        {
            Dump = dump,
            GraphicsSubmission = graphicsSubmission,
            ComputeSubmission = computeSubmission
        };
    }

    /// <summary>
    /// Compiles the render graph and executes all compiled passes.
    /// </summary>
    public Result<RGExecution, Error> CompileAndExecute(in RenderGraphExecutionContext executionContext, ViewportState viewport, RGFlags flags = RGFlags.Default)
    {
        var compileResult = Compile(in viewport, flags);
        if (compileResult.IsFailure)
        {
            return compileResult.Error;
        }

        return Execute(in executionContext, compileResult.Value, flags);
    }

    public void SetFrameBuffer(Handle<GPUBuffer> frameBuffer)
    {
        _context.SetFrameData(frameBuffer);
    }

    public void SetViewBuffer(Handle<GPUBuffer> viewBuffer)
    {
        _context.SetViewData(viewBuffer);
    }

    private static void RegisterActiveGraph(RenderGraph graph)
    {
        lock (s_registryLock)
        {
            var next = new RenderGraph[s_activeGraphs.Length + 1];
            Array.Copy(s_activeGraphs, next, s_activeGraphs.Length);
            next[^1] = graph;
            s_activeGraphs = next;
        }
    }

    private static void UnregisterActiveGraph(RenderGraph graph)
    {
        lock (s_registryLock)
        {
            var idx = Array.IndexOf(s_activeGraphs, graph);
            if (idx < 0)
            {
                return;
            }

            if (s_activeGraphs.Length == 1)
            {
                s_activeGraphs = Array.Empty<RenderGraph>();
                return;
            }

            var next = new RenderGraph[s_activeGraphs.Length - 1];
            if (idx > 0)
            {
                Array.Copy(s_activeGraphs, 0, next, 0, idx);
            }
            if (idx < s_activeGraphs.Length - 1)
            {
                Array.Copy(s_activeGraphs, idx + 1, next, idx, s_activeGraphs.Length - idx - 1);
            }
            s_activeGraphs = next;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        UnregisterActiveGraph(this);
        EngineProfiler.UnregisterRenderGraph(Id);

        _executor.Dispose();
        _compiler.Dispose();
        _context.Dispose();
        _resourceRegistry.Dispose();

        for (var i = 0; i < _passes.Count; i++)
        {
            var pass = _passes[i];
            pass.Reset();
        }

        _memoryPool.Dispose();
    }
}
