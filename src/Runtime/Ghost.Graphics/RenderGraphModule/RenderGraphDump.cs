using Ghost.Core;
using Ghost.Core.Profiling;
using Ghost.Core.Utilities;
using Ghost.Graphics.RHI;

namespace Ghost.Graphics.RenderGraphModule;

/// <summary>
/// Diagnostic description of one structural command-buffer boundary adjacent to a pass.
/// </summary>
public readonly record struct PassSyncBoundaryDumpInfo
{
    /// <summary>Type of the command buffer that ends at the boundary.</summary>
    public CommandQueueType SourceType
    {
        get; init;
    }

    /// <summary>Type of the command buffer that begins at the boundary.</summary>
    public CommandQueueType DestinationType
    {
        get; init;
    }

    /// <summary>Relative producer command-buffer IDs required by the destination.</summary>
    public int[] ProducerCommandBufferIds
    {
        get; init;
    }

    /// <summary>Command-buffer types corresponding to <see cref="ProducerCommandBufferIds"/>.</summary>
    public CommandQueueType[] ProducerTypes
    {
        get; init;
    }
}

public readonly record struct HeapBlockDumpInfo
{
    public ulong Offset
    {
        get; init;
    }

    public ulong Size
    {
        get; init;
    }

    public bool IsFree
    {
        get; init;
    }

    // Resources occupying this memory block
    public List<int> AliasedLogicalResources
    {
        get; init;
    }
}

public readonly record struct PassDumpInfo
{
    public int Index
    {
        get; init;
    }

    public string Name
    {
        get; init;
    }

    public RenderPassType Type
    {
        get; init;
    }

    public bool IsCulled
    {
        get; init;
    }

    public bool AsyncCompute
    {
        get; init;
    }

    public bool AsyncRequested
    {
        get; init;
    }

    public bool AllowAsyncComputeOverlap
    {
        get; init;
    }

    public CommandQueueType? EffectiveQueue
    {
        get; init;
    }

    /// <summary>Explains the effective command-buffer assignment.</summary>
    public RGQueueDecision QueueDecision
    {
        get; init;
    }

    /// <summary>Structural command-buffer boundary immediately before this pass, when present.</summary>
    public PassSyncBoundaryDumpInfo? SyncBoundaryBefore
    {
        get; init;
    }

    /// <summary>Structural command-buffer boundary immediately after this pass, when present.</summary>
    public PassSyncBoundaryDumpInfo? SyncBoundaryAfter
    {
        get; init;
    }

    public int NativePassIndex
    {
        get; init;
    }

    public List<int> ResourceReads
    {
        get; init;
    }

    public List<int> ResourceWrites
    {
        get; init;
    }

    public List<int> ResourceCreates
    {
        get; init;
    }
}

public readonly record struct ResourceDumpInfo
{
    public int LogicalResourceId
    {
        get; init;
    }

    public Handle<GPUResource> BackingResource
    {
        get; init;
    }

    public string Name
    {
        get; init;
    }

    public RGResourceType Type
    {
        get; init;
    }

    public ulong SizeInBytes
    {
        get; init;
    }

    public bool IsImported
    {
        get; init;
    }

    public bool IsExtracted
    {
        get; init;
    }

    public ulong HeapOffset
    {
        get; init;
    }

    public int FirstUsePass
    {
        get; init;
    }

    public int LastUsePass
    {
        get; init;
    }

    public int ScheduledFirstUseIndex
    {
        get; init;
    }

    public int ScheduledLastUseIndex
    {
        get; init;
    }

    public int[] ProducerPass
    {
        get; init;
    }

    public int[] ConsumerPasses
    {
        get; init;
    }

    // Other resources sharing the same heap offset range
    public List<int> AliasedWithResources
    {
        get; init;
    }
}

public readonly record struct CommandDumpInfo
{
    public required int InstructionIndex
    {
        get; init;
    }

    public required string Name
    {
        get; init;
    }

    public required string Action
    {
        get; init;
    }

    public IReadOnlyCollection<CommandDumpInfo>? SubCommands
    {
        get; init;
    }

    public override string ToString()
    {
        var subCmds = SubCommands != null && SubCommands.Count > 0
            ? '\n' + string.Join("\n", SubCommands.Select(c => $"    {c}"))
            : string.Empty;
        return $"[{InstructionIndex:D4}|{Name}] {Action}{subCmds}";
    }
}

public sealed class RenderGraphDump
{
    public ulong GraphHash
    {
        get; init;
    }

    public bool IsCacheHit
    {
        get; init;
    }

    public ViewportState Viewport
    {
        get; init;
    }

    // Memory Heap Aliasing Map
    public ulong TotalHeapSize
    {
        get; init;
    }

    public ulong SizeWithoutAliasing
    {
        get; init;
    }

    public IReadOnlyList<CommandDumpInfo> CommandStream
    {
        get; init;
    } = Array.Empty<CommandDumpInfo>();

    public IReadOnlyList<HeapBlockDumpInfo> MemoryBlocks
    {
        get; init;
    } = Array.Empty<HeapBlockDumpInfo>();

    // Complete Pass List (with culling & merge info)
    public IReadOnlyList<PassDumpInfo> Passes
    {
        get; init;
    } = Array.Empty<PassDumpInfo>();

    // Complete Resource List (with offsets & lifetimes)
    public IReadOnlyList<ResourceDumpInfo> Resources
    {
        get; init;
    } = Array.Empty<ResourceDumpInfo>();

    private static List<CommandDumpInfo> DisassembleCommandStream(RenderGraphResourceRegistry resourceRegistry, IReadOnlyList<RenderGraphPass> passes, ref SpanReader reader, ReadOnlySpan<NativeRenderPass> nativePasses,
        out Dictionary<int, CommandQueueType> effectiveQueues, out Dictionary<int, PassSyncBoundaryDumpInfo> syncBoundariesBefore, out Dictionary<int, PassSyncBoundaryDumpInfo> syncBoundariesAfter)
    {
        var commands = new List<CommandDumpInfo>();
        var commandBufferTypes = new List<CommandQueueType> { CommandQueueType.Graphics };

        var instIndex = 0;
        var lastPassIndex = -1;
        var effectiveQueue = CommandQueueType.Graphics;
        PassSyncBoundaryDumpInfo? pendingBoundary = null;

        effectiveQueues = new Dictionary<int, CommandQueueType>();
        syncBoundariesBefore = new Dictionary<int, PassSyncBoundaryDumpInfo>();
        syncBoundariesAfter = new Dictionary<int, PassSyncBoundaryDumpInfo>();

        while (reader.RemainingBytes > 0)
        {
            var op = reader.Read<RGExecutionOpType>();

            switch (op)
            {
                case RGExecutionOpType.IssueBarriers:
                {
                    var idx = instIndex++;
                    var count = reader.Read<int>();
                    var subCommands = new List<CommandDumpInfo>();

                    for (var i = 0; i < count; i++)
                    {
                        var barrier = reader.Read<CompiledBarrier>();
                        var resourceId = barrier.resource.Value;
                        var resName = resourceRegistry.GetResourceName(resourceId);
                        var resourceLabel = $"{resName} [{barrier.resourceType} #{resourceId}]";
                        var sourceStateLabel = $"Layout: {barrier.sourceState.layout}, Access: {barrier.sourceState.access}, Sync: {barrier.sourceState.sync}";
                        var handoffStateLabel = $"Layout: {barrier.handoffState.layout}, Access: {barrier.handoffState.access}, Sync: {barrier.handoffState.sync}";
                        var targetStateLabel = $"Layout: {barrier.targetState.layout}, Access: {barrier.targetState.access}, Sync: {barrier.targetState.sync}";
                        if (barrier.flags.HasFlag(BarrierFlags.QueueRelease))
                        {
                            subCommands.Add(new CommandDumpInfo
                            {
                                InstructionIndex = idx,
                                Name = "QueueRelease",
                                Action = $"Resource: {resourceLabel}, {barrier.sourceQueue} -> {barrier.destinationQueue}, Source: [{sourceStateLabel}], Handoff: [{handoffStateLabel}], Flags: {barrier.flags}",
                            });
                        }
                        else if (barrier.flags.HasFlag(BarrierFlags.QueueAcquire))
                        {
                            subCommands.Add(new CommandDumpInfo
                            {
                                InstructionIndex = idx,
                                Name = "QueueAcquire",
                                Action = $"Resource: {resourceLabel}, {barrier.sourceQueue} -> {barrier.destinationQueue}, Handoff: [{handoffStateLabel}], Target: [{targetStateLabel}], Flags: {barrier.flags}",
                            });
                        }
                        else if (barrier.flags.HasFlag(BarrierFlags.AliasingFlush))
                        {
                            subCommands.Add(new CommandDumpInfo
                            {
                                InstructionIndex = idx,
                                Name = "AliasingFlush",
                                Action = $"Resource: {resourceLabel}, Source: [{sourceStateLabel}], Target: [{targetStateLabel}], Flags: {barrier.flags}",
                            });
                        }
                        else if (barrier.aliasingPredecessor.IsValid)
                        {
                            var predecessorId = barrier.aliasingPredecessor.Value;
                            ref readonly var predecessor = ref resourceRegistry.GetResource(barrier.aliasingPredecessor);
                            var predName = resourceRegistry.GetResourceName(predecessorId);
                            var predecessorLabel = $"{predName} [{predecessor.type} #{predecessorId}]";
                            subCommands.Add(new CommandDumpInfo
                            {
                                InstructionIndex = idx,
                                Name = "Aliasing",
                                Action = $"{predecessorLabel} -> {resourceLabel} -> {targetStateLabel}, Flags: {barrier.flags}",
                            });
                        }
                        else if (barrier.flags.HasFlag(BarrierFlags.SplitBegin))
                        {
                            subCommands.Add(new CommandDumpInfo
                            {
                                InstructionIndex = idx,
                                Name = "SplitBegin",
                                Action = $"Resource: {resourceLabel}, Layout: [{barrier.sourceState.layout} -> {barrier.targetState.layout}], " +
                                         $"Access: [{barrier.sourceState.access} -> {barrier.targetState.access}], " +
                                         $"Sync: [{barrier.sourceState.sync} -> Split], Flags: {barrier.flags}",
                            });
                        }
                        else if (barrier.flags.HasFlag(BarrierFlags.SplitEnd))
                        {
                            subCommands.Add(new CommandDumpInfo
                            {
                                InstructionIndex = idx,
                                Name = "SplitEnd",
                                Action = $"Resource: {resourceLabel}, Layout: [{barrier.sourceState.layout} -> {barrier.targetState.layout}], " +
                                         $"Access: [{barrier.sourceState.access} -> {barrier.targetState.access}], " +
                                         $"Sync: [Split -> {barrier.targetState.sync}], Flags: {barrier.flags}",
                            });
                        }
                        else
                        {
                            subCommands.Add(new CommandDumpInfo
                            {
                                InstructionIndex = idx,
                                Name = "Transition",
                                Action = $"Resource: {resourceLabel}, Source: [{sourceStateLabel}], Target: [{targetStateLabel}], Flags: {barrier.flags}",
                            });
                        }
                    }

                    commands.Add(new CommandDumpInfo
                    {
                        InstructionIndex = idx,
                        Name = "IssueBarriers",
                        Action = $"Issue {count} barriers",
                        SubCommands = subCommands
                    });

                    break;
                }

                case RGExecutionOpType.BeginNativePass:
                {
                    var nativePassIdx = reader.Read<int>();
                    var np = (nativePassIdx >= 0 && nativePassIdx < nativePasses.Length) ? nativePasses[nativePassIdx] : default;
                    commands.Add(new CommandDumpInfo
                    {
                        InstructionIndex = instIndex++,
                        Name = "BeginNativePass",
                        Action = $"Pass index {nativePassIdx} (ColorCount: {np.colorAttachmentCount}, HasDepth: {np.hasDepthAttachment})"
                    });
                    break;
                }

                case RGExecutionOpType.ExecutePass:
                {
                    var passIdx = reader.Read<int>();
                    var isKnownPass = passIdx >= 0 && passIdx < passes.Count;
                    var passName = isKnownPass ? passes[passIdx].name : $"Pass#{passIdx}";
                    var passType = isKnownPass ? passes[passIdx].type.ToString() : "Unknown";
                    var asyncRequested = isKnownPass && passes[passIdx].asyncCompute != AsyncComputeMode.Off;
                    if (isKnownPass)
                    {
                        effectiveQueues[passIdx] = effectiveQueue;
                        if (pendingBoundary.HasValue)
                        {
                            syncBoundariesBefore[passIdx] = pendingBoundary.Value;
                            pendingBoundary = null;
                        }
                    }
                    lastPassIndex = passIdx;
                    var queueDecision = isKnownPass
                        ? GetQueueDecision(passes[passIdx], effectiveQueue)
                        : RGQueueDecision.IneligiblePassType;

                    commands.Add(new CommandDumpInfo
                    {
                        InstructionIndex = instIndex++,
                        Name = "ExecutePass",
                        Action = $"Pass index {passIdx} '{passName}' [{passType}] -> " +
                                 $"AsyncRequested: {asyncRequested}, EffectiveQueue: {effectiveQueue}, QueueDecision: {queueDecision}"
                    });
                    break;
                }

                case RGExecutionOpType.EndNativePass:
                {
                    commands.Add(new CommandDumpInfo
                    {
                        InstructionIndex = instIndex++,
                        Name = "EndNativePass",
                        Action = $"EndNativePass"
                    });
                    break;
                }

                case RGExecutionOpType.CommandBufferSyncPoint:
                {
                    var marker = RGCommandStream.ReadSyncMarker(ref reader);
                    var producerIds = marker.producerCommandBufferIds.ToArray();
                    var producerTypes = new CommandQueueType[producerIds.Length];
                    for (var i = 0; i < producerIds.Length; i++)
                    {
                        producerTypes[i] = commandBufferTypes[producerIds[i]];
                    }

                    var boundary = new PassSyncBoundaryDumpInfo
                    {
                        SourceType = effectiveQueue,
                        DestinationType = marker.nextCommandBufferType,
                        ProducerCommandBufferIds = producerIds,
                        ProducerTypes = producerTypes
                    };
                    if (lastPassIndex >= 0)
                    {
                        syncBoundariesAfter[lastPassIndex] = boundary;
                    }
                    pendingBoundary = boundary;

                    var deps = producerIds.Length > 0 ? string.Join(", ", producerIds) : "none";
                    var dependencyTypes = producerTypes.Length > 0 ? string.Join(", ", producerTypes) : "none";
                    commands.Add(new CommandDumpInfo
                    {
                        InstructionIndex = instIndex++,
                        Name = "CommandBufferSyncPoint",
                        Action = $"SourceType: {effectiveQueue}, NextType: {marker.nextCommandBufferType}, " +
                                 $"DependsOn: [{deps}], DependencyTypes: [{dependencyTypes}]"
                    });
                    effectiveQueue = marker.nextCommandBufferType;
                    commandBufferTypes.Add(effectiveQueue);
                    break;
                }
            }
        }

        return commands;
    }

    private static RGQueueDecision GetQueueDecision(RenderGraphPass pass, CommandQueueType? effectiveQueue)
    {
        if (pass.culled || !effectiveQueue.HasValue)
        {
            return RGQueueDecision.Culled;
        }

        if (pass.type != RenderPassType.Compute)
        {
            return RGQueueDecision.IneligiblePassType;
        }

        if (pass.asyncCompute == AsyncComputeMode.Off)
        {
            return RGQueueDecision.AsyncNotRequested;
        }

        return effectiveQueue == CommandQueueType.Compute
            ? RGQueueDecision.AsyncComputeSelected
            : RGQueueDecision.NoLegalOverlapWindow;
    }

    private static List<HeapBlockDumpInfo> CollectHeapBlocks(in CompiledGraph graph, ulong totalHeapSize)
    {
        var dump = new List<HeapBlockDumpInfo>();

        // Collect Memory Placement Blocks (Heap Blocks), merging overlapping sub-range allocations
        var sortedPlaced = graph.placedResources.AsSpan().ToArray()
            .OrderBy(p => p.heapOffset)
            .ThenByDescending(p => p.sizeInBytes);

        var currentOffset = 0UL;
        var hasOpenBlock = false;
        var blockOffset = 0UL;
        var blockEnd = 0UL;
        var blockLogicalIds = new List<int>();

        void FlushOpenBlock()
        {
            if (!hasOpenBlock)
            {
                return;
            }

            if (blockOffset > currentOffset)
            {
                dump.Add(new HeapBlockDumpInfo
                {
                    Offset = currentOffset,
                    Size = blockOffset - currentOffset,
                    IsFree = true,
                    AliasedLogicalResources = new List<int>()
                });
            }

            dump.Add(new HeapBlockDumpInfo
            {
                Offset = blockOffset,
                Size = blockEnd - blockOffset,
                IsFree = false,
                AliasedLogicalResources = blockLogicalIds
            });

            currentOffset = Math.Max(currentOffset, blockEnd);
            blockLogicalIds = new List<int>();
            hasOpenBlock = false;
        }

        foreach (var placed in sortedPlaced)
        {
            var placedEnd = placed.heapOffset + placed.sizeInBytes;
            if (!hasOpenBlock)
            {
                hasOpenBlock = true;
                blockOffset = placed.heapOffset;
                blockEnd = placedEnd;
            }
            else if (placed.heapOffset >= blockEnd)
            {
                FlushOpenBlock();
                hasOpenBlock = true;
                blockOffset = placed.heapOffset;
                blockEnd = placedEnd;
            }
            else
            {
                blockEnd = Math.Max(blockEnd, placedEnd);
            }

            var aliasEnd = placed.aliasedLogicalResourceOffset + placed.aliasedLogicalResourceCount;
            for (var aliasIdx = placed.aliasedLogicalResourceOffset; aliasIdx < aliasEnd; aliasIdx++)
            {
                var id = graph.aliasedLogicalResources[aliasIdx];
                if (!blockLogicalIds.Contains(id))
                {
                    blockLogicalIds.Add(id);
                }
            }
        }

        FlushOpenBlock();

        if (currentOffset < totalHeapSize)
        {
            dump.Add(new HeapBlockDumpInfo
            {
                Offset = currentOffset,
                Size = totalHeapSize - currentOffset,
                IsFree = true,
                AliasedLogicalResources = new List<int>()
            });
        }

        return dump;
    }

    private static List<PassDumpInfo> CollectPassInto(in CompiledGraph graph, IReadOnlyList<RenderGraphPass> passes, IReadOnlyDictionary<int, CommandQueueType> effectiveQueues,
        IReadOnlyDictionary<int, PassSyncBoundaryDumpInfo> syncBoundariesBefore, IReadOnlyDictionary<int, PassSyncBoundaryDumpInfo> syncBoundariesAfter)
    {
        var dump = new List<PassDumpInfo>();

        // Collect Passes Info
        for (var i = 0; i < passes.Count; i++)
        {
            var pass = passes[i];
            CommandQueueType? effectiveQueue = effectiveQueues.TryGetValue(pass.index, out var queue)
                ? queue
                : null;

            var nativePassIndex = NativeRenderPass.Invalid.index;
            foreach (var np in graph.nativePasses)
            {
                if (np.mergedPassIndices.Contains(pass.index))
                {
                    nativePassIndex = np.index;
                    break;
                }
            }

            var passInfo = new PassDumpInfo
            {
                Index = pass.index,
                NativePassIndex = nativePassIndex,
                Name = pass.name,
                Type = pass.type,
                IsCulled = pass.culled,
                AsyncCompute = pass.asyncCompute != AsyncComputeMode.Off,
                AsyncRequested = pass.asyncCompute != AsyncComputeMode.Off,
                AllowAsyncComputeOverlap = pass.allowAsyncComputeOverlap,
                EffectiveQueue = effectiveQueue,
                QueueDecision = GetQueueDecision(pass, effectiveQueue),
                SyncBoundaryBefore = syncBoundariesBefore.TryGetValue(pass.index, out var boundaryBefore)
                    ? boundaryBefore
                    : null,
                SyncBoundaryAfter = syncBoundariesAfter.TryGetValue(pass.index, out var boundaryAfter)
                    ? boundaryAfter
                    : null,
                ResourceReads = pass.resourceReads[(int)RGResourceType.Texture]
                    .Concat(pass.resourceReads[(int)RGResourceType.Buffer])
                    .Select(r => r.Value).ToList(),
                ResourceWrites = pass.resourceWrites[(int)RGResourceType.Texture]
                    .Concat(pass.resourceWrites[(int)RGResourceType.Buffer])
                    .Select(r => r.Value).ToList(),
                ResourceCreates = pass.resourceCreates[(int)RGResourceType.Texture]
                    .Concat(pass.resourceCreates[(int)RGResourceType.Buffer])
                    .Select(r => r.Value).ToList(),
            };

            dump.Add(passInfo);
        }

        return dump;
    }

    private static List<ResourceDumpInfo> CollectResources(in CompiledGraph graph, RenderGraphResourceRegistry resourceRegistry)
    {
        var dump = new List<ResourceDumpInfo>();

        for (var i = 0; i < resourceRegistry.ResourceCount; i++)
        {
            ref readonly var res = ref resourceRegistry.GetResourceByIndex(i);
            var placedIndex = (uint)i < (uint)graph.logicalToPlaced.Length ? graph.logicalToPlaced[i] : -1;
            var hasPlaced = placedIndex >= 0 && placedIndex < graph.placedResources.Length;
            var aliasedWith = new List<int>();
            var heapOffset = 0UL;
            var sizeInBytes = 0UL;
            if (hasPlaced)
            {
                var placed = graph.placedResources[placedIndex];
                heapOffset = placed.heapOffset;
                sizeInBytes = placed.sizeInBytes;
                var aliasEnd = placed.aliasedLogicalResourceOffset + placed.aliasedLogicalResourceCount;
                for (var aliasIdx = placed.aliasedLogicalResourceOffset; aliasIdx < aliasEnd; aliasIdx++)
                {
                    aliasedWith.Add(graph.aliasedLogicalResources[aliasIdx]);
                }
            }

            var producerPasses = new List<int>();
            foreach (var producerPass in resourceRegistry.GetProducerPasses(i))
            {
                producerPasses.Add(producerPass);
            }

            var consumerPasses = new List<int>();
            foreach (var consumerPass in resourceRegistry.GetConsumerPasses(i))
            {
                consumerPasses.Add(consumerPass);
            }

            var resInfo = new ResourceDumpInfo
            {
                LogicalResourceId = res.index,
                BackingResource = res.backingResource,
                Name = resourceRegistry.GetResourceName(i),
                Type = res.type,
                IsImported = res.isImported,
                IsExtracted = res.isExtracted,
                HeapOffset = heapOffset,
                SizeInBytes = sizeInBytes,
                FirstUsePass = res.firstUsePass,
                LastUsePass = res.lastUsePass,
                ScheduledFirstUseIndex = graph.resourceFirstUseScheduleIndices[i],
                ScheduledLastUseIndex = graph.resourceLastUseScheduleIndices[i],
                ProducerPass = producerPasses.ToArray(),
                ConsumerPasses = consumerPasses.ToArray(),
                AliasedWithResources = aliasedWith
            };

            dump.Add(resInfo);
        }

        return dump;
    }

    internal static RenderGraphDump Create(RenderGraphResourceRegistry resourceRegistry, IReadOnlyList<RenderGraphPass> passes, scoped in CompiledGraph graph, ViewportState viewport)
    {
        var sizeWithoutAliasing = 0UL;
        for (var i = 0; i < graph.placedResources.Length; i++)
        {
            sizeWithoutAliasing += graph.placedResources[i].sizeInBytes;
        }

        var reader = new SpanReader(graph.commandStream.AsSpan());
        var commands = DisassembleCommandStream(resourceRegistry, passes, ref reader, graph.nativePasses,
            out var effectiveQueues,
            out var syncBoundariesBefore,
            out var syncBoundariesAfter);

        var dump = new RenderGraphDump
        {
            GraphHash = graph.graphHash,
            TotalHeapSize = graph.totalHeapSize,
            SizeWithoutAliasing = sizeWithoutAliasing,
            IsCacheHit = graph.cacheHit,
            CommandStream = commands,
            MemoryBlocks = CollectHeapBlocks(graph, graph.totalHeapSize),
            Passes = CollectPassInto(graph, passes, effectiveQueues, syncBoundariesBefore, syncBoundariesAfter),
            Resources = CollectResources(graph, resourceRegistry),
            Viewport = viewport
        };

        return dump;
    }

    public IReadOnlyList<string> GetCommandString()
    {
        return CommandStream.Select(c => c.ToString()).ToArray();
    }

    public RenderGraphSnapshot ToSnapshot(int graphId, string graphName, ulong frameIndex)
    {
        var passes = new RenderGraphPassSnapshot[Passes.Count];
        for (var i = 0; i < Passes.Count; i++)
        {
            var p = Passes[i];
            passes[i] = new RenderGraphPassSnapshot
            {
                Index = p.Index,
                NativePassIndex = p.NativePassIndex,
                Name = p.Name,
                Kind = (RGPassKind)p.Type,
                IsCulled = p.IsCulled,
                AsyncCompute = p.AsyncCompute,
                AsyncRequested = p.AsyncRequested,
                AllowAsyncComputeOverlap = p.AllowAsyncComputeOverlap,
                EffectiveQueue = p.EffectiveQueue.HasValue ? (RGQueueKind)p.EffectiveQueue.Value : null,
                QueueDecision = (RGQueueDecisionKind)p.QueueDecision,
                SyncBoundaryBefore = ConvertSyncBoundary(p.SyncBoundaryBefore),
                SyncBoundaryAfter = ConvertSyncBoundary(p.SyncBoundaryAfter),
                ResourceReads = p.ResourceReads.ToArray(),
                ResourceWrites = p.ResourceWrites.ToArray(),
                ResourceCreates = p.ResourceCreates.ToArray(),
            };
        }

        var resources = new RenderGraphResourceSnapshot[Resources.Count];
        for (var i = 0; i < Resources.Count; i++)
        {
            var r = Resources[i];
            var packedHandle = r.BackingResource.IsValid
                ? (((ulong)(uint)r.BackingResource.Generation << 32) | (uint)r.BackingResource.ID)
                : 0UL;
            resources[i] = new RenderGraphResourceSnapshot
            {
                LogicalResourceId = r.LogicalResourceId,
                BackingResourceHandle = packedHandle,
                Name = r.Name,
                Kind = (RGResourceKind)r.Type,
                SizeInBytes = r.SizeInBytes,
                IsImported = r.IsImported,
                IsExtracted = r.IsExtracted,
                HeapOffset = r.HeapOffset,
                FirstUsePass = r.FirstUsePass,
                LastUsePass = r.LastUsePass,
                ScheduledFirstUseIndex = r.ScheduledFirstUseIndex,
                ScheduledLastUseIndex = r.ScheduledLastUseIndex,
                ProducerPasses = r.ProducerPass,
                ConsumerPasses = r.ConsumerPasses,
                AliasedWithResources = r.AliasedWithResources.ToArray(),
            };
        }

        var blocks = new RenderGraphHeapBlockSnapshot[MemoryBlocks.Count];
        for (var i = 0; i < MemoryBlocks.Count; i++)
        {
            var b = MemoryBlocks[i];
            blocks[i] = new RenderGraphHeapBlockSnapshot
            {
                Offset = b.Offset,
                Size = b.Size,
                IsFree = b.IsFree,
                AliasedLogicalResources = b.AliasedLogicalResources.ToArray(),
            };
        }

        var commands = new RenderGraphCommandSnapshot[CommandStream.Count];
        for (var i = 0; i < CommandStream.Count; i++)
        {
            commands[i] = ConvertCommand(CommandStream[i]);
        }

        return new RenderGraphSnapshot
        {
            GraphId = graphId,
            GraphName = graphName,
            FrameIndex = frameIndex,
            CaptureTimestampUtcTicks = DateTime.UtcNow.Ticks,
            GraphHash = GraphHash,
            IsCacheHit = IsCacheHit,
            ViewportWidth = Viewport.Size.x,
            ViewportHeight = Viewport.Size.y,
            ActualWidth = Viewport.ActualSize.x,
            ActualHeight = Viewport.ActualSize.y,
            TotalHeapSize = TotalHeapSize,
            SizeWithoutAliasing = SizeWithoutAliasing,
            Passes = passes,
            Resources = resources,
            MemoryBlocks = blocks,
            CommandStream = commands,
        };
    }

    private static RenderGraphSyncBoundarySnapshot? ConvertSyncBoundary(PassSyncBoundaryDumpInfo? src)
    {
        if (!src.HasValue)
        {
            return null;
        }

        var b = src.Value;
        var producerQueues = new RGQueueKind[b.ProducerTypes.Length];
        for (var i = 0; i < b.ProducerTypes.Length; i++)
        {
            producerQueues[i] = (RGQueueKind)b.ProducerTypes[i];
        }

        return new RenderGraphSyncBoundarySnapshot
        {
            SourceQueue = (RGQueueKind)b.SourceType,
            DestinationQueue = (RGQueueKind)b.DestinationType,
            ProducerCommandBufferIds = b.ProducerCommandBufferIds,
            ProducerQueues = producerQueues,
        };
    }

    private static RenderGraphCommandSnapshot ConvertCommand(CommandDumpInfo src)
    {
        RenderGraphCommandSnapshot[]? subCommands = null;
        if (src.SubCommands != null && src.SubCommands.Count > 0)
        {
            subCommands = new RenderGraphCommandSnapshot[src.SubCommands.Count];
            var idx = 0;
            foreach (var sub in src.SubCommands)
            {
                subCommands[idx++] = ConvertCommand(sub);
            }
        }

        return new RenderGraphCommandSnapshot
        {
            InstructionIndex = src.InstructionIndex,
            Name = src.Name,
            Action = src.Action,
            SubCommands = subCommands,
        };
    }
}
