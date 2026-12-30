using Ghost.Core;
using Ghost.Core.Utilities;
using Ghost.Graphics.FrameScheduling;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;

namespace Ghost.Graphics.RenderGraphModule;

internal sealed class RenderGraphExecutor : IDisposable
{
    private const int INITIAL_COMMAND_BUFFER_CAPACITY = 8;

    private readonly RenderGraphResourceRegistry _resources;
    private ICommandBuffer?[] _commandBuffers;
    private UnsafeArray<SubmissionHandle> _submissionHandles;
    private UnsafeArray<CommandQueueType> _commandBufferQueueTypes;
    private UnsafeArray<int> _dependencyOffsets;
    private UnsafeArray<int> _dependencyCounts;
    private UnsafeArray<int> _producerCommandBufferIds;
    private int _commandBufferCount;
    private int _producerCommandBufferIdCount;
    private SubmissionHandle _previousGraphicsSubmission;
    private SubmissionHandle _previousComputeSubmission;

    public RenderGraphExecutor(RenderGraphResourceRegistry resources)
    {
        _resources = resources;
        _commandBuffers = new ICommandBuffer?[INITIAL_COMMAND_BUFFER_CAPACITY];
        _submissionHandles = new UnsafeArray<SubmissionHandle>(INITIAL_COMMAND_BUFFER_CAPACITY, AllocationHandle.Persistent, AllocationOption.Clear);
        _commandBufferQueueTypes = new UnsafeArray<CommandQueueType>(INITIAL_COMMAND_BUFFER_CAPACITY, AllocationHandle.Persistent, AllocationOption.Clear);
        _dependencyOffsets = new UnsafeArray<int>(INITIAL_COMMAND_BUFFER_CAPACITY, AllocationHandle.Persistent, AllocationOption.Clear);
        _dependencyCounts = new UnsafeArray<int>(INITIAL_COMMAND_BUFFER_CAPACITY, AllocationHandle.Persistent, AllocationOption.Clear);
        _producerCommandBufferIds = new UnsafeArray<int>(INITIAL_COMMAND_BUFFER_CAPACITY, AllocationHandle.Persistent, AllocationOption.Clear);
    }

    private void SetViewport(RenderGraphContext context, ReadOnlySpan<RenderTargetInfo> color, DepthStencilInfo depthStencil)
    {
        // The compiler should reject invalid render-target configurations.
        // Retain a debug assertion here to protect the executor invariant.
        Logger.DebugAssert(color.Length > 0 || depthStencil.texture.IsValid);

        ViewportDesc viewportDesc = default;
        RectDesc scissorDesc = default;

        if (depthStencil.texture.IsValid)
        {
            viewportDesc = new ViewportDesc
            {
                X = 0,
                Y = 0,
                Width = _resources.GetResource(depthStencil.texture).resolvedWidth,
                Height = _resources.GetResource(depthStencil.texture).resolvedHeight,
                MinDepth = 0,
                MaxDepth = 1
            };

            scissorDesc = new RectDesc
            {
                Left = 0,
                Top = 0,
                Right = (uint)viewportDesc.Width,
                Bottom = (uint)viewportDesc.Height
            };
        }
        else if (color[0].texture.IsValid)
        {
            viewportDesc = new ViewportDesc
            {
                X = 0,
                Y = 0,
                Width = _resources.GetResource(color[0].texture).resolvedWidth,
                Height = _resources.GetResource(color[0].texture).resolvedHeight,
                MinDepth = 0,
                MaxDepth = 1
            };

            scissorDesc = new RectDesc
            {
                Left = 0,
                Top = 0,
                Right = (uint)viewportDesc.Width,
                Bottom = (uint)viewportDesc.Height
            };
        }

        context.SetViewport(viewportDesc);
        context.SetScissorRect(scissorDesc);
    }

    public unsafe Error Execute(in RenderGraphExecutionContext executionContext, RenderGraphContext context, scoped in CompiledGraph graph, RGFlags flags,
        out SubmissionHandle graphicsSubmission, out SubmissionHandle computeSubmission)
    {
        Logger.DebugAssert(_commandBufferCount == 0, "Render-graph execution scratch was not cleared after the previous execution.");
        graphicsSubmission = default;
        computeSubmission = default;

        ICommandBuffer? activeCommandBuffer = null;
        var insideNativePass = false;
        var gpuProfiler = executionContext.GpuProfiler;
        var cmdBufferStartSlot = gpuProfiler?.CurrentSlot ?? 0u;

        try
        {
            context.BeginPropertyFrame(executionContext.FrameSlotIndex, executionContext.FrameSlotCount, executionContext.FrameNumber);
            activeCommandBuffer = AcquireCommandBuffer(executionContext, CommandQueueType.Graphics, ReadOnlySpan<int>.Empty, flags);
            var activeQueueType = _commandBufferQueueTypes[_commandBufferCount - 1];
            context.BeginNewFrame(activeCommandBuffer);

            if (!graph.cacheHit && graph.reusedResourceHeap && _previousGraphicsSubmission.IsValid)
            {
                // Placed textures are deactivated via per-texture closing barriers; this flushes any remaining buffer writes on the reused heap.
                const BarrierAccess bufferWrites = BarrierAccess.UnorderedAccess
                    | BarrierAccess.CopyDest
                    | BarrierAccess.RaytracingAccelerationStructureWrite;
                activeCommandBuffer.Barrier(BarrierDesc.Global(BarrierSync.All, BarrierSync.All, bufferWrites, BarrierAccess.NoAccess));
            }

            var pPassRTDescs = stackalloc PassRenderTargetDesc[8];
            var pRtFormats = stackalloc TextureFormat[8];
            var reader = new SpanReader(graph.commandStream);

            while (reader.RemainingBytes > 0)
            {
                var op = reader.Read<RGExecutionOpType>();

                switch (op)
                {
                    case RGExecutionOpType.IssueBarriers:
                    {
                        var barrierCount = reader.Read<int>();
                        ExecuteBarrierBatch(activeCommandBuffer, barrierCount, ref reader, flags);
                        break;
                    }

                    case RGExecutionOpType.BeginNativePass:
                    {
                        var nativePassIdx = reader.Read<int>();
                        var nativePass = graph.nativePasses[nativePassIdx];

                        SetViewport(context, nativePass.colorAttachments, nativePass.depthAttachment);

                        for (var i = 0; i < nativePass.colorAttachmentCount; i++)
                        {
                            var attachment = nativePass.colorAttachments[i];
                            pPassRTDescs[i] = new PassRenderTargetDesc
                            {
                                Texture = _resources.GetResource(attachment.texture).backingResource.AsTexture(),
                                ClearColor = attachment.clearColor,
                                LoadOp = attachment.loadOp,
                                StoreOp = attachment.storeOp
                            };
                        }

                        var depthFormat = nativePass.hasDepthAttachment
                            ? _resources.GetResource(nativePass.depthAttachment.texture).rgTextureDesc.format
                            : TextureFormat.Unknown;
                        var isReadOnlyDepth = nativePass.hasDepthAttachment && (nativePass.depthAttachment.access & AccessFlags.Write) == 0;

                        var depthDesc = new PassDepthStencilDesc
                        {
                            Texture = nativePass.hasDepthAttachment
                                ? _resources.GetResource(nativePass.depthAttachment.texture).backingResource.AsTexture()
                                : Handle<GPUTexture>.Invalid,
                            ClearDepth = nativePass.depthAttachment.clearDepth,
                            ClearStencil = nativePass.depthAttachment.clearStencil,
                            DepthLoadOp = nativePass.hasDepthAttachment
                                ? nativePass.depthAttachment.loadOp
                                : AttachmentLoadOp.NoAccess,
                            DepthStoreOp = nativePass.hasDepthAttachment
                                ? nativePass.depthAttachment.storeOp
                                : AttachmentStoreOp.NoAccess,
                            StencilLoadOp = nativePass.hasDepthAttachment
                                ? nativePass.depthAttachment.stencilLoadOp
                                : AttachmentLoadOp.NoAccess,
                            StencilStoreOp = nativePass.hasDepthAttachment
                                ? nativePass.depthAttachment.stencilStoreOp
                                : AttachmentStoreOp.NoAccess,
                            HasStencil = depthFormat.IsStencilFormat(),
                            IsReadOnlyDepth = isReadOnlyDepth,
                            IsReadOnlyStencil = isReadOnlyDepth && depthFormat.IsStencilFormat(),
                        };

                        activeCommandBuffer.BeginRenderPass(new Span<PassRenderTargetDesc>(pPassRTDescs, nativePass.colorAttachmentCount), in depthDesc, nativePass.allowUAVWrites);
                        insideNativePass = true;

                        for (var i = 0; i < nativePass.colorAttachmentCount; i++)
                        {
                            var attachment = nativePass.colorAttachments[i];
                            var resource = _resources.GetResource(attachment.texture);
                            pRtFormats[i] = resource.rgTextureDesc.format;
                        }

                        context.SetRenderTargetFormats(new ReadOnlySpan<TextureFormat>(pRtFormats, nativePass.colorAttachmentCount), depthFormat);
                        break;
                    }

                    case RGExecutionOpType.ExecutePass:
                    {
                        var passIdx = reader.Read<int>();
                        var pass = graph.passes[passIdx];
                        var passName = string.IsNullOrEmpty(pass.name) ? "RenderGraphPass" : pass.name;
                        var gpuBeginSlot = 0u;
                        var hasGpuTimestamp = gpuProfiler != null && gpuProfiler.TryBeginPass(activeCommandBuffer, out gpuBeginSlot);
                        using (EngineProfiler.Scope(passName))
                        {
                            pass.Execute(context);
                        }
                        if (hasGpuTimestamp)
                        {
                            gpuProfiler!.EndPass(activeCommandBuffer, passName, activeQueueType, gpuBeginSlot);
                        }
                        break;
                    }

                    case RGExecutionOpType.EndNativePass:
                    {
                        activeCommandBuffer.EndRenderPass();
                        insideNativePass = false;
                        break;
                    }

                    case RGExecutionOpType.CommandBufferSyncPoint:
                    {
                        var marker = RGCommandStream.ReadSyncMarker(ref reader);
                        if (insideNativePass)
                        {
                            throw new InvalidOperationException("A command-buffer sync point cannot occur inside a native render pass.");
                        }

                        gpuProfiler?.ResolveRange(activeCommandBuffer, cmdBufferStartSlot);

                        var error = EndCommandBuffer(activeCommandBuffer);
                        if (error != Error.None)
                        {
                            ReturnAcquiredCommandBuffers(executionContext.FrameScheduler);
                            return error;
                        }

                        cmdBufferStartSlot = gpuProfiler?.CurrentSlot ?? 0u;
                        activeCommandBuffer = AcquireCommandBuffer(
                            executionContext,
                            marker.nextCommandBufferType,
                            marker.producerCommandBufferIds,
                            flags);
                        activeQueueType = _commandBufferQueueTypes[_commandBufferCount - 1];
                        context.BeginNewFrame(activeCommandBuffer);
                        break;
                    }

                    default:
                        throw new NotSupportedException($"Unsupported RGExecutionOpType: {op}");
                }
            }

            if (activeCommandBuffer.Type == CommandBufferType.Graphics && executionContext.OnFinalGraphicsCommandBuffer != null)
            {
                executionContext.OnFinalGraphicsCommandBuffer(activeCommandBuffer);
            }

            gpuProfiler?.ResolveRange(activeCommandBuffer, cmdBufferStartSlot);

            var finalError = EndCommandBuffer(activeCommandBuffer);
            if (finalError != Error.None)
            {
                ReturnAcquiredCommandBuffers(executionContext.FrameScheduler);
                return finalError;
            }
        }
        catch (Exception ex)
        {
            gpuProfiler?.CancelFrame();
            RollbackRecording(executionContext.FrameScheduler, insideNativePass);
            Logger.Error(ex);
            return Error.InternalError;
        }
        finally
        {
            context.EndFrame();
        }

        ICommandBuffer? propertyUploadCmd = null;
        if (context.HasPendingPropertyUploads)
        {
            propertyUploadCmd = executionContext.FrameScheduler.GetPooledCommandBuffer(CommandBufferType.Graphics);
            propertyUploadCmd.Begin(executionContext.GraphicsCommandAllocator);
            context.RecordPropertyUploads(propertyUploadCmd);
            var uploadEndError = EndCommandBuffer(propertyUploadCmd);
            if (uploadEndError != Error.None)
            {
                executionContext.FrameScheduler.ReturnPooledCommandBuffer(propertyUploadCmd);
                ReturnAcquiredCommandBuffers(executionContext.FrameScheduler);
                return uploadEndError;
            }
        }

        return SubmitCommandBuffers(executionContext, propertyUploadCmd, out graphicsSubmission, out computeSubmission);
    }

    private ICommandBuffer AcquireCommandBuffer(in RenderGraphExecutionContext executionContext, CommandQueueType requestedQueueType, ReadOnlySpan<int> producerCommandBufferIds, RGFlags flags)
    {
        if (requestedQueueType is not CommandQueueType.Graphics and not CommandQueueType.Compute)
        {
            throw new InvalidOperationException($"RenderGraph execution does not support {requestedQueueType} command-buffer segments.");
        }

        ValidateProducerCommandBufferIds(producerCommandBufferIds, _commandBufferCount);
        EnsureScratchCapacity(_commandBufferCount + 1);
        EnsureProducerIdCapacity(_producerCommandBufferIdCount + producerCommandBufferIds.Length);

        var queueType = flags.HasFlag(RGFlags.ForceGraphics)
            ? CommandQueueType.Graphics
            : requestedQueueType;
        var commandBufferType = queueType == CommandQueueType.Graphics
            ? CommandBufferType.Graphics
            : CommandBufferType.Compute;
        var commandAllocator = queueType == CommandQueueType.Graphics
            ? executionContext.GraphicsCommandAllocator
            : executionContext.ComputeCommandAllocator;

        var commandBuffer = executionContext.FrameScheduler.GetPooledCommandBuffer(commandBufferType);
        var commandBufferIndex = _commandBufferCount++;

        _commandBuffers[commandBufferIndex] = commandBuffer;
        _commandBufferQueueTypes[commandBufferIndex] = queueType;
        _dependencyOffsets[commandBufferIndex] = _producerCommandBufferIdCount;
        _dependencyCounts[commandBufferIndex] = producerCommandBufferIds.Length;

        producerCommandBufferIds.CopyTo(_producerCommandBufferIds.AsSpan(_producerCommandBufferIdCount));
        _producerCommandBufferIdCount += producerCommandBufferIds.Length;

        if (commandBuffer.Type != commandBufferType)
        {
            throw new InvalidOperationException($"The {commandBufferType} command-buffer pool returned a {commandBuffer.Type} command buffer.");
        }

        commandBuffer.Begin(commandAllocator);
        return commandBuffer;
    }

    private static void ValidateProducerCommandBufferIds(ReadOnlySpan<int> producerCommandBufferIds, int nextCommandBufferId)
    {
        for (var i = 0; i < producerCommandBufferIds.Length; i++)
        {
            var producerId = producerCommandBufferIds[i];
            if ((uint)producerId >= (uint)nextCommandBufferId)
            {
                throw new InvalidOperationException($"Producer command-buffer ID {producerId} must precede command buffer {nextCommandBufferId}.");
            }

            for (var previous = 0; previous < i; previous++)
            {
                if (producerCommandBufferIds[previous] == producerId)
                {
                    throw new InvalidOperationException($"Producer command-buffer ID {producerId} is duplicated for command buffer {nextCommandBufferId}.");
                }
            }
        }
    }

    private static Error EndCommandBuffer(ICommandBuffer commandBuffer)
    {
        var result = commandBuffer.End();
        if (result.IsSuccess)
        {
            return Error.None;
        }

        Logger.Error("Failed to end a render-graph command buffer: " + result.Message);
        return Error.InternalError;
    }

    private Error SubmitCommandBuffers(in RenderGraphExecutionContext executionContext, ICommandBuffer? propertyUploadCmd, out SubmissionHandle graphicsSubmission, out SubmissionHandle computeSubmission)
    {
        graphicsSubmission = default;
        computeSubmission = default;
        SubmissionTransaction transaction = default;
        var scheduler = executionContext.FrameScheduler;
        var hasPrevGraphics = _previousGraphicsSubmission.IsValid && _previousGraphicsSubmission.SchedulerId == scheduler.SchedulerId;
        var hasPrevCompute = _previousComputeSubmission.IsValid && _previousComputeSubmission.SchedulerId == scheduler.SchedulerId;
        var extraCrossFrameDeps = (hasPrevGraphics ? 1 : 0) + (hasPrevCompute ? 1 : 0);
        var hasUploadCmd = propertyUploadCmd != null;

        try
        {
            transaction = scheduler.BeginSubmissionTransaction(_commandBufferCount + (hasUploadCmd ? 1 : 0), _producerCommandBufferIdCount + extraCrossFrameDeps + (hasUploadCmd ? 1 : 0));
            var linkedPrevGraphicsToCompute = false;
            var linkedPrevComputeToGraphics = false;
            SubmissionHandle uploadSubmission = default;

            if (propertyUploadCmd != null)
            {
                uploadSubmission = scheduler.Submit(propertyUploadCmd);
                propertyUploadCmd = null;
                graphicsSubmission = uploadSubmission;
            }

            var linkedUploadToCompute = false;

            for (var i = 0; i < _commandBufferCount; i++)
            {
                var commandBuffer = _commandBuffers[i]!;
                var submission = scheduler.Submit(commandBuffer);

                // Scheduler ownership transfers when Submit returns.
                _commandBuffers[i] = null;
                _submissionHandles[i] = submission;

                if (!submission.IsValid || submission.QueueType != _commandBufferQueueTypes[i])
                {
                    throw new InvalidOperationException("The frame scheduler returned an invalid submission handle.");
                }

                if (_commandBufferQueueTypes[i] == CommandQueueType.Compute && uploadSubmission.IsValid && !linkedUploadToCompute)
                {
                    scheduler.AddDependency(uploadSubmission, submission);
                    linkedUploadToCompute = true;
                }

                // Wait on the previous frame's opposing queue before touching the shared transient heap or cross-queue resources.
                if (_commandBufferQueueTypes[i] == CommandQueueType.Compute && hasPrevGraphics && !linkedPrevGraphicsToCompute)
                {
                    scheduler.AddDependency(_previousGraphicsSubmission, submission);
                    linkedPrevGraphicsToCompute = true;
                }
                else if (_commandBufferQueueTypes[i] == CommandQueueType.Graphics && hasPrevCompute && !linkedPrevComputeToGraphics)
                {
                    scheduler.AddDependency(_previousComputeSubmission, submission);
                    linkedPrevComputeToGraphics = true;
                }

                var dependencyOffset = _dependencyOffsets[i];
                var dependencyCount = _dependencyCounts[i];
                for (var dependencyIndex = 0; dependencyIndex < dependencyCount; dependencyIndex++)
                {
                    var producerId = _producerCommandBufferIds[dependencyOffset + dependencyIndex];
                    if (_commandBufferQueueTypes[producerId] == _commandBufferQueueTypes[i])
                    {
                        continue;
                    }

                    scheduler.AddDependency(_submissionHandles[producerId], submission);
                }

                if (submission.QueueType == CommandQueueType.Graphics)
                {
                    graphicsSubmission = submission;
                }
                else if (submission.QueueType == CommandQueueType.Compute)
                {
                    computeSubmission = submission;
                }
            }

            scheduler.CommitSubmissionTransaction(transaction);
            transaction = default;

            if (graphicsSubmission.IsValid)
            {
                _previousGraphicsSubmission = graphicsSubmission;
                if (!computeSubmission.IsValid)
                {
                    _previousComputeSubmission = default;
                }
            }

            if (computeSubmission.IsValid)
            {
                _previousComputeSubmission = computeSubmission;
                if (!graphicsSubmission.IsValid)
                {
                    _previousGraphicsSubmission = default;
                }
            }

            ClearExecutionScratch();
            return Error.None;
        }
        catch (Exception ex)
        {
            if (transaction.IsValid)
            {
                try
                {
                    scheduler.RollbackSubmissionTransaction(transaction);
                }
                catch (Exception rollbackException)
                {
                    Logger.Error(rollbackException);
                }
            }

            if (propertyUploadCmd != null)
            {
                scheduler.ReturnPooledCommandBuffer(propertyUploadCmd);
                propertyUploadCmd = null;
            }

            ReturnAcquiredCommandBuffers(scheduler);
            graphicsSubmission = default;
            computeSubmission = default;
            Logger.Error(ex);
            return Error.InternalError;
        }
    }

    private void RollbackRecording(FrameScheduler frameScheduler, bool insideNativePass)
    {
        var activeCommandBuffer = _commandBufferCount > 0
            ? _commandBuffers[_commandBufferCount - 1]
            : null;

        if (activeCommandBuffer != null && activeCommandBuffer.State.IsRecording)
        {
            if (insideNativePass)
            {
                try
                {
                    activeCommandBuffer.EndRenderPass();
                }
                catch (Exception ex)
                {
                    Logger.Error(ex);
                }
            }

            try
            {
                _ = activeCommandBuffer.End();
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
            }
        }

        ReturnAcquiredCommandBuffers(frameScheduler);
    }

    private void ReturnAcquiredCommandBuffers(FrameScheduler frameScheduler)
    {
        for (var i = 0; i < _commandBufferCount; i++)
        {
            var commandBuffer = _commandBuffers[i];
            if (commandBuffer == null)
            {
                continue;
            }

            try
            {
                frameScheduler.ReturnPooledCommandBuffer(commandBuffer);
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
            }
            finally
            {
                _commandBuffers[i] = null;
            }
        }

        ClearExecutionScratch();
    }

    private void EnsureScratchCapacity(int requiredCapacity)
    {
        if (requiredCapacity <= _commandBuffers.Length)
        {
            return;
        }

        var newCapacity = Math.Max(requiredCapacity, _commandBuffers.Length * 2);

        Array.Resize(ref _commandBuffers, newCapacity);

        _submissionHandles.Resize(newCapacity);
        _commandBufferQueueTypes.Resize(newCapacity);
        _dependencyOffsets.Resize(newCapacity);
        _dependencyCounts.Resize(newCapacity);
    }

    private void EnsureProducerIdCapacity(int requiredCapacity)
    {
        if (requiredCapacity <= _producerCommandBufferIds.Length)
        {
            return;
        }

        var newCapacity = Math.Max(requiredCapacity, _producerCommandBufferIds.Length * 2);
        _producerCommandBufferIds.Resize(newCapacity);
    }

    private void ClearExecutionScratch()
    {
        Array.Clear(_commandBuffers, 0, _commandBufferCount);

        _submissionHandles.Clear();
        _commandBufferQueueTypes.Clear();
        _dependencyOffsets.Clear();
        _dependencyCounts.Clear();
        _producerCommandBufferIds.Clear();

        _commandBufferCount = 0;
        _producerCommandBufferIdCount = 0;
    }

    private void ExecuteBarrierBatch(ICommandBuffer cmd, int barrierCount, ref SpanReader reader, RGFlags flags)
    {
        if (barrierCount <= 0)
        {
            return;
        }

        var forceGraphics = flags.HasFlag(RGFlags.ForceGraphics);
        using var scope = AllocationManager.CreateStackScope();
        using var barriers = new UnsafeArray<BarrierDesc>(barrierCount, scope.AllocationHandle);
        var batchCount = 0;

        for (var i = 0; i < barrierCount; i++)
        {
            var compiledBarrier = reader.Read<CompiledBarrier>();
            if (compiledBarrier.flags.HasFlag(BarrierFlags.QueueRelease))
            {
                if (forceGraphics)
                {
                    continue;
                }

                var resourceHandle = _resources.GetResource(compiledBarrier.resource).backingResource;
                var source = compiledBarrier.sourceState;
                var handoff = compiledBarrier.handoffState;
                var force = compiledBarrier.flags.HasFlag(BarrierFlags.Force);

                BarrierDesc releaseDesc;
                if (compiledBarrier.resourceType == RGResourceType.Texture)
                {
                    releaseDesc = BarrierDesc.Texture(
                        resourceHandle.AsTexture(),
                        source,
                        new ResourceBarrierData(handoff.layout, BarrierAccess.NoAccess, BarrierSync.None),
                        handoff: BarrierHandoffType.Release,
                        force: force);
                }
                else
                {
                    releaseDesc = BarrierDesc.Buffer(
                        resourceHandle.AsBuffer(),
                        source,
                        new ResourceBarrierData(BarrierLayout.Undefined, BarrierAccess.NoAccess, BarrierSync.None),
                        handoff: BarrierHandoffType.Release,
                        force: force);
                }

                barriers[batchCount++] = releaseDesc;
                continue;
            }

            if (compiledBarrier.flags.HasFlag(BarrierFlags.QueueAcquire) && !forceGraphics)
            {
                var resourceHandle = _resources.GetResource(compiledBarrier.resource).backingResource;
                var handoff = compiledBarrier.handoffState;
                var target = compiledBarrier.targetState;
                var force = compiledBarrier.flags.HasFlag(BarrierFlags.Force);

                BarrierDesc acquireDesc;
                if (compiledBarrier.resourceType == RGResourceType.Texture)
                {
                    acquireDesc = BarrierDesc.Texture(
                        resourceHandle.AsTexture(),
                        new ResourceBarrierData(handoff.layout, BarrierAccess.NoAccess, BarrierSync.None),
                        target,
                        handoff: BarrierHandoffType.Acquire,
                        discard: compiledBarrier.flags.HasFlag(BarrierFlags.Discard),
                        force: force);
                }
                else
                {
                    acquireDesc = BarrierDesc.Buffer(
                        resourceHandle.AsBuffer(),
                        new ResourceBarrierData(BarrierLayout.Undefined, BarrierAccess.NoAccess, BarrierSync.None),
                        target,
                        handoff: BarrierHandoffType.Acquire,
                        force: force);
                }

                barriers[batchCount++] = acquireDesc;
                continue;
            }

            var resHandle = _resources.GetResource(compiledBarrier.resource).backingResource;
            var trgt = compiledBarrier.targetState;
            var frc = compiledBarrier.flags.HasFlag(BarrierFlags.Force);

            BarrierDesc desc;
            if (compiledBarrier.resourceType == RGResourceType.Texture)
            {
                desc = BarrierDesc.Texture(
                    resHandle.AsTexture(),
                    compiledBarrier.sourceState,
                    trgt,
                    discard: compiledBarrier.flags.HasFlag(BarrierFlags.Discard),
                    force: frc);
            }
            else
            {
                desc = BarrierDesc.Buffer(
                    resHandle.AsBuffer(),
                    compiledBarrier.sourceState,
                    trgt,
                    force: frc);
            }

            barriers[batchCount++] = desc;

            if (compiledBarrier.flags.HasFlag(BarrierFlags.AliasingFlush))
            {
                // Flush predecessor writes in an earlier Barrier() call before successor DISCARD.
                cmd.Barrier(barriers.AsSpan().Slice(0, batchCount));
                batchCount = 0;
            }
        }

        if (batchCount > 0)
        {
            cmd.Barrier(barriers.AsSpan().Slice(0, batchCount));
        }
    }

    public void Dispose()
    {
        _submissionHandles.Dispose();
        _commandBufferQueueTypes.Dispose();
        _dependencyOffsets.Dispose();
        _dependencyCounts.Dispose();
        _producerCommandBufferIds.Dispose();
    }
}
