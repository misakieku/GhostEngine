using Ghost.Core;
using Ghost.Core.Utilities;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using System.Runtime.CompilerServices;

namespace Ghost.Graphics.RenderGraphModule;

[Flags]
internal enum BarrierFlags
{
    None = 0,
    FirstUsage = 1 << 0,
    Discard = 1 << 1,
    ExplicitSource = 1 << 2,
    Force = 1 << 3,
    QueueRelease = 1 << 4,
    QueueAcquire = 1 << 5,
    SplitBegin = 1 << 6,
    SplitEnd = 1 << 7,
    AliasingFlush = 1 << 8
}

internal enum PassResourceUsagePriority : byte
{
    None,
    GenericRead,
    GenericWrite,
    Explicit
}

internal struct ResolvedPassResourceUsage
{
    public Identifier<RGResource> resource;
    public RGResourceType resourceType;
    public bool reads;
    public bool writes;
    public bool discard;
    public PassResourceUsageClass usageClass;
    public PassResourceUsagePriority priority;
    public ResourceBarrierData targetState;
}

internal struct CompiledBarrier
{
    public Identifier<RGResource> resource;
    public ResourceBarrierData sourceState;
    public ResourceBarrierData handoffState;
    public ResourceBarrierData targetState;
    public Identifier<RGResource> aliasingPredecessor; // Invalid if not aliasing
    public BarrierFlags flags;
    public RGResourceType resourceType;
    public CommandQueueType sourceQueue;
    public CommandQueueType destinationQueue;

    public override readonly string ToString()
    {
        if (flags.HasFlag(BarrierFlags.SplitBegin))
        {
            return $"SplitBegin: {resource.Value} [{sourceState.layout} -> {targetState.layout}]";
        }

        if (flags.HasFlag(BarrierFlags.SplitEnd))
        {
            return $"SplitEnd: {resource.Value} [{sourceState.layout} -> {targetState.layout}]";
        }

        if (flags.HasFlag(BarrierFlags.AliasingFlush))
        {
            return $"AliasingFlush: {resource.Value} [{sourceState.layout}]";
        }

        return aliasingPredecessor.IsValid
            ? $"Aliasing: {aliasingPredecessor.Value}->{resource.Value} -> {targetState.layout}"
            : $"Transition: {resource.Value} -> {targetState.layout}";
    }
}

internal struct SplitBarrierPlan
{
    public Identifier<RGResource> resource;
    public int beginScheduleIndex;
    public int endScheduleIndex;
    public ResourceBarrierData sourceState;
    public ResourceBarrierData targetState;
    public int nextBeginPlanIndex;
}

internal struct ActiveSplitPlan
{
    public bool isValid;
    public int endScheduleIndex;
    public ResourceBarrierData sourceState;
    public ResourceBarrierData targetState;
}

internal unsafe partial class RenderGraphCompiler
{
    private const BarrierSync ALL_SHADING_STAGES = BarrierSync.AllShading
        | BarrierSync.VertexShading
        | BarrierSync.PixelShading
        | BarrierSync.ComputeShading
        | BarrierSync.Raytracing
        | BarrierSync.NonPixelShading;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsSyncSatisfied(BarrierSync currentSync, BarrierSync requiredSync)
    {
        if (currentSync == requiredSync)
        {
            return true;
        }

        if ((currentSync & BarrierSync.All) != 0)
        {
            return true;
        }

        if ((currentSync & BarrierSync.AllShading) != 0 && (requiredSync & ~ALL_SHADING_STAGES) == 0)
        {
            return true;
        }

        if ((currentSync & BarrierSync.NonPixelShading) != 0 && (requiredSync & ~BarrierSync.VertexShading) == 0)
        {
            return true;
        }

        return (currentSync & requiredSync) == requiredSync;
    }
    private int EmitPassPrologueBarriers(
        ReadOnlySpan<ResolvedPassResourceUsage> usages,
        int scheduleIndex,
        CommandQueueType effectiveQueue,
        int commandBufferId,
        ref BufferWriter writer,
        ref AliasingPlan aliasingPlan,
        RenderGraphResourceOrdering resourceOrdering,
        Span<CompiledResourceState> resourceStates,
        ReadOnlySpan<QueueHandoff> handoffs,
        ReadOnlySpan<int> handoffAcquireHeads,
        ReadOnlySpan<int> splitBeginHeads,
        ReadOnlySpan<SplitBarrierPlan> splitPlans,
        Span<ActiveSplitPlan> activeSplitPlans,
        Span<bool> aliasingFlushed)
    {
        var startPos = writer.Position;

        // Reserve opcode (1 byte) + barrier count (4 bytes)
        writer.Write(RGExecutionOpType.IssueBarriers);
        writer.Write(0); // Count placeholder

        var count = EmitSameCommandBufferAliasingFlushes(
            usages,
            scheduleIndex,
            effectiveQueue,
            commandBufferId,
            ref writer,
            ref aliasingPlan,
            resourceOrdering,
            resourceStates,
            handoffs,
            handoffAcquireHeads,
            aliasingFlushed);
        count += WriteQueueHandoffBarriers(ref writer, handoffs, handoffAcquireHeads, scheduleIndex, release: false);
        count += EmitSplitBeginBarriers(scheduleIndex, splitBeginHeads, splitPlans, activeSplitPlans, resourceStates, effectiveQueue, commandBufferId, ref writer);
        count += EmitImplicitTransitions(
            usages,
            scheduleIndex,
            effectiveQueue,
            commandBufferId,
            ref writer,
            ref aliasingPlan,
            resourceOrdering,
            resourceStates,
            handoffs,
            handoffAcquireHeads,
            activeSplitPlans,
            aliasingFlushed);

        if (count > 0)
        {
            var endPos = writer.Position;
            writer.Position = startPos + sizeof(RGExecutionOpType); // Backpatch count right after opcode
            writer.Write(count);
            writer.Position = endPos; // Restore position at end of stream
        }
        else
        {
            writer.Position = startPos; // Rewind if no barriers were emitted
        }

        return count;
    }

    private int EmitPassPrologueBarriersForMergedPasses(
        ReadOnlySpan<ResolvedPassResourceUsage> allUsages,
        ReadOnlySpan<PassResourceUsageRange> usageRanges,
        int startScheduleIndex,
        int passCount,
        ReadOnlySpan<CommandQueueType> effectiveQueues,
        int commandBufferId,
        ref BufferWriter writer,
        ref AliasingPlan aliasingPlan,
        RenderGraphResourceOrdering resourceOrdering,
        Span<CompiledResourceState> resourceStates,
        ReadOnlySpan<QueueHandoff> handoffs,
        ReadOnlySpan<int> handoffAcquireHeads,
        ReadOnlySpan<int> splitBeginHeads,
        ReadOnlySpan<SplitBarrierPlan> splitPlans,
        Span<ActiveSplitPlan> activeSplitPlans,
        Span<bool> aliasingFlushed)
    {
        var startPos = writer.Position;

        writer.Write(RGExecutionOpType.IssueBarriers);
        writer.Write(0);

        var count = 0;
        count += EmitSplitBeginBarriers(startScheduleIndex, splitBeginHeads, splitPlans, activeSplitPlans, resourceStates, effectiveQueues[startScheduleIndex], commandBufferId, ref writer);

        for (var i = 0; i < passCount; i++)
        {
            var mergedScheduleIndex = startScheduleIndex + i;
            ref readonly var usageRange = ref usageRanges[mergedScheduleIndex];
            var usages = allUsages.Slice(usageRange.start, usageRange.count);

            count += EmitSameCommandBufferAliasingFlushes(
                usages,
                mergedScheduleIndex,
                effectiveQueues[mergedScheduleIndex],
                commandBufferId,
                ref writer,
                ref aliasingPlan,
                resourceOrdering,
                resourceStates,
                handoffs,
                handoffAcquireHeads,
                aliasingFlushed);
            count += WriteQueueHandoffBarriers(ref writer, handoffs, handoffAcquireHeads, mergedScheduleIndex, release: false);
            count += EmitImplicitTransitions(
                usages,
                mergedScheduleIndex,
                effectiveQueues[mergedScheduleIndex],
                commandBufferId,
                ref writer,
                ref aliasingPlan,
                resourceOrdering,
                resourceStates,
                handoffs,
                handoffAcquireHeads,
                activeSplitPlans,
                aliasingFlushed);
        }

        if (count > 0)
        {
            var endPos = writer.Position;
            writer.Position = startPos + sizeof(RGExecutionOpType);
            writer.Write(count);
            writer.Position = endPos;
        }
        else
        {
            writer.Position = startPos;
        }

        return count;
    }

    private static bool IsDominatedAliasingPredecessor(int candidateLogicalIndex, int successorLogicalIndex, ReadOnlySpan<int> aliasedLogicalResources,
        ref AliasingPlan aliasingPlan, RenderGraphResourceOrdering resourceOrdering)
    {
        for (var i = 0; i < aliasedLogicalResources.Length; i++)
        {
            var otherLogicalIndex = aliasedLogicalResources[i];
            if (otherLogicalIndex == successorLogicalIndex
                || otherLogicalIndex == candidateLogicalIndex
                || !resourceOrdering.AllUsesHappenBefore(otherLogicalIndex, successorLogicalIndex)
                || !resourceOrdering.AllUsesHappenBefore(candidateLogicalIndex, otherLogicalIndex))
            {
                continue;
            }

            var otherPlacedIdx = aliasingPlan.GetPlacedResourceIndex(otherLogicalIndex);
            if (otherPlacedIdx >= 0)
            {
                var otherPlaced = aliasingPlan.GetPlacedResource(otherPlacedIdx);
                if (otherPlaced.IsSuccess && otherPlaced.Value.aliasedLogicalResources.Contains(candidateLogicalIndex))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private bool TryGetMostRecentAliasingPredecessor(int scheduleIndex, Identifier<RGResource> resourceId, ref AliasingPlan aliasingPlan,
        RenderGraphResourceOrdering resourceOrdering, out Identifier<RGResource> predecessor)
    {
        predecessor = Identifier<RGResource>.Invalid;
        ref readonly var resource = ref _resourceRegistry.GetResource(resourceId);
        if (resource.isImported || resource.inPlacePredecessor.IsValid || !resourceOrdering.IsFirstUse(resourceId.Value, scheduleIndex))
        {
            return false;
        }

        var placedIndex = aliasingPlan.GetPlacedResourceIndex(resourceId.Value);
        if (placedIndex < 0)
        {
            return false;
        }

        var placed = aliasingPlan.GetPlacedResource(placedIndex);
        if (placed.IsFailure || placed.Value.aliasedLogicalResources.Count <= 1)
        {
            return false;
        }

        var mostRecentLastUse = -1;
        foreach (var otherLogicalIndex in placed.Value.aliasedLogicalResources)
        {
            if (otherLogicalIndex == resourceId.Value
                || !resourceOrdering.AllUsesHappenBefore(otherLogicalIndex, resourceId.Value))
            {
                continue;
            }

            var otherLastUse = resourceOrdering.GetLastUseScheduleIndex(otherLogicalIndex);
            if (otherLastUse > mostRecentLastUse)
            {
                mostRecentLastUse = otherLastUse;
                predecessor = new Identifier<RGResource>(otherLogicalIndex);
            }
        }

        return predecessor.IsValid;
    }

    private int EmitSameCommandBufferAliasingFlushes(ReadOnlySpan<ResolvedPassResourceUsage> usages, int scheduleIndex, CommandQueueType effectiveQueue, int commandBufferId,
        ref BufferWriter writer, ref AliasingPlan aliasingPlan, RenderGraphResourceOrdering resourceOrdering, ReadOnlySpan<CompiledResourceState> resourceStates,
        ReadOnlySpan<QueueHandoff> handoffs, ReadOnlySpan<int> handoffAcquireHeads, Span<bool> aliasingFlushed)
    {
        var count = 0;
        for (var usageIndex = 0; usageIndex < usages.Length; usageIndex++)
        {
            ref readonly var usage = ref usages[usageIndex];
            ref readonly var res = ref _resourceRegistry.GetResource(usage.resource);
            if (res.isImported && !res.isAllocated)
            {
                continue;
            }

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

            var hasQueueAcquire = HasQueueAcquire(handoffs, handoffAcquireHeads, scheduleIndex, usage.resource);
            var members = placed.Value.aliasedLogicalResources.AsSpan();
            for (var i = 0; i < members.Length; i++)
            {
                var otherLogicalIndex = members[i];
                if (otherLogicalIndex == usage.resource.Value
                    || aliasingFlushed[otherLogicalIndex]
                    || !resourceOrdering.AllUsesHappenBefore(otherLogicalIndex, usage.resource.Value)
                    || IsDominatedAliasingPredecessor(otherLogicalIndex, usage.resource.Value, members, ref aliasingPlan, resourceOrdering))
                {
                    continue;
                }

                ref readonly var predState = ref resourceStates[otherLogicalIndex];
                if (!predState.isValid || predState.commandBufferId != commandBufferId)
                {
                    continue;
                }

                // Flush same-CB writer predecessors, or same-CB read predecessors when a QueueAcquire follows.
                if (predState.writes || hasQueueAcquire)
                {
                    count += AddTransition(
                        new Identifier<RGResource>(otherLogicalIndex),
                        predState.state,
                        new ResourceBarrierData(BarrierLayout.Undefined, BarrierAccess.NoAccess, BarrierSync.All),
                        Identifier<RGResource>.Invalid,
                        BarrierFlags.ExplicitSource | BarrierFlags.AliasingFlush | BarrierFlags.Force,
                        effectiveQueue,
                        ref writer);
                    aliasingFlushed[otherLogicalIndex] = true;
                }
            }
        }

        return count;
    }

    private static void ApplyUsage(
        ref ResolvedPassResourceUsage usage,
        ref UnsafeList<int> touchedIndices,
        Identifier<RGResource> resource,
        RGResourceType resourceType,
        bool reads,
        bool writes,
        bool discard,
        PassResourceUsageClass usageClass,
        PassResourceUsagePriority priority,
        ResourceBarrierData targetState)
    {
        if (usage.resource.IsInvalid)
        {
            touchedIndices.Add(resource.Value);
        }

        usage.resource = resource;
        usage.resourceType = resourceType;
        usage.reads |= reads;
        usage.writes |= writes;
        usage.discard |= discard;

        if (usageClass == PassResourceUsageClass.None)
        {
            return;
        }

        if (usage.usageClass == usageClass &&
            usage.targetState.layout == targetState.layout &&
            usage.targetState.access == targetState.access)
        {
            usage.targetState.sync |= targetState.sync;
            if (priority > usage.priority)
            {
                usage.priority = priority;
            }
            return;
        }

        if (priority >= usage.priority)
        {
            usage.usageClass = usageClass;
            usage.priority = priority;
            usage.targetState = targetState;
        }
    }

    private void ResolvePassResourceUsages(RenderGraphPass pass, Span<ResolvedPassResourceUsage> usages, ref UnsafeList<int> touchedIndices)
    {
        for (var resourceType = 0; resourceType < (int)RGResourceType.Count; resourceType++)
        {
            foreach (var resource in pass.resourceReads[resourceType])
            {
                var targetState = GetBufferReadBarrierData(resource, (RGResourceType)resourceType, pass.type);
                var usageClass = targetState.access == BarrierAccess.IndirectArgument
                    ? PassResourceUsageClass.IndirectArgument
                    : PassResourceUsageClass.ShaderRead;
                ref var usage = ref usages[resource.Value];
                ApplyUsage(
                    ref usage,
                    ref touchedIndices,
                    resource,
                    (RGResourceType)resourceType,
                    reads: true,
                    writes: false,
                    discard: pass.resourceDiscards[resourceType].Contains(resource),
                    usageClass,
                    PassResourceUsagePriority.GenericRead,
                    targetState);
            }
        }

        for (var resourceType = 0; resourceType < (int)RGResourceType.Count; resourceType++)
        {
            foreach (var resource in pass.resourceWrites[resourceType])
            {
                ref var usage = ref usages[resource.Value];
                var discard = pass.resourceDiscards[resourceType].Contains(resource);

                if ((RGResourceType)resourceType == RGResourceType.Buffer)
                {
                    ref readonly var resourceInfo = ref _resourceRegistry.GetResource(resource);
                    if (resourceInfo.bufferDesc.Usage.HasFlag(BufferUsage.AccelerationStructure))
                    {
                        var access = resourceInfo.bufferDesc.Usage.HasFlag(BufferUsage.UnorderedAccess)
                            ? BarrierAccess.UnorderedAccess
                            : BarrierAccess.RaytracingAccelerationStructureWrite;

                        ApplyUsage(
                            ref usage,
                            ref touchedIndices,
                            resource,
                            RGResourceType.Buffer,
                            reads: false,
                            writes: true,
                            discard: discard,
                            PassResourceUsageClass.UnorderedAccess,
                            PassResourceUsagePriority.Explicit,
                            new ResourceBarrierData(BarrierLayout.Undefined, access, BarrierSync.BuildRaytracingAccelerationStructure));
                        continue;
                    }
                }

                switch (pass.type)
                {
                    case RenderPassType.Compute:
                        ApplyUsage(
                            ref usage,
                            ref touchedIndices,
                            resource,
                            (RGResourceType)resourceType,
                            reads: false,
                            writes: true,
                            discard: discard,
                            PassResourceUsageClass.UnorderedAccess,
                            PassResourceUsagePriority.GenericWrite,
                            new ResourceBarrierData(BarrierLayout.UnorderedAccess, BarrierAccess.UnorderedAccess, BarrierSync.ComputeShading));
                        break;

                    default:
                        ApplyUsage(
                            ref usage,
                            ref touchedIndices,
                            resource,
                            (RGResourceType)resourceType,
                            reads: false,
                            writes: true,
                            discard: discard,
                            PassResourceUsageClass.None,
                            PassResourceUsagePriority.None,
                            default);
                        break;
                }
            }
        }

        if (pass.type == RenderPassType.Raster)
        {
            for (var i = 0; i <= pass.maxColorIndex; i++)
            {
                ref readonly var access = ref pass.colorAccess[i];
                if (access.id.IsValid)
                {
                    var resource = access.id.AsResource();
                    ref var usage = ref usages[resource.Value];
                    ApplyUsage(
                        ref usage,
                        ref touchedIndices,
                        resource,
                        RGResourceType.Texture,
                        (access.accessFlags & AccessFlags.Read) != 0,
                        (access.accessFlags & AccessFlags.Write) != 0,
                        (access.accessFlags & AccessFlags.Discard) != 0 || pass.resourceDiscards[(int)RGResourceType.Texture].Contains(resource),
                        PassResourceUsageClass.ColorAttachment,
                        PassResourceUsagePriority.Explicit,
                        access.usage);
                }
            }

            if (pass.depthAccess.id.IsValid)
            {
                var resource = pass.depthAccess.id.AsResource();
                var usageClass = pass.depthAccess.usage.layout == BarrierLayout.DepthStencilWrite
                    ? PassResourceUsageClass.DepthWrite
                    : PassResourceUsageClass.DepthRead;
                ref var usage = ref usages[resource.Value];
                ApplyUsage(
                    ref usage,
                    ref touchedIndices,
                    resource,
                    RGResourceType.Texture,
                    (pass.depthAccess.accessFlags & AccessFlags.Read) != 0,
                    (pass.depthAccess.accessFlags & AccessFlags.Write) != 0,
                    (pass.depthAccess.accessFlags & AccessFlags.Discard) != 0 || pass.resourceDiscards[(int)RGResourceType.Texture].Contains(resource),
                    usageClass,
                    PassResourceUsagePriority.Explicit,
                    pass.depthAccess.usage);
            }
        }

        var renderTargetState = new ResourceBarrierData(BarrierLayout.RenderTarget, BarrierAccess.RenderTarget, BarrierSync.RenderTarget);
        foreach (var resource in pass.renderTargetWrites)
        {
            ref var usage = ref usages[resource.Value];
            ApplyUsage(
                ref usage,
                ref touchedIndices,
                resource,
                RGResourceType.Texture,
                pass.resourceReads[(int)RGResourceType.Texture].Contains(resource),
                pass.resourceWrites[(int)RGResourceType.Texture].Contains(resource),
                pass.resourceDiscards[(int)RGResourceType.Texture].Contains(resource),
                PassResourceUsageClass.ColorAttachment,
                PassResourceUsagePriority.Explicit,
                renderTargetState);
        }

        var depthTargetWriteState = new ResourceBarrierData(BarrierLayout.DepthStencilWrite, BarrierAccess.DepthStencilWrite, BarrierSync.DepthStencil);
        foreach (var resource in pass.depthTargetWrites)
        {
            ref var usage = ref usages[resource.Value];
            ApplyUsage(
                ref usage,
                ref touchedIndices,
                resource,
                RGResourceType.Texture,
                pass.resourceReads[(int)RGResourceType.Texture].Contains(resource),
                pass.resourceWrites[(int)RGResourceType.Texture].Contains(resource),
                pass.resourceDiscards[(int)RGResourceType.Texture].Contains(resource),
                PassResourceUsageClass.DepthWrite,
                PassResourceUsagePriority.Explicit,
                depthTargetWriteState);
        }

        var depthTargetReadState = new ResourceBarrierData(BarrierLayout.DepthStencilRead, BarrierAccess.DepthStencilRead, BarrierSync.DepthStencil);
        foreach (var resource in pass.depthTargetReads)
        {
            ref var usage = ref usages[resource.Value];
            ApplyUsage(
                ref usage,
                ref touchedIndices,
                resource,
                RGResourceType.Texture,
                pass.resourceReads[(int)RGResourceType.Texture].Contains(resource),
                pass.resourceWrites[(int)RGResourceType.Texture].Contains(resource),
                pass.resourceDiscards[(int)RGResourceType.Texture].Contains(resource),
                PassResourceUsageClass.DepthRead,
                PassResourceUsagePriority.Explicit,
                depthTargetReadState);
        }

        var randomAccessState = new ResourceBarrierData(
            BarrierLayout.UnorderedAccess,
            BarrierAccess.UnorderedAccess,
            pass.type == RenderPassType.Compute ? BarrierSync.ComputeShading : BarrierSync.AllShading);

        foreach (var resource in pass.randomAccess)
        {
            ref readonly var resourceInfo = ref _resourceRegistry.GetResource(resource);
            ref var usage = ref usages[resource.Value];

            var targetState = randomAccessState;
            if (resourceInfo.type == RGResourceType.Buffer && resourceInfo.bufferDesc.Usage.HasFlag(BufferUsage.AccelerationStructure))
            {
                var access = resourceInfo.bufferDesc.Usage.HasFlag(BufferUsage.UnorderedAccess)
                    ? BarrierAccess.UnorderedAccess
                    : BarrierAccess.RaytracingAccelerationStructureWrite;
                targetState = new ResourceBarrierData(BarrierLayout.Undefined, access, BarrierSync.BuildRaytracingAccelerationStructure);
            }

            ApplyUsage(
                ref usage,
                ref touchedIndices,
                resource,
                resourceInfo.type,
                reads: true,
                writes: true,
                discard: pass.resourceDiscards[(int)resourceInfo.type].Contains(resource),
                PassResourceUsageClass.UnorderedAccess,
                PassResourceUsagePriority.Explicit,
                targetState);
        }
    }

    private int EmitImplicitTransitions(
        ReadOnlySpan<ResolvedPassResourceUsage> usages,
        int scheduleIndex,
        CommandQueueType effectiveQueue,
        int commandBufferId,
        ref BufferWriter writer,
        ref AliasingPlan aliasingPlan,
        RenderGraphResourceOrdering resourceOrdering,
        Span<CompiledResourceState> resourceStates,
        ReadOnlySpan<QueueHandoff> handoffs,
        ReadOnlySpan<int> handoffAcquireHeads,
        Span<ActiveSplitPlan> activeSplitPlans,
        ReadOnlySpan<bool> aliasingFlushed)
    {
        var count = 0;
        for (var usageIndex = 0; usageIndex < usages.Length; usageIndex++)
        {
            ref readonly var usage = ref usages[usageIndex];
            ref readonly var res = ref _resourceRegistry.GetResource(usage.resource);
            if (res.isImported && !res.isAllocated)
            {
                continue;
            }

            ref var resourceState = ref resourceStates[usage.resource.Value];
            if (HasQueueAcquire(handoffs, handoffAcquireHeads, scheduleIndex, usage.resource))
            {
                resourceState = new CompiledResourceState(usage.targetState, usage.writes, commandBufferId);
                continue;
            }

            if (!activeSplitPlans.IsEmpty
                && (uint)usage.resource.Value < (uint)activeSplitPlans.Length
                && activeSplitPlans[usage.resource.Value].isValid
                && activeSplitPlans[usage.resource.Value].endScheduleIndex == scheduleIndex)
            {
                ref readonly var split = ref activeSplitPlans[usage.resource.Value];
                count += AddSplitEndTransition(
                    usage.resource,
                    split.sourceState,
                    usage.targetState,
                    effectiveQueue,
                    ref writer);
                resourceState = new CompiledResourceState(usage.targetState, usage.writes, commandBufferId);
                activeSplitPlans[usage.resource.Value] = default;
                continue;
            }

            if (!resourceState.isValid && res.inPlacePredecessor.IsValid)
            {
                var predState = resourceStates[res.inPlacePredecessor.Value];
                if (predState.isValid)
                {
                    resourceState = predState;
                }
                else
                {
                    ref readonly var predRes = ref _resourceRegistry.GetResource(res.inPlacePredecessor);
                    if (predRes.hasInitialBarrierState)
                    {
                        resourceState = new CompiledResourceState(predRes.initialBarrierState, writes: false, commandBufferId: -1);
                    }
                }
            }

            var flags = BarrierFlags.None;
            var hasAliasingPredecessor = TryGetMostRecentAliasingPredecessor(scheduleIndex, usage.resource, ref aliasingPlan, resourceOrdering, out var aliasingPredecessor);
            var aliasingSourceSync = BarrierSync.None;
            if (hasAliasingPredecessor)
            {
                flags = BarrierFlags.FirstUsage | BarrierFlags.Discard;
                var placed = aliasingPlan.GetPlacedResource(aliasingPlan.GetPlacedResourceIndex(usage.resource.Value));
                var members = placed.Value.aliasedLogicalResources.AsSpan();
                for (var i = 0; i < members.Length; i++)
                {
                    var otherLogicalIndex = members[i];
                    if (otherLogicalIndex == usage.resource.Value
                        || aliasingFlushed[otherLogicalIndex]
                        || !resourceOrdering.AllUsesHappenBefore(otherLogicalIndex, usage.resource.Value)
                        || IsDominatedAliasingPredecessor(otherLogicalIndex, usage.resource.Value, members, ref aliasingPlan, resourceOrdering))
                    {
                        continue;
                    }

                    ref readonly var predState = ref resourceStates[otherLogicalIndex];
                    if (predState.isValid && predState.commandBufferId == commandBufferId && !predState.writes)
                    {
                        aliasingSourceSync |= predState.state.sync;
                    }
                }
            }

            if (usage.discard)
            {
                flags |= BarrierFlags.Discard;
            }

            var hasSameState = resourceState.isValid
                && resourceState.state.layout == usage.targetState.layout
                && resourceState.state.access == usage.targetState.access
                && IsSyncSatisfied(resourceState.state.sync, usage.targetState.sync);
            var forceUavOrdering = hasSameState
                && usage.targetState.access == BarrierAccess.UnorderedAccess
                && (resourceState.writes || usage.writes);
            if (hasSameState && !forceUavOrdering && aliasingPredecessor.IsInvalid && !usage.discard)
            {
                resourceState.writes = usage.writes;
                resourceState.commandBufferId = commandBufferId;
                continue;
            }

            var sourceState = hasAliasingPredecessor
                ? new ResourceBarrierData(BarrierLayout.Undefined, BarrierAccess.NoAccess, aliasingSourceSync)
                : (resourceState.isValid && !usage.discard
                    ? resourceState.state
                    : new ResourceBarrierData(BarrierLayout.Undefined, BarrierAccess.NoAccess, BarrierSync.None));

            if (!resourceState.isValid)
            {
                flags |= BarrierFlags.FirstUsage | BarrierFlags.Discard;
            }
            else
            {
                flags |= BarrierFlags.ExplicitSource;
            }

            if (forceUavOrdering)
            {
                flags |= BarrierFlags.Force;
            }

            count += AddTransition(
                usage.resource,
                sourceState,
                usage.targetState,
                aliasingPredecessor,
                flags,
                effectiveQueue,
                ref writer);
            resourceState = new CompiledResourceState(usage.targetState, usage.writes, commandBufferId);
        }

        return count;
    }

    private int AddTransition(Identifier<RGResource> id, ResourceBarrierData sourceState, ResourceBarrierData targetState, Identifier<RGResource> aliasingPredecessor, BarrierFlags flags, CommandQueueType queue, ref BufferWriter writer)
    {
        ref readonly var resource = ref _resourceRegistry.GetResource(id);
        var barrier = new CompiledBarrier
        {
            resource = id,
            sourceState = sourceState,
            handoffState = targetState,
            targetState = targetState,
            aliasingPredecessor = aliasingPredecessor,
            flags = flags,
            resourceType = resource.type,
            sourceQueue = queue,
            destinationQueue = queue
        };
        writer.Write(barrier);
        return 1;
    }

    private int AddSplitBeginTransition(Identifier<RGResource> id, ResourceBarrierData sourceState, ResourceBarrierData targetState, CommandQueueType queue, ref BufferWriter writer)
    {
        ref readonly var resource = ref _resourceRegistry.GetResource(id);
        var barrier = new CompiledBarrier
        {
            resource = id,
            sourceState = sourceState,
            handoffState = new ResourceBarrierData(targetState.layout, targetState.access, BarrierSync.Split),
            targetState = new ResourceBarrierData(targetState.layout, targetState.access, BarrierSync.Split),
            aliasingPredecessor = Identifier<RGResource>.Invalid,
            flags = BarrierFlags.SplitBegin,
            resourceType = resource.type,
            sourceQueue = queue,
            destinationQueue = queue
        };
        writer.Write(barrier);
        return 1;
    }

    private int AddSplitEndTransition(Identifier<RGResource> id, ResourceBarrierData sourceState, ResourceBarrierData targetState, CommandQueueType queue, ref BufferWriter writer)
    {
        ref readonly var resource = ref _resourceRegistry.GetResource(id);
        var barrier = new CompiledBarrier
        {
            resource = id,
            sourceState = new ResourceBarrierData(sourceState.layout, sourceState.access, BarrierSync.Split),
            handoffState = targetState,
            targetState = targetState,
            aliasingPredecessor = Identifier<RGResource>.Invalid,
            flags = BarrierFlags.SplitEnd,
            resourceType = resource.type,
            sourceQueue = queue,
            destinationQueue = queue
        };
        writer.Write(barrier);
        return 1;
    }

    private int EmitSplitBeginBarriers(
        int scheduleIndex,
        ReadOnlySpan<int> splitBeginHeads,
        ReadOnlySpan<SplitBarrierPlan> splitPlans,
        Span<ActiveSplitPlan> activeSplitPlans,
        Span<CompiledResourceState> resourceStates,
        CommandQueueType queue,
        int commandBufferId,
        ref BufferWriter writer)
    {
        if (splitBeginHeads.IsEmpty || (uint)scheduleIndex >= (uint)splitBeginHeads.Length)
        {
            return 0;
        }

        var planIdx = splitBeginHeads[scheduleIndex];
        var count = 0;
        while (planIdx >= 0)
        {
            ref readonly var plan = ref splitPlans[planIdx];
            count += AddSplitBeginTransition(
                plan.resource,
                plan.sourceState,
                plan.targetState,
                queue,
                ref writer);

            activeSplitPlans[plan.resource.Value] = new ActiveSplitPlan
            {
                isValid = true,
                endScheduleIndex = plan.endScheduleIndex,
                sourceState = plan.sourceState,
                targetState = plan.targetState
            };

            resourceStates[plan.resource.Value] = new CompiledResourceState(
                new ResourceBarrierData(plan.targetState.layout, plan.targetState.access, BarrierSync.Split),
                writes: false,
                commandBufferId: commandBufferId);

            planIdx = plan.nextBeginPlanIndex;
        }

        return count;
    }

    private void BuildSplitBarrierPlan(
        List<RenderGraphPass> passes,
        ReadOnlySpan<int> compiledPasses,
        ReadOnlySpan<PassResourceUsageRange> usageRanges,
        ReadOnlySpan<ResolvedPassResourceUsage> usageRecords,
        ReadOnlySpan<NativeRenderPass> nativePasses,
        ReadOnlySpan<CommandQueueType> effectiveQueues,
        ReadOnlySpan<int> commandBufferIds,
        UnsafeList<SplitBarrierPlan>* splitPlans,
        Span<int> splitBeginHeads)
    {
        var compiledPassCount = compiledPasses.Length;
        if (compiledPassCount < 3 || _resourceRegistry.ResourceCount == 0)
        {
            return;
        }

        using var scope = AllocationManager.CreateStackScope();
        using var passEndScheduleIndex = new UnsafeArray<int>(compiledPassCount, scope.AllocationHandle);

        var nativeIdx = 0;
        var pIdx = 0;
        while (pIdx < compiledPassCount)
        {
            var pass = passes[compiledPasses[pIdx]];
            if (pass.type == RenderPassType.Raster && nativeIdx < nativePasses.Length)
            {
                var count = nativePasses[nativeIdx].mergedPassIndices.Count;
                var endSchedule = pIdx + count;
                for (var m = 0; m < count; m++)
                {
                    passEndScheduleIndex[pIdx + m] = endSchedule;
                }

                pIdx += count;
                nativeIdx++;
            }
            else
            {
                passEndScheduleIndex[pIdx] = pIdx + 1;
                pIdx++;
            }
        }

        using var prevScheduleIndex = new UnsafeArray<int>(_resourceRegistry.ResourceCount, scope.AllocationHandle);
        using var prevUsageIndex = new UnsafeArray<int>(_resourceRegistry.ResourceCount, scope.AllocationHandle);
        prevScheduleIndex.AsSpan().Fill(-1);

        for (var s = 0; s < compiledPassCount; s++)
        {
            ref readonly var range = ref usageRanges[s];
            for (var u = 0; u < range.count; u++)
            {
                var usageIndex = range.start + u;
                ref readonly var currUsage = ref usageRecords[usageIndex];
                var r = currUsage.resource.Value;
                if ((uint)r >= (uint)_resourceRegistry.ResourceCount || currUsage.resourceType != RGResourceType.Texture)
                {
                    continue;
                }

                ref readonly var res = ref _resourceRegistry.GetResourceByIndex(r);
                if (res.isImported && !res.isAllocated)
                {
                    continue;
                }

                var prevSchedule = prevScheduleIndex[r];
                if (prevSchedule >= 0)
                {
                    var beginSchedule = passEndScheduleIndex[prevSchedule];
                    var endSchedule = s;
                    ref readonly var prevUsage = ref usageRecords[prevUsageIndex[r]];

                    if (beginSchedule < endSchedule
                        && beginSchedule < compiledPassCount
                        && prevUsage.targetState.layout != currUsage.targetState.layout
                        && prevUsage.targetState.layout != BarrierLayout.Undefined
                        && currUsage.targetState.layout != BarrierLayout.Undefined
                        && !currUsage.discard
                        && effectiveQueues[prevSchedule] == effectiveQueues[s]
                        && commandBufferIds[prevSchedule] == commandBufferIds[s])
                    {
                        var planIndex = splitPlans->Count;
                        var plan = new SplitBarrierPlan
                        {
                            resource = new Identifier<RGResource>(r),
                            beginScheduleIndex = beginSchedule,
                            endScheduleIndex = endSchedule,
                            sourceState = prevUsage.targetState,
                            targetState = currUsage.targetState,
                            nextBeginPlanIndex = splitBeginHeads[beginSchedule]
                        };
                        splitPlans->Add(plan);
                        splitBeginHeads[beginSchedule] = planIndex;
                    }
                }

                prevScheduleIndex[r] = s;
                prevUsageIndex[r] = usageIndex;
            }
        }
    }

    private static bool ShouldCloseTransientResource(int logicalResourceIndex, RGResourceType resourceType, ref AliasingPlan aliasingPlan, RenderGraphResourceOrdering resourceOrdering)
    {
        var placedIndex = aliasingPlan.GetPlacedResourceIndex(logicalResourceIndex);
        if (placedIndex < 0)
        {
            return false;
        }

        var placed = aliasingPlan.GetPlacedResource(placedIndex);
        if (placed.IsFailure)
        {
            return false;
        }

        // Buffers have no layout state, so only aliased buffers need an explicit closing sync.
        // Placed textures always deactivate to UNDEFINED at frame end so a future cache-miss layout on the same heap is safe.
        if (resourceType == RGResourceType.Buffer && placed.Value.aliasedLogicalResources.Count <= 1)
        {
            return false;
        }

        var members = placed.Value.aliasedLogicalResources.AsSpan();
        for (var i = 0; i < members.Length; i++)
        {
            var otherLogicalIndex = members[i];
            if (otherLogicalIndex != logicalResourceIndex && resourceOrdering.AllUsesHappenBefore(logicalResourceIndex, otherLogicalIndex))
            {
                return false;
            }
        }

        return true;
    }

    private int EmitClosingBarriers(ref BufferWriter writer, CommandQueueType activeQueue, ReadOnlySpan<CommandQueueType> effectiveQueues,
        ref AliasingPlan aliasingPlan, RenderGraphResourceOrdering resourceOrdering, Span<CompiledResourceState> resourceStates, ReadOnlySpan<bool> aliasingFlushed)
    {
        var startPos = writer.Position;
        writer.Write(RGExecutionOpType.IssueBarriers);
        writer.Write(0);

        var count = 0;
        for (var i = 0; i < _resourceRegistry.ResourceCount; i++)
        {
            ref readonly var resource = ref _resourceRegistry.GetResourceByIndex(i);
            if (resource.isImported)
            {
                if (!resource.isAllocated || !resource.hasFinalBarrierState)
                {
                    continue;
                }

                if (resource.inPlaceSuccessor.IsValid)
                {
                    ref readonly var succState = ref resourceStates[resource.inPlaceSuccessor.Value];
                    if (succState.isValid)
                    {
                        resourceStates[i] = succState;
                    }
                }

                var finalState = resource.finalBarrierState;

                ref var currentState = ref resourceStates[i];
                if (!currentState.isValid)
                {
                    if (resource.hasInitialBarrierState
                        && (resource.initialBarrierState.layout != finalState.layout
                            || resource.initialBarrierState.access != finalState.access
                            || !IsSyncSatisfied(resource.initialBarrierState.sync, finalState.sync)))
                    {
                        count += AddTransition(
                            new Identifier<RGResource>(i),
                            resource.initialBarrierState,
                            finalState,
                            Identifier<RGResource>.Invalid,
                            BarrierFlags.None,
                            activeQueue,
                            ref writer);
                        currentState = new CompiledResourceState(finalState, writes: false);
                    }
                    continue;
                }

                if (currentState.state.layout != finalState.layout
                    || currentState.state.access != finalState.access
                    || !IsSyncSatisfied(currentState.state.sync, finalState.sync))
                {
                    count += AddTransition(
                        new Identifier<RGResource>(i),
                        currentState.state,
                        finalState,
                        Identifier<RGResource>.Invalid,
                        BarrierFlags.None,
                        activeQueue,
                        ref writer);
                    currentState = new CompiledResourceState(finalState, writes: false);
                }
            }
            else if (resource.isExtracted && !resource.inPlacePredecessor.IsValid && resource.extractionTarget.IsValid)
            {
                var lastUse = resourceOrdering.GetLastUseScheduleIndex(i);
                if (lastUse < 0 || effectiveQueues[lastUse] != activeQueue)
                {
                    continue;
                }

                var finalState = ResourceBarrierData.Common;
                for (var j = 0; j < _resourceRegistry.ResourceCount; j++)
                {
                    ref readonly var targetRes = ref _resourceRegistry.GetResourceByIndex(j);
                    if (targetRes.isImported && targetRes.backingResource == resource.extractionTarget && targetRes.hasFinalBarrierState)
                    {
                        finalState = targetRes.finalBarrierState;
                        break;
                    }
                }

                ref var bState = ref resourceStates[i];
                if (bState.isValid && (bState.state.layout != finalState.layout
                    || bState.state.access != finalState.access
                    || !IsSyncSatisfied(bState.state.sync, finalState.sync)))
                {
                    count += AddTransition(
                        new Identifier<RGResource>(i),
                        bState.state,
                        finalState,
                        Identifier<RGResource>.Invalid,
                        BarrierFlags.None,
                        activeQueue,
                        ref writer);
                    bState = new CompiledResourceState(finalState, writes: false);
                }
            }
            else if (!resource.isExtracted && activeQueue != CommandQueueType.Copy)
            {
                // Flush and deactivate transient placed textures and aliased buffers that are still live at frame end
                // so the next frame (or a cache-miss layout on the same heap) cannot overlap in-flight accesses.
                if (aliasingFlushed[i] || !ShouldCloseTransientResource(i, resource.type, ref aliasingPlan, resourceOrdering))
                {
                    continue;
                }

                ref var currentState = ref resourceStates[i];
                if (!currentState.isValid || currentState.state.sync == BarrierSync.None)
                {
                    continue;
                }

                if (resource.type == RGResourceType.Texture && currentState.state.layout == BarrierLayout.Undefined)
                {
                    continue;
                }

                var lastUse = resourceOrdering.GetLastUseScheduleIndex(i);
                if (lastUse < 0 || effectiveQueues[lastUse] != activeQueue)
                {
                    continue;
                }

                var closingState = new ResourceBarrierData(BarrierLayout.Undefined, BarrierAccess.NoAccess, BarrierSync.All);
                count += AddTransition(
                    new Identifier<RGResource>(i),
                    currentState.state,
                    closingState,
                    Identifier<RGResource>.Invalid,
                    BarrierFlags.ExplicitSource | BarrierFlags.Force,
                    activeQueue,
                    ref writer);
                currentState = new CompiledResourceState(closingState, writes: false, currentState.commandBufferId);
            }
        }

        if (count > 0)
        {
            var endPos = writer.Position;
            writer.Position = startPos + sizeof(RGExecutionOpType);
            writer.Write(count);
            writer.Position = endPos;
        }
        else
        {
            writer.Position = startPos;
        }

        return count;
    }

    private ResourceBarrierData GetBufferReadBarrierData(Identifier<RGResource> handle, RGResourceType resourceType, RenderPassType passType)
    {
        var sync = passType switch
        {
            RenderPassType.Compute => BarrierSync.ComputeShading,
            RenderPassType.Raster => BarrierSync.PixelShading | BarrierSync.NonPixelShading,
            _ => BarrierSync.All
        };

        if (resourceType == RGResourceType.Texture)
        {
            return new ResourceBarrierData(BarrierLayout.ShaderResource, BarrierAccess.ShaderResource, sync);
        }

        var access = BarrierAccess.ShaderResource;

        ref readonly var resource = ref _resourceRegistry.GetResource(handle);
        if (resource.bufferDesc.Usage.HasFlag(BufferUsage.AccelerationStructure))
        {
            access = BarrierAccess.RaytracingAccelerationStructureRead;
        }
        else if (resource.bufferDesc.Usage.HasFlag(BufferUsage.IndirectArgument))
        {
            sync = BarrierSync.ExecuteIndirect;
            access = BarrierAccess.IndirectArgument;
        }

        return new ResourceBarrierData(BarrierLayout.Undefined, access, sync);
    }

    public static bool RequiresBarrierBetweenPasses(RenderGraphPass laterPass, int scheduleIndex, RenderGraphResourceRegistry resources, ref AliasingPlan aliasingPlan, RenderGraphResourceOrdering resourceOrdering)
    {

        using var scope = AllocationManager.CreateStackScope();
        var targetCapacity = laterPass.maxColorIndex + 1 + (laterPass.depthAccess.id.IsInvalid ? 0 : 1) + laterPass.renderTargetWrites.Count + laterPass.depthTargetWrites.Count + laterPass.depthTargetReads.Count;
        using var renderTargets = new UnsafeHashSet<Identifier<RGResource>>(Math.Max(1, targetCapacity), scope.AllocationHandle);

        for (var i = 0; i <= laterPass.maxColorIndex; i++)
        {
            if (!laterPass.colorAccess[i].id.IsInvalid)
            {
                renderTargets.Add(laterPass.colorAccess[i].id.AsResource());
            }
        }

        if (!laterPass.depthAccess.id.IsInvalid)
        {
            renderTargets.Add(laterPass.depthAccess.id.AsResource());
        }

        foreach (var resource in laterPass.renderTargetWrites)
        {
            renderTargets.Add(resource);
        }

        foreach (var resource in laterPass.depthTargetWrites)
        {
            renderTargets.Add(resource);
        }

        foreach (var resource in laterPass.depthTargetReads)
        {
            renderTargets.Add(resource);
        }

        for (var resType = 0; resType < (int)RGResourceType.Count; resType++)
        {
            var writeList = laterPass.resourceWrites[resType];
            foreach (var id in writeList)
            {
                ref readonly var resource = ref resources.GetResource(id);
                if (!resource.isImported && resourceOrdering.IsFirstUse(id.Value, scheduleIndex))
                {
                    var placedIndex = aliasingPlan.GetPlacedResourceIndex(id.Value);
                    if (placedIndex >= 0)
                    {
                        var placed = aliasingPlan.GetPlacedResource(placedIndex);
                        if (placed.IsSuccess && placed.Value.aliasedLogicalResources.Count > 1)
                        {
                            if (renderTargets.Contains(id))
                            {
                                return true;
                            }
                        }
                    }
                }
            }
        }

        return false;
    }
}
