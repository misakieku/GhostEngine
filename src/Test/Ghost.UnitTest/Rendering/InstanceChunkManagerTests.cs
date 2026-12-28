#if GHOST_UNITTEST
using Ghost.Engine;
using Ghost.Engine.RenderPipeline;
using Ghost.Graphics.RHI;
using Ghost.UnitTest.MockingEnvironment;
using Misaki.HighPerformance.Mathematics;
#endif

namespace Ghost.UnitTest.Rendering;

#if GHOST_UNITTEST
[TestClass]
public sealed class InstanceChunkManagerTests
{
    private static float4x4 Translation(float x, float y, float z)
    {
        var m = float4x4.identity;
        m.c3 = new float4(x, y, z, 1.0f);
        return m;
    }

    private static (MockingResourceDatabase db, MockingResourceAllocator alloc, MockingCommandBuffer cmd, InstanceChunkManager mgr) CreateHarness(uint initialInstances = 64)
    {
        var db = new MockingResourceDatabase();
        var alloc = new MockingResourceAllocator(db);
        var cmd = new MockingCommandBuffer(db, CommandBufferType.Graphics);
        var mgr = new InstanceChunkManager(alloc, db, initialInstances);
        return (db, alloc, cmd, mgr);
    }

    [TestMethod]
    public void Test_SpatialClustering_SplitsAt64AndSeparatesCells()
    {
        var (db, alloc, cmd, mgr) = CreateHarness(64);
        using (mgr)
        {
            var localMin = new float3(-0.5f, -0.5f, -0.5f);
            var localMax = new float3(0.5f, 0.5f, 0.5f);

            for (var i = 0u; i < 150u; i++)
            {
                var ltw = Translation(1.0f + (i % 10) * 0.5f, 0.0f, 1.0f + (i / 10) * 0.5f);
                mgr.UpsertInstance(i, in ltw, in localMin, in localMax, 1u, (uint)ShadowCastingMode.On);
            }

            // One instance far away gets its own tight chunk.
            var farLtw = Translation(500.0f, 0.0f, 500.0f);
            mgr.UpsertInstance(150u, in farLtw, in localMin, in localMax, 1u, (uint)ShadowCastingMode.On);

            Assert.AreEqual(4u, mgr.ChunkCount);
            Assert.AreEqual(151u, mgr.LiveInstanceCount);

            var farChunkFound = false;
            var total = 0u;
            for (var c = 0u; c < mgr.ChunkCount; c++)
            {
                ref readonly var chunk = ref mgr.GetChunk(c);
                total += chunk.instanceCount;
                Assert.IsTrue(chunk.instanceCount > 0u && chunk.instanceCount <= InstanceChunkManager.CHUNK_INSTANCE_CAPACITY);
                if (chunk.boundsMin.x > 400.0f)
                {
                    farChunkFound = true;
                    Assert.AreEqual(1u, chunk.instanceCount);
                    Assert.AreEqual(499.5f, chunk.boundsMin.x, 1e-4f);
                    Assert.AreEqual(500.5f, chunk.boundsMax.x, 1e-4f);
                }
            }

            Assert.IsTrue(farChunkFound);
            Assert.AreEqual(151u, total);

            Assert.IsTrue(mgr.FlushDirtyChunks(cmd));
            Assert.IsFalse(mgr.HasDirtyChunks);
            Assert.IsFalse(mgr.FlushDirtyChunks(cmd));
        }
    }

    [TestMethod]
    public void Test_LargeInstanceTier_DoesNotInflateSmallChunkBounds()
    {
        var (db, alloc, cmd, mgr) = CreateHarness(64);
        using (mgr)
        {
            var rockMin = new float3(-1.0f, -1.0f, -1.0f);
            var rockMax = new float3(1.0f, 1.0f, 1.0f);
            var rockLtw = Translation(2.0f, 0.0f, 2.0f);
            mgr.UpsertInstance(0u, in rockLtw, in rockMin, in rockMax, 1u, (uint)ShadowCastingMode.On);

            var groundMin = new float3(-250.0f, -1.0f, -250.0f);
            var groundMax = new float3(250.0f, 0.0f, 250.0f);
            var groundLtw = Translation(0.0f, 0.0f, 0.0f);
            mgr.UpsertInstance(1u, in groundLtw, in groundMin, in groundMax, 1u, (uint)ShadowCastingMode.On);

            Assert.AreEqual(2u, mgr.ChunkCount);
            Assert.AreEqual(1.0f, mgr.GetChunk(0u).boundsMin.x, 1e-4f);
            Assert.AreEqual(3.0f, mgr.GetChunk(0u).boundsMax.x, 1e-4f);
            Assert.AreEqual(-250.0f, mgr.GetChunk(1u).boundsMin.x, 1e-4f);
            Assert.AreEqual(250.0f, mgr.GetChunk(1u).boundsMax.x, 1e-4f);
        }
    }

    [TestMethod]
    public void Test_RemoveAndMove_RefitsBoundsMasksAndMaintainsDenseChunks()
    {
        var (db, alloc, cmd, mgr) = CreateHarness(64);
        using (mgr)
        {
            var unitMin = new float3(-0.5f, -0.5f, -0.5f);
            var unitMax = new float3(0.5f, 0.5f, 0.5f);

            // Two instances in cell (0,0,0): one shadow caster at x=10, one non-caster at x=1.
            var ltwA = Translation(1.0f, 0.0f, 1.0f);
            var ltwB = Translation(10.0f, 0.0f, 1.0f);
            var ltwC = Translation(100.0f, 0.0f, 1.0f);
            mgr.UpsertInstance(0u, in ltwA, in unitMin, in unitMax, 0b01u, (uint)ShadowCastingMode.Off);
            mgr.UpsertInstance(1u, in ltwB, in unitMin, in unitMax, 0b10u, (uint)ShadowCastingMode.ShadowsOnly);
            mgr.UpsertInstance(2u, in ltwC, in unitMin, in unitMax, 0b01u, (uint)ShadowCastingMode.On);

            Assert.AreEqual(2u, mgr.ChunkCount);
            Assert.AreEqual(0b11u, mgr.GetChunk(0u).renderingLayerMask);
            Assert.AreEqual(0b11u, mgr.GetChunk(0u).shadowCastingFlags);

            // Moving instance 1 to a different cell triggers refit of chunk 0 and allocates a 3rd chunk.
            var ltwBMoved = Translation(200.0f, 0.0f, 1.0f);
            mgr.UpsertInstance(1u, in ltwBMoved, in unitMin, in unitMax, 0b10u, (uint)ShadowCastingMode.ShadowsOnly);
            Assert.AreEqual(3u, mgr.ChunkCount);

            Assert.IsTrue(mgr.FlushDirtyChunks(cmd));
            Assert.AreEqual(0b01u, mgr.GetChunk(0u).renderingLayerMask);
            Assert.AreEqual(0b01u, mgr.GetChunk(0u).shadowCastingFlags);
            Assert.AreEqual(1.5f, mgr.GetChunk(0u).boundsMax.x, 1e-4f);

            // Remove instance 0 (empties chunk 0) and verify swap-back keeps remaining chunks valid.
            Assert.IsTrue(mgr.RemoveInstance(0u));
            Assert.AreEqual(2u, mgr.ChunkCount);
            Assert.AreEqual(2u, mgr.LiveInstanceCount);

            Assert.IsTrue(mgr.RemoveInstance(1u));
            Assert.IsTrue(mgr.RemoveInstance(2u));
            Assert.AreEqual(0u, mgr.ChunkCount);
            Assert.AreEqual(0u, mgr.LiveInstanceCount);
        }
    }

    [TestMethod]
    public void Test_SparseDirtyFlush_DoesNotUploadAllChunks()
    {
        var (db, alloc, cmd, mgr) = CreateHarness(256);
        using (mgr)
        {
            var localMin = new float3(-0.5f, -0.5f, -0.5f);
            var localMax = new float3(0.5f, 0.5f, 0.5f);

            for (var i = 0u; i < 4u; i++)
            {
                var ltw = Translation(i * 100.0f, 0.0f, 0.0f);
                mgr.UpsertInstance(i, in ltw, in localMin, in localMax, 1u, (uint)ShadowCastingMode.On);
            }

            Assert.AreEqual(4u, mgr.ChunkCount);
            Assert.IsTrue(mgr.FlushDirtyChunks(cmd));

            cmd.RecordedBufferCopies.Clear();
            var movedLtw = Translation(2.0f, 0.0f, 0.0f);
            mgr.UpsertInstance(0u, in movedLtw, in localMin, in localMax, 1u, (uint)ShadowCastingMode.On);
            Assert.IsTrue(mgr.FlushDirtyChunks(cmd));

            // Only the 1 modified InstanceChunkData (48 bytes) should be copied; indices did not change.
            Assert.HasCount(1, cmd.RecordedBufferCopies);
            Assert.AreEqual(48ul, cmd.RecordedBufferCopies[0].numBytes);
        }
    }

    [TestMethod]
    public void Test_SwapBackDirtyLastChunk_StillFlushesMovedChunk()
    {
        var (db, alloc, cmd, mgr) = CreateHarness(256);
        using (mgr)
        {
            var localMin = new float3(-0.5f, -0.5f, -0.5f);
            var localMax = new float3(0.5f, 0.5f, 0.5f);

            // Place instance 0 in cell (-1, 0, 0) (chunk 0) and instances 1, 2 in cell (0, 0, 0) (chunk 1).
            var ltwA = Translation(-1.0f, 0.0f, 1.0f);
            var ltwB = Translation(1.0f, 0.0f, 1.0f);
            var ltwC = Translation(2.0f, 0.0f, 1.0f);
            mgr.UpsertInstance(0u, in ltwA, in localMin, in localMax, 1u, (uint)ShadowCastingMode.On);
            mgr.UpsertInstance(1u, in ltwB, in localMin, in localMax, 1u, (uint)ShadowCastingMode.On);
            mgr.UpsertInstance(2u, in ltwC, in localMin, in localMax, 1u, (uint)ShadowCastingMode.On);

            Assert.IsTrue(mgr.FlushDirtyChunks(cmd));
            cmd.RecordedBufferCopies.Clear();

            // Mark chunk 1 dirty, then move instance 0 across x = 0 so chunk 0 empties and swaps chunk 1 into slot 0.
            var ltwBMoved = Translation(1.5f, 0.0f, 1.0f);
            mgr.UpsertInstance(1u, in ltwBMoved, in localMin, in localMax, 1u, (uint)ShadowCastingMode.On);
            var ltwACrossed = Translation(0.5f, 0.0f, 1.0f);
            mgr.UpsertInstance(0u, in ltwACrossed, in localMin, in localMax, 1u, (uint)ShadowCastingMode.On);

            Assert.AreEqual(1u, mgr.ChunkCount);
            Assert.AreEqual(3u, mgr.GetChunk(0u).instanceCount);
            Assert.IsTrue(mgr.FlushDirtyChunks(cmd));
            Assert.HasCount(2, cmd.RecordedBufferCopies);

            var indices = mgr.GetChunkInstanceIndices(0u);
            Assert.AreEqual(3, indices.Length);
        }
    }
}
#endif
