using Ghost.Core;
using Ghost.Core.Utilities;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;

namespace Ghost.Graphics.RenderGraphModule;

internal unsafe partial class RenderGraphCompiler
{
    private struct CompiledResourceState
    {
        public ResourceBarrierData state;
        public int commandBufferId;
        public bool isValid;
        public bool writes;

        public CompiledResourceState(ResourceBarrierData state, bool writes, int commandBufferId = -1)
        {
            this.state = state;
            this.writes = writes;
            this.commandBufferId = commandBufferId;
            isValid = true;
        }

        public static CompiledResourceState Undefined => new(
            new ResourceBarrierData(BarrierLayout.Undefined, BarrierAccess.NoAccess, BarrierSync.None),
            writes: false,
            commandBufferId: -1)
        {
            isValid = false
        };
    }

    private struct PassResourceUsageRange
    {
        public int start;
        public int count;
    }

    private struct LastScheduledResourceUse
    {
        public ResourceBarrierData state;
        public Identifier<RGResource> resource;
        public RGResourceType resourceType;
        public CommandQueueType queue;
        public int scheduleIndex;
        public int commandBufferId;
        public bool isValid;
        public bool writes;
    }

    private struct QueueHandoff
    {
        public Identifier<RGResource> sourceResource;
        public Identifier<RGResource> destinationResource;
        public Identifier<RGResource> aliasingPredecessor;
        public ResourceBarrierData sourceState;
        public ResourceBarrierData handoffState;
        public ResourceBarrierData targetState;
        public RGResourceType sourceResourceType;
        public RGResourceType destinationResourceType;
        public CommandQueueType sourceQueue;
        public CommandQueueType destinationQueue;
        public int releaseBoundaryIndex;
        public int acquireScheduleIndex;
        public int nextReleaseIndex;
        public int nextAcquireIndex;
        public bool emitRelease;
        public bool emitAcquire;
    }

    private UnsafeList<ResolvedPassResourceUsage> BuildPassResourceUsagePlan(List<RenderGraphPass> passes, ReadOnlySpan<int> compiledPasses, Span<PassResourceUsageRange> usageRanges, AllocationHandle allocationHandle)
    {
        var totalEstimatedUsages = 0;
        for (var i = 0; i < compiledPasses.Length; i++)
        {
            var p = passes[compiledPasses[i]];
            for (var t = 0; t < (int)RGResourceType.Count; t++)
            {
                totalEstimatedUsages += p.resourceReads[t].Count + p.resourceWrites[t].Count;
            }
        }

        var usageRecords = new UnsafeList<ResolvedPassResourceUsage>(
            Math.Max(Math.Max(1, compiledPasses.Length * 8), totalEstimatedUsages),
            allocationHandle);
        var resourceCount = _resourceRegistry.ResourceCount;
        if (resourceCount == 0)
        {
            usageRanges.Clear();
            return usageRecords;
        }

        using var resolvedUsages = new UnsafeArray<ResolvedPassResourceUsage>(
            resourceCount,
            allocationHandle,
            AllocationOption.Clear);
        var touchedIndices = new UnsafeList<int>(Math.Min(resourceCount, 32), allocationHandle);
        try
        {
            for (var scheduleIndex = 0; scheduleIndex < compiledPasses.Length; scheduleIndex++)
            {
                var pass = passes[compiledPasses[scheduleIndex]];
                ResolvePassResourceUsages(pass, resolvedUsages.AsSpan(), ref touchedIndices);

                if (touchedIndices.Count > 1)
                {
                    touchedIndices.AsSpan().InsertionSort();
                }

                ref var range = ref usageRanges[scheduleIndex];
                range.start = usageRecords.Count;
                for (var i = 0; i < touchedIndices.Count; i++)
                {
                    var resourceIndex = touchedIndices[i];
                    ref var usage = ref resolvedUsages[resourceIndex];
                    if (usage.usageClass != PassResourceUsageClass.None)
                    {
                        usageRecords.Add(usage);
                        range.count++;
                    }

                    usage = default;
                }

                touchedIndices.Clear();
            }
        }
        finally
        {
            touchedIndices.Dispose();
        }

        return usageRecords;
    }

    private UnsafeList<QueueHandoff> BuildQueueHandoffs(
        ReadOnlySpan<ResolvedPassResourceUsage> usageRecords,
        ReadOnlySpan<PassResourceUsageRange> usageRanges,
        ReadOnlySpan<CommandQueueType> effectiveQueues,
        ReadOnlySpan<int> commandBufferIds,
        in RenderGraphBitMatrix reachability,
        ref AliasingPlan aliasingPlan,
        RenderGraphResourceOrdering resourceOrdering,
        Span<int> releaseHeads,
        Span<int> acquireHeads,
        AllocationHandle allocationHandle)
    {
        releaseHeads.Fill(-1);
        acquireHeads.Fill(-1);

        var handoffs = new UnsafeList<QueueHandoff>(
            Math.Max(1, _resourceRegistry.ResourceCount),
            allocationHandle);
        var resourceCount = _resourceRegistry.ResourceCount;
        if (resourceCount == 0)
        {
            return handoffs;
        }

        const int trackedQueueCount = 2;
        using var lastUses = new UnsafeArray<LastScheduledResourceUse>(
            resourceCount * trackedQueueCount,
            allocationHandle,
            AllocationOption.Clear);
        var passCount = usageRanges.Length;

        for (var scheduleIndex = 0; scheduleIndex < passCount; scheduleIndex++)
        {
            ref readonly var range = ref usageRanges[scheduleIndex];
            var destinationQueue = effectiveQueues[scheduleIndex];
            var destinationQueueIndex = (int)destinationQueue;
            Logger.DebugAssert(destinationQueueIndex >= 0 && destinationQueueIndex < trackedQueueCount);

            for (var recordOffset = 0; recordOffset < range.count; recordOffset++)
            {
                ref readonly var usage = ref usageRecords[range.start + recordOffset];
                if (usage.resource.IsInvalid || usage.resource.Value < 0)
                {
                    continue;
                }

                var resourceUseOffset = usage.resource.Value * trackedQueueCount;
                for (var sourceQueueIndex = 0; sourceQueueIndex < trackedQueueCount; sourceQueueIndex++)
                {
                    if (sourceQueueIndex == destinationQueueIndex)
                    {
                        continue;
                    }

                    ref var sourceUse = ref lastUses[resourceUseOffset + sourceQueueIndex];
                    if (!sourceUse.isValid
                        || sourceUse.commandBufferId == commandBufferIds[scheduleIndex]
                        || (!sourceUse.writes && !usage.writes)
                        || !reachability.Get(sourceUse.scheduleIndex, scheduleIndex))
                    {
                        continue;
                    }

                    AddQueueHandoff(
                        in sourceUse,
                        usage.resource,
                        usage.resourceType,
                        usage.targetState,
                        destinationQueue,
                        scheduleIndex,
                        commandBufferIds,
                        ref handoffs);
                    sourceUse.isValid = false;
                }

                lastUses[resourceUseOffset + destinationQueueIndex] = new LastScheduledResourceUse
                {
                    state = usage.targetState,
                    resource = usage.resource,
                    resourceType = usage.resourceType,
                    queue = destinationQueue,
                    scheduleIndex = scheduleIndex,
                    commandBufferId = commandBufferIds[scheduleIndex],
                    isValid = true,
                    writes = usage.writes
                };
            }
        }

        // Alias successors use a different logical resource ID, so add their physical-memory
        // handoff after all logical-resource last uses are known.
        for (var scheduleIndex = 0; scheduleIndex < passCount; scheduleIndex++)
        {
            ref readonly var range = ref usageRanges[scheduleIndex];
            for (var recordOffset = 0; recordOffset < range.count; recordOffset++)
            {
                ref readonly var usage = ref usageRecords[range.start + recordOffset];
                if (usage.resource.IsInvalid || usage.resource.Value < 0)
                {
                    continue;
                }

                ref readonly var res = ref _resourceRegistry.GetResource(usage.resource);
                if (res.isImported || res.inPlacePredecessor.IsValid || !resourceOrdering.IsFirstUse(usage.resource.Value, scheduleIndex))
                {
                    continue;
                }

                var placedIndex = aliasingPlan.GetPlacedResourceIndex(usage.resource.Value);
                if (placedIndex < 0)
                {
                    continue;
                }

                var placed = aliasingPlan.GetPlacedResource(placedIndex);
                if (placed.IsFailure || placed.Value.aliasedLogicalResources.Count <= 1)
                {
                    continue;
                }

                var destinationQueueIndex = (int)effectiveQueues[scheduleIndex];
                var members = placed.Value.aliasedLogicalResources.AsSpan();
                for (var memberIdx = 0; memberIdx < members.Length; memberIdx++)
                {
                    var otherLogicalIndex = members[memberIdx];
                    if (otherLogicalIndex == usage.resource.Value
                        || !resourceOrdering.AllUsesHappenBefore(otherLogicalIndex, usage.resource.Value)
                        || IsDominatedAliasingPredecessor(otherLogicalIndex, usage.resource.Value, members, ref aliasingPlan, resourceOrdering))
                    {
                        continue;
                    }

                    var predecessor = new Identifier<RGResource>(otherLogicalIndex);
                    var predecessorUseOffset = otherLogicalIndex * trackedQueueCount;
                    for (var sourceQueueIndex = 0; sourceQueueIndex < trackedQueueCount; sourceQueueIndex++)
                    {
                        if (sourceQueueIndex == destinationQueueIndex)
                        {
                            continue;
                        }

                        ref readonly var predecessorUse = ref lastUses[predecessorUseOffset + sourceQueueIndex];
                        if (!predecessorUse.isValid
                            || predecessorUse.commandBufferId == commandBufferIds[scheduleIndex])
                        {
                            continue;
                        }

                        AddQueueHandoff(
                            in predecessorUse,
                            usage.resource,
                            usage.resourceType,
                            usage.targetState,
                            effectiveQueues[scheduleIndex],
                            scheduleIndex,
                            commandBufferIds,
                            ref handoffs,
                            predecessor);
                    }
                }
            }
        }

        // Link in reverse order so head-traversal preserves original handoff emission order.
        for (var i = handoffs.Count - 1; i >= 0; i--)
        {
            ref var handoff = ref handoffs[i];
            if (handoff.emitRelease)
            {
                handoff.nextReleaseIndex = releaseHeads[handoff.releaseBoundaryIndex];
                releaseHeads[handoff.releaseBoundaryIndex] = i;
            }
            else
            {
                handoff.nextReleaseIndex = -1;
            }

            if (handoff.emitAcquire)
            {
                handoff.nextAcquireIndex = acquireHeads[handoff.acquireScheduleIndex];
                acquireHeads[handoff.acquireScheduleIndex] = i;
            }
            else
            {
                handoff.nextAcquireIndex = -1;
            }
        }

        return handoffs;
    }

    private static void AddQueueHandoff(
        scoped in LastScheduledResourceUse sourceUse,
        Identifier<RGResource> destinationResource,
        RGResourceType destinationResourceType,
        ResourceBarrierData targetState,
        CommandQueueType destinationQueue,
        int acquireScheduleIndex,
        ReadOnlySpan<int> commandBufferIds,
        ref UnsafeList<QueueHandoff> handoffs,
        Identifier<RGResource> aliasingPredecessor = default)
    {
        var releaseBoundaryIndex = FindCommandBufferEndBoundary(
            sourceUse.scheduleIndex,
            sourceUse.commandBufferId,
            commandBufferIds);
        Logger.DebugAssert(releaseBoundaryIndex >= 0);

        var emitRelease = true;
        var emitAcquire = true;
        for (var handoffIndex = 0; handoffIndex < handoffs.Count; handoffIndex++)
        {
            ref var existing = ref handoffs[handoffIndex];
            if (existing.sourceResource == sourceUse.resource
                && existing.destinationResource == destinationResource
                && existing.releaseBoundaryIndex == releaseBoundaryIndex
                && existing.acquireScheduleIndex == acquireScheduleIndex)
            {
                Logger.DebugAssert(existing.targetState.layout == targetState.layout);
                existing.targetState.access |= targetState.access;
                existing.targetState.sync |= targetState.sync;
                return;
            }

            if (existing.emitRelease
                && existing.sourceResource == sourceUse.resource
                && existing.releaseBoundaryIndex == releaseBoundaryIndex)
            {
                emitRelease = false;
            }

            if (existing.emitAcquire
                && existing.destinationResource == destinationResource
                && existing.acquireScheduleIndex == acquireScheduleIndex)
            {
                emitAcquire = false;
            }
        }

        handoffs.Add(new QueueHandoff
        {
            sourceResource = sourceUse.resource,
            destinationResource = destinationResource,
            aliasingPredecessor = aliasingPredecessor,
            sourceState = sourceUse.state,
            handoffState = new ResourceBarrierData(
                sourceUse.resourceType == RGResourceType.Texture ? BarrierLayout.Common : BarrierLayout.Undefined,
                BarrierAccess.NoAccess,
                BarrierSync.None),
            targetState = targetState,
            sourceResourceType = sourceUse.resourceType,
            destinationResourceType = destinationResourceType,
            sourceQueue = sourceUse.queue,
            destinationQueue = destinationQueue,
            releaseBoundaryIndex = releaseBoundaryIndex,
            acquireScheduleIndex = acquireScheduleIndex,
            emitRelease = emitRelease,
            emitAcquire = emitAcquire
        });
    }

    private static int FindCommandBufferEndBoundary(int sourceScheduleIndex, int sourceCommandBufferId, ReadOnlySpan<int> commandBufferIds)
    {
        for (var scheduleIndex = sourceScheduleIndex + 1; scheduleIndex < commandBufferIds.Length; scheduleIndex++)
        {
            if (commandBufferIds[scheduleIndex] != sourceCommandBufferId)
            {
                return scheduleIndex;
            }
        }

        return -1;
    }

    private static bool HasQueueAcquire(ReadOnlySpan<QueueHandoff> handoffs, ReadOnlySpan<int> acquireHeads, int scheduleIndex, Identifier<RGResource> resource)
    {
        if ((uint)scheduleIndex >= (uint)acquireHeads.Length)
        {
            return false;
        }

        var handoffIndex = acquireHeads[scheduleIndex];
        while (handoffIndex >= 0)
        {
            ref readonly var handoff = ref handoffs[handoffIndex];
            if (handoff.destinationResource == resource)
            {
                return true;
            }

            handoffIndex = handoff.nextAcquireIndex;
        }

        return false;
    }

    private static int WriteQueueHandoffBarriers(ref BufferWriter writer, ReadOnlySpan<QueueHandoff> handoffs, ReadOnlySpan<int> heads, int scheduleIndex, bool release)
    {
        if ((uint)scheduleIndex >= (uint)heads.Length)
        {
            return 0;
        }

        var count = 0;
        var handoffIndex = heads[scheduleIndex];
        while (handoffIndex >= 0)
        {
            ref readonly var handoff = ref handoffs[handoffIndex];
            var flags = BarrierFlags.ExplicitSource
                | (release ? BarrierFlags.QueueRelease : BarrierFlags.QueueAcquire);
            if (!release && handoff.aliasingPredecessor.IsValid)
            {
                flags |= BarrierFlags.FirstUsage | BarrierFlags.Discard;
            }

            writer.Write(new CompiledBarrier
            {
                resource = release ? handoff.sourceResource : handoff.destinationResource,
                sourceState = handoff.sourceState,
                handoffState = handoff.handoffState,
                targetState = handoff.targetState,
                aliasingPredecessor = release
                    ? Identifier<RGResource>.Invalid
                    : handoff.aliasingPredecessor,
                flags = flags,
                resourceType = release ? handoff.sourceResourceType : handoff.destinationResourceType,
                sourceQueue = handoff.sourceQueue,
                destinationQueue = handoff.destinationQueue
            });
            count++;
            handoffIndex = release ? handoff.nextReleaseIndex : handoff.nextAcquireIndex;
        }

        return count;
    }

    private static int EmitQueueReleaseBarriers(ref BufferWriter writer, ReadOnlySpan<QueueHandoff> handoffs, ReadOnlySpan<int> releaseHeads, int scheduleIndex)
    {
        var startPosition = writer.Position;
        writer.Write(RGExecutionOpType.IssueBarriers);
        writer.Write(0);

        var count = WriteQueueHandoffBarriers(ref writer, handoffs, releaseHeads, scheduleIndex, release: true);

        if (count == 0)
        {
            writer.Position = startPosition;
            return 0;
        }

        var endPosition = writer.Position;
        writer.Position = startPosition + sizeof(RGExecutionOpType);
        writer.Write(count);
        writer.Position = endPosition;
        return count;
    }
}
