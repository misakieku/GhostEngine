using Ghost.Core;
using Ghost.Engine.ShaderProperties;
using Ghost.Graphics;
using Ghost.Graphics.Core;
using Ghost.Graphics.RenderGraphModule;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Engine.RenderPipeline;

internal static class SwHlbvhDispatcher
{
    private const int KERNEL_SCAN_REDUCE = 0;
    private const int KERNEL_SCAN_ADD = 1;
    private const int KERNEL_SCAN_ADD_PART_SUM = 2;

    private const int KERNEL_RADIX_HISTOGRAM = 0;
    private const int KERNEL_RADIX_SCATTER = 1;

    private const int KERNEL_HLBVH_INIT = 0;
    private const int KERNEL_HLBVH_AABB = 1;
    private const int KERNEL_HLBVH_MORTON = 2;
    private const int KERNEL_HLBVH_BUILD_BOTTOM_UP = 3;
    private const int KERNEL_HLBVH_REFIT = 4;
    private const int KERNEL_TLAS_INIT_EMPTY = 4;

    private readonly struct DispatchTarget
    {
        public readonly RenderContext renderContext;
        public readonly ICommandBuffer commandBuffer;
        public readonly IUnsafeRenderContext? unsafeContext;
        public readonly Handle<GPUBuffer> rawScratchBuffer;
        public readonly Identifier<RGBuffer> rgScratchBuffer;
        public readonly uint scratchUav;

        public DispatchTarget(scoped in RenderContext ctx, ICommandBuffer cmd, Handle<GPUBuffer> scratchBuffer, uint scratchUav)
        {
            renderContext = ctx;
            commandBuffer = cmd;
            unsafeContext = null;
            rawScratchBuffer = scratchBuffer;
            rgScratchBuffer = Identifier<RGBuffer>.Invalid;
            this.scratchUav = scratchUav;
        }

        public DispatchTarget(IUnsafeRenderContext ctx, Identifier<RGBuffer> scratchBuffer, uint scratchUav)
        {
            renderContext = default;
            commandBuffer = ctx.GetCommandBufferUnsafe();
            unsafeContext = ctx;
            rawScratchBuffer = default;
            rgScratchBuffer = scratchBuffer;
            this.scratchUav = scratchUav;
        }

        public void Dispatch<TProps>(Handle<ComputeShader> shader, int kernel, scoped in TProps props, uint groupCountX) where TProps : unmanaged
        {
            if (unsafeContext != null)
            {
                unsafeContext.SetActiveCompute(shader, kernel);
                unsafeContext.SetPassProperties(in props);
                unsafeContext.DispatchCompute(groupCountX, 1u, 1u);
            }
            else
            {
                renderContext.DispatchCompute(commandBuffer, shader, kernel, in props, new uint3(groupCountX, 1u, 1u));
            }
        }

        public void ScratchUavBarrier()
        {
            var buf = unsafeContext != null ? unsafeContext.GetActualBuffer(rgScratchBuffer) : rawScratchBuffer;
            commandBuffer.Barrier(BarrierDesc.Buffer(buf, BarrierSync.ComputeShading, BarrierSync.ComputeShading, BarrierAccess.UnorderedAccess, BarrierAccess.UnorderedAccess, force: true));
        }
    }

    private static void EmitUavBarrier(ICommandBuffer cmd, Handle<GPUBuffer> buffer)
    {
        cmd.Barrier(BarrierDesc.Buffer(buffer, BarrierSync.ComputeShading, BarrierSync.ComputeShading, BarrierAccess.UnorderedAccess, BarrierAccess.UnorderedAccess, force: true));
    }

    public static void BuildBlas(scoped in RenderContext ctx, ICommandBuffer cmd, RayTracingPipelineResource res,
        Handle<GPUBuffer> meshBuffer, Handle<GPUBuffer> vertexBuffer, uint vertexByteOffset, uint indexByteOffset, uint triangleCount,
        Handle<GPUBuffer> bvhPool, uint bvhOffset, Handle<GPUBuffer> leavesPool, uint leavesOffset, Handle<GPUBuffer> scratchBuffer,
        Handle<GPUBuffer> leafParentsPool = default, uint leafParentsOffset = 0u)
    {
        var layout = SwBlasScratchLayout.Create(triangleCount);
        var groups = SwBvhMath.CeilDivide(triangleCount, SwBvhMath.HLBVH_PRIMS_PER_GROUP);

        var meshSrv = ctx.ResourceDatabase.GetBindlessIndex(meshBuffer.AsResource(), BindlessAccess.ShaderResource);
        var vertSrv = ctx.ResourceDatabase.GetBindlessIndex(vertexBuffer.AsResource(), BindlessAccess.ShaderResource);
        var bvhUav = ctx.ResourceDatabase.GetBindlessIndex(bvhPool.AsResource(), BindlessAccess.UnorderedAccess);
        var leavesUav = ctx.ResourceDatabase.GetBindlessIndex(leavesPool.AsResource(), BindlessAccess.UnorderedAccess);
        var scratchUav = ctx.ResourceDatabase.GetBindlessIndex(scratchBuffer.AsResource(), BindlessAccess.UnorderedAccess);
        var usePersistentLeafParents = leafParentsPool.IsValid;
        var leafParentsUav = usePersistentLeafParents ? ctx.ResourceDatabase.GetBindlessIndex(leafParentsPool.AsResource(), BindlessAccess.UnorderedAccess) : scratchUav;
        var resolvedLeafParentsOffset = usePersistentLeafParents ? leafParentsOffset : layout.leafParents;

        var target = new DispatchTarget(in ctx, cmd, scratchBuffer, scratchUav);
        var props = new InternalSwBvhBuildHlbvhBlasShaderProperties
        {
            meshBufferSrv = meshSrv,
            vertexBufferSrv = vertSrv,
            vertexByteOffset = vertexByteOffset,
            indexByteOffset = indexByteOffset,
            triangleCount = triangleCount,
            bvhUav = bvhUav,
            bvhOffset = bvhOffset,
            bvhLeavesUav = leavesUav,
            bvhLeavesSrv = 0u,
            bvhLeavesOffset = leavesOffset,
            leafParentsUav = leafParentsUav,
            leafParentsSrv = 0u,
            leafParentsOffset = resolvedLeafParentsOffset,
            scratchUav = scratchUav,
            aabbOffset = layout.aabb,
            mortonCodesOffset = layout.mortonCodes,
            primitiveRefsOffset = layout.primitiveRefs,
            internalNodeRangeOffset = layout.internalNodeRange
        };

        target.Dispatch(res.swBvhBuildHlbvhBlasShader, KERNEL_HLBVH_INIT, in props, 1u);
        target.ScratchUavBarrier();

        target.Dispatch(res.swBvhBuildHlbvhBlasShader, KERNEL_HLBVH_AABB, in props, groups);
        target.ScratchUavBarrier();
        EmitUavBarrier(cmd, bvhPool);

        target.Dispatch(res.swBvhBuildHlbvhBlasShader, KERNEL_HLBVH_MORTON, in props, groups);
        target.ScratchUavBarrier();

        ExecuteRadixSort(in target, res,
            layout.mortonCodes, layout.sortedMortonCodes,
            layout.primitiveRefs, layout.sortedPrimitiveRefs,
            layout.sortMemory, triangleCount);

        props.mortonCodesOffset = layout.sortedMortonCodes;
        props.primitiveRefsOffset = layout.sortedPrimitiveRefs;
        target.Dispatch(res.swBvhBuildHlbvhBlasShader, KERNEL_HLBVH_BUILD_BOTTOM_UP, in props, groups);
        EmitUavBarrier(cmd, bvhPool);
        EmitUavBarrier(cmd, leavesPool);
        if (usePersistentLeafParents)
        {
            EmitUavBarrier(cmd, leafParentsPool);
        }
    }

    public static void RefitBlas(scoped in RenderContext ctx, ICommandBuffer cmd, RayTracingPipelineResource res,
        Handle<GPUBuffer> vertexBuffer, uint vertexByteOffset, uint triangleCount,
        Handle<GPUBuffer> bvhPool, uint bvhOffset, Handle<GPUBuffer> leavesPool, uint leavesOffset, Handle<GPUBuffer> leafParentsPool, uint leafParentsOffset)
    {
        var groups = SwBvhMath.CeilDivide(triangleCount, SwBvhMath.HLBVH_PRIMS_PER_GROUP);
        var props = new InternalSwBvhBuildHlbvhBlasShaderProperties
        {
            vertexBufferSrv = ctx.ResourceDatabase.GetBindlessIndex(vertexBuffer.AsResource(), BindlessAccess.ShaderResource),
            vertexByteOffset = vertexByteOffset,
            triangleCount = triangleCount,
            bvhUav = ctx.ResourceDatabase.GetBindlessIndex(bvhPool.AsResource(), BindlessAccess.UnorderedAccess),
            bvhOffset = bvhOffset,
            bvhLeavesSrv = ctx.ResourceDatabase.GetBindlessIndex(leavesPool.AsResource(), BindlessAccess.ShaderResource),
            bvhLeavesOffset = leavesOffset,
            leafParentsSrv = ctx.ResourceDatabase.GetBindlessIndex(leafParentsPool.AsResource(), BindlessAccess.ShaderResource),
            leafParentsOffset = leafParentsOffset,
        };

        ctx.DispatchCompute(cmd, res.swBvhBuildHlbvhBlasShader, KERNEL_HLBVH_REFIT, in props, new uint3(groups, 1u, 1u));
    }

    public static void BuildEmptyTlas(IComputeRenderContext computeCtx, RayTracingPipelineResource res, Identifier<RGBuffer> topBvh)
    {
        var props = new InternalSwBvhBuildHlbvhTlasShaderProperties
        {
            bvhUav = computeCtx.GetActualBindlessIndex(topBvh, BindlessAccess.UnorderedAccess)
        };

        computeCtx.SetActiveCompute(res.swBvhBuildHlbvhTlasShader, KERNEL_TLAS_INIT_EMPTY);
        computeCtx.SetPassProperties(in props);
        computeCtx.DispatchCompute(1u, 1u, 1u);
    }

    public static void BuildTlas(IUnsafeRenderContext computeCtx, RayTracingPipelineResource res,
        Identifier<RGBuffer> topBvh, Identifier<RGBuffer> bottomBvhs, Identifier<RGBuffer> instanceInfos,
        Identifier<RGBuffer> scratchBuffer, uint instanceCount)
    {
        var layout = SwTlasScratchLayout.Create(instanceCount);
        var groups = SwBvhMath.CeilDivide(instanceCount, SwBvhMath.HLBVH_PRIMS_PER_GROUP);

        var bvhUav = computeCtx.GetActualBindlessIndex(topBvh, BindlessAccess.UnorderedAccess);
        var bottomBvhsSrv = computeCtx.GetActualBindlessIndex(bottomBvhs, BindlessAccess.ShaderResource);
        var infosUav = computeCtx.GetActualBindlessIndex(instanceInfos, BindlessAccess.UnorderedAccess);
        var scratchUav = computeCtx.GetActualBindlessIndex(scratchBuffer, BindlessAccess.UnorderedAccess);

        var target = new DispatchTarget(computeCtx, scratchBuffer, scratchUav);
        var props = new InternalSwBvhBuildHlbvhTlasShaderProperties
        {
            instanceCount = instanceCount,
            bvhUav = bvhUav,
            bottomBvhsSrv = bottomBvhsSrv,
            instanceInfosUav = infosUav,
            scratchUav = scratchUav,
            aabbOffset = layout.aabb,
            mortonCodesOffset = layout.mortonCodes,
            primitiveRefsOffset = layout.primitiveRefs,
            internalNodeRangeOffset = layout.internalNodeRange
        };

        target.Dispatch(res.swBvhBuildHlbvhTlasShader, KERNEL_HLBVH_INIT, in props, 1u);
        target.ScratchUavBarrier();

        target.Dispatch(res.swBvhBuildHlbvhTlasShader, KERNEL_HLBVH_AABB, in props, groups);
        target.ScratchUavBarrier();
        EmitUavBarrier(target.commandBuffer, computeCtx.GetActualBuffer(topBvh));

        target.Dispatch(res.swBvhBuildHlbvhTlasShader, KERNEL_HLBVH_MORTON, in props, groups);
        target.ScratchUavBarrier();

        ExecuteRadixSort(in target, res,
            layout.mortonCodes, layout.sortedMortonCodes,
            layout.primitiveRefs, layout.sortedPrimitiveRefs,
            layout.sortMemory, instanceCount);

        props.mortonCodesOffset = layout.sortedMortonCodes;
        props.primitiveRefsOffset = layout.sortedPrimitiveRefs;
        target.Dispatch(res.swBvhBuildHlbvhTlasShader, KERNEL_HLBVH_BUILD_BOTTOM_UP, in props, groups);
    }

    private static void ExecuteRadixSort(in DispatchTarget target, RayTracingPipelineResource res,
        uint inputKeysOffset, uint outputKeysOffset, uint inputValuesOffset, uint outputValuesOffset, uint sortScratchOffset, uint size)
    {
        var numGroups = SwBvhMath.CeilDivide(size, SwBvhMath.RADIX_KEYS_PER_GROUP);
        var numHistogramValues = SwBvhConstants.SW_RADIX_NUM_BINS * numGroups;

        var tempKeys = sortScratchOffset;
        var tempValues = tempKeys + size;
        var groupHistograms = tempValues + size;
        var scanScratch = groupHistograms + numHistogramValues;

        var inKeys = outputKeysOffset;
        var inVals = outputValuesOffset;
        var outKeys = tempKeys;
        var outVals = tempValues;

        for (var bitShift = 0u; bitShift < 32u; bitShift += SwBvhConstants.SW_RADIX_NUM_BITS)
        {
            var sortProps = new InternalSwBvhRadixSortShaderProperties
            {
                bufferUav = target.scratchUav,
                numKeys = size,
                numBlocks = numGroups,
                bitShift = bitShift,
                inputKeysOffset = bitShift == 0u ? inputKeysOffset : inKeys,
                groupHistogramsOffset = groupHistograms,
                outputKeysOffset = outKeys,
                inputValuesOffset = bitShift == 0u ? inputValuesOffset : inVals,
                outputValuesOffset = outVals
            };

            target.Dispatch(res.swBvhRadixSortShader, KERNEL_RADIX_HISTOGRAM, in sortProps, numGroups);
            target.ScratchUavBarrier();

            ExecuteScan(in target, res, groupHistograms, groupHistograms, scanScratch, numHistogramValues);

            target.Dispatch(res.swBvhRadixSortShader, KERNEL_RADIX_SCATTER, in sortProps, numGroups);
            target.ScratchUavBarrier();

            (outKeys, inKeys) = (inKeys, outKeys);
            (outVals, inVals) = (inVals, outVals);
        }
    }

    private static void ExecuteScan(in DispatchTarget target, RayTracingPipelineResource res, uint inputOffset, uint outputOffset, uint scanScratchOffset, uint size)
    {
        var scanProps = new InternalSwBvhScanShaderProperties { bufferUav = target.scratchUav };

        if (size > SwBvhMath.RADIX_KEYS_PER_GROUP)
        {
            var numGroupsLevel1 = SwBvhMath.CeilDivide(size, SwBvhMath.RADIX_KEYS_PER_GROUP);
            scanProps.numKeys = size;
            scanProps.inputKeysOffset = inputOffset;
            scanProps.partSumsOffset = scanScratchOffset;
            scanProps.outputKeysOffset = outputOffset;
            target.Dispatch(res.swBvhScanShader, KERNEL_SCAN_REDUCE, in scanProps, numGroupsLevel1);
            target.ScratchUavBarrier();

            if (numGroupsLevel1 > SwBvhMath.RADIX_KEYS_PER_GROUP)
            {
                var numGroupsLevel2 = SwBvhMath.CeilDivide(numGroupsLevel1, SwBvhMath.RADIX_KEYS_PER_GROUP);
                scanProps.numKeys = numGroupsLevel1;
                scanProps.inputKeysOffset = scanScratchOffset;
                scanProps.partSumsOffset = scanScratchOffset + numGroupsLevel1;
                scanProps.outputKeysOffset = scanScratchOffset;
                target.Dispatch(res.swBvhScanShader, KERNEL_SCAN_REDUCE, in scanProps, numGroupsLevel2);
                target.ScratchUavBarrier();

                scanProps.numKeys = numGroupsLevel2;
                scanProps.inputKeysOffset = scanScratchOffset + numGroupsLevel1;
                scanProps.partSumsOffset = scanScratchOffset;
                scanProps.outputKeysOffset = scanScratchOffset + numGroupsLevel1;
                target.Dispatch(res.swBvhScanShader, KERNEL_SCAN_ADD, in scanProps, 1u);
                target.ScratchUavBarrier();
            }

            var scanGroupsLevel1 = SwBvhMath.CeilDivide(numGroupsLevel1, SwBvhMath.RADIX_KEYS_PER_GROUP);
            scanProps.numKeys = numGroupsLevel1;
            scanProps.inputKeysOffset = scanScratchOffset;
            scanProps.partSumsOffset = scanScratchOffset + numGroupsLevel1;
            scanProps.outputKeysOffset = scanScratchOffset;
            var level1Kernel = numGroupsLevel1 > SwBvhMath.RADIX_KEYS_PER_GROUP ? KERNEL_SCAN_ADD_PART_SUM : KERNEL_SCAN_ADD;
            target.Dispatch(res.swBvhScanShader, level1Kernel, in scanProps, scanGroupsLevel1);
            target.ScratchUavBarrier();
        }

        var scanGroupsLevel0 = SwBvhMath.CeilDivide(size, SwBvhMath.RADIX_KEYS_PER_GROUP);
        scanProps.numKeys = size;
        scanProps.inputKeysOffset = inputOffset;
        scanProps.partSumsOffset = scanScratchOffset;
        scanProps.outputKeysOffset = outputOffset;
        var level0Kernel = size > SwBvhMath.RADIX_KEYS_PER_GROUP ? KERNEL_SCAN_ADD_PART_SUM : KERNEL_SCAN_ADD;
        target.Dispatch(res.swBvhScanShader, level0Kernel, in scanProps, scanGroupsLevel0);
        target.ScratchUavBarrier();
    }
}
